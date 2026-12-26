using System.ComponentModel;
using System.Diagnostics;
using System.Text;
using ChitChat.Abstractions;

namespace ChitChat.Core;

/// <summary>A safe AI preview and its measured network and model latency.</summary>
/// <param name="Text">Edited sample text.</param>
/// <param name="Model">The model that served the request.</param>
/// <param name="Effort">The selected reasoning setting.</param>
/// <param name="Elapsed">Wall-clock time spent on the request.</param>
public sealed record AiSampleResult(string Text, string Model, ReasoningEffort Effort, TimeSpan Elapsed);

/// <summary>Handles credentials and optional enhancement while keeping local dictation usable.</summary>
/// <param name="keyStores">Opens a provider's credential store, or null on a headless/non-Windows host.</param>
/// <param name="httpClient">Optional HTTP client for tests.</param>
public sealed class AiEnhancement(Func<AiProvider, IApiKeyStore>? keyStores, HttpClient? httpClient = null)
{
    /// <summary>Public sample used by connection checks, prompt previews, and benchmarks.</summary>
    public const string Sample = "um please send the updated agenda to sam before friday and include the budget notes thanks";

    private readonly OpenAiClient _openAi = new(httpClient);
    private readonly ClaudeClient _claude = new(httpClient);
    private string? _lastDictationStatus;

    /// <summary>Whether this host provides a protected credential store.</summary>
    public bool HasCredentialStore => keyStores is not null;

    /// <summary>Summary of the last AI enhancement attempt or skip.</summary>
    public string? LastDictationStatus => Volatile.Read(ref _lastDictationStatus);

    /// <summary>Emitted from the dictation thread after an enhancement attempt or threshold skip.</summary>
    public event EventHandler? DictationStatusChanged;

    /// <summary>Whether the provider has a saved key, or null if the credential store could not be read.</summary>
    /// <param name="provider">The provider to check.</param>
    public bool? HasKey(AiProvider provider)
    {
        try
        {
            return !string.IsNullOrWhiteSpace(keyStores?.Invoke(provider).Read());
        }
        catch (Exception error) when (IsStorageError(error))
        {
            return null;
        }
    }

    /// <summary>Saves a new key without checking it over the network.</summary>
    /// <param name="provider">The provider the key belongs to.</param>
    /// <param name="value">Text entered into the API key field.</param>
    /// <param name="message">Feedback suitable for display.</param>
    public bool SaveKey(AiProvider provider, string value, out string message)
    {
        var key = value.Trim();
        if (!AiClient.IsValidKey(key))
        {
            message = "Enter a valid API key without spaces or line breaks.";
            return false;
        }

        if (keyStores is null)
        {
            message = "Windows Credential Manager is unavailable.";
            return false;
        }

        try
        {
            keyStores(provider).Save(key);
            message = $"{provider.Name()} API key saved in Windows Credential Manager.";
            return true;
        }
        catch (Exception error) when (IsStorageError(error))
        {
            message = "Windows Credential Manager could not save the API key.";
            return false;
        }
    }

    /// <summary>Removes the provider's saved key from Windows Credential Manager.</summary>
    /// <param name="provider">The provider the key belongs to.</param>
    /// <param name="message">Feedback suitable for display.</param>
    public bool RemoveKey(AiProvider provider, out string message)
    {
        if (keyStores is null)
        {
            message = "Windows Credential Manager is unavailable.";
            return false;
        }

        try
        {
            keyStores(provider).Remove();
            message = $"The saved {provider.Name()} API key was removed.";
            return true;
        }
        catch (Exception error) when (IsStorageError(error))
        {
            message = "Windows Credential Manager could not remove the API key.";
            return false;
        }
    }

    /// <summary>Fetches the saved account's text model candidates.</summary>
    /// <param name="provider">The provider to ask.</param>
    /// <param name="cancellationToken">Cancels the request.</param>
    public async Task<IReadOnlyList<AiModel>> RefreshModelsAsync(AiProvider provider, CancellationToken cancellationToken = default) =>
        await Client(provider).ModelsAsync(RequireKey(provider), cancellationToken).ConfigureAwait(false);

    /// <summary>Verifies credentials and model access using the public sample and standard prompt.</summary>
    /// <param name="settings">The provider's selected model and effort.</param>
    /// <param name="cancellationToken">Cancels the request.</param>
    public async Task<string> TestConnectionAsync(AiModelSettings settings, CancellationToken cancellationToken = default)
    {
        var result = await TestModelAsync(settings, prompt: null, cancellationToken).ConfigureAwait(false);
        return $"Connection verified for {settings.NameFor(result.Model)} ({AiReasoning.Label(result.Effort)}).";
    }

    /// <summary>Runs a preview or timed measurement against the public sample.</summary>
    /// <param name="settings">The provider's selected model and effort.</param>
    /// <param name="prompt">The custom prompt to preview, or null to use the standard prompt for comparable measurements.</param>
    /// <param name="cancellationToken">Cancels the request.</param>
    public async Task<AiSampleResult> TestModelAsync(AiModelSettings settings, string? prompt,
                                                    CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var key = RequireKey(settings.Provider);
        var effort = settings.EffortFor(settings.Model);
        var start = Stopwatch.GetTimestamp();
        var result = await Client(settings.Provider).EnhanceAsync(Sample, key, settings.Model,
            prompt ?? OpenAiSettings.DefaultPrompt, effort, cancellationToken).ConfigureAwait(false);
        return new(result, settings.Model, effort, Stopwatch.GetElapsedTime(start));
    }

    /// <summary>Uses the locally processed text on API failure or if enhancement is ineligible.</summary>
    /// <param name="localText">Text after local cleanup and before dictionary replacements.</param>
    /// <param name="originalText">Text from the recognizer, used for the threshold.</param>
    /// <param name="settings">Snapshot of the current preferences, including the chosen provider.</param>
    /// <param name="cancellationToken">Cancels the dictation, including any network request.</param>
    /// <param name="startedWith">The provider selected when the recording began. Speech meant for one provider is never sent to another.</param>
    public async Task<string> EnhanceAsync(string localText, string originalText, SettingsData settings,
                                           CancellationToken cancellationToken, AiProvider? startedWith = null)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!settings.OpenAi.Enabled) return localText;

        var minimum = Math.Max(0, settings.OpenAi.MinimumWords);
        var words = CountWords(originalText);
        if (words < minimum)
        {
            SetDictationStatus($"Used local text. {words} words were below the {minimum}-word AI minimum.");
            return localText;
        }

        if (startedWith is not null && startedWith != settings.AiProvider)
        {
            SetDictationStatus("Used local text. The AI provider changed after recording started.");
            return localText;
        }

        var models = settings.ModelsFor(settings.AiProvider);
        var effort = models.EffortFor(models.Model);
        try
        {
            var result = await Client(models.Provider).EnhanceAsync(localText, RequireKey(models.Provider), models.Model,
                settings.OpenAi.Prompt, effort, cancellationToken).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            SetDictationStatus($"Last dictation enhanced with {models.NameFor(models.Model)} ({AiReasoning.Label(effort)}).");
            return result;
        }
        catch (AiRequestException error)
        {
            cancellationToken.ThrowIfCancellationRequested();
            SetDictationStatus($"Used local text. {error.Message}");
            return localText;
        }
    }

    private void SetDictationStatus(string status)
    {
        Volatile.Write(ref _lastDictationStatus, status);
        DictationStatusChanged?.Invoke(this, EventArgs.Empty);
    }

    private AiClient Client(AiProvider provider) => provider == AiProvider.Claude ? _claude : _openAi;

    private string RequireKey(AiProvider provider)
    {
        try
        {
            var key = keyStores?.Invoke(provider).Read();
            if (!string.IsNullOrWhiteSpace(key)) return key;
        }
        catch (Exception error) when (IsStorageError(error))
        {
            throw new AiRequestException($"Windows Credential Manager could not read the saved {provider.Name()} API key.");
        }

        throw AiClient.MissingKey(provider);
    }

    private static bool IsStorageError(Exception error) =>
        error is Win32Exception or UnauthorizedAccessException or InvalidOperationException or IOException or PlatformNotSupportedException;

    private static int CountWords(string text)
    {
        var words = 0;
        var meaningful = false;
        foreach (var rune in text.EnumerateRunes())
        {
            if (Rune.IsWhiteSpace(rune))
            {
                if (meaningful) words++;
                meaningful = false;
            }
            else if (Rune.IsLetter(rune) || Rune.IsNumber(rune))
            {
                meaningful = true;
            }
        }
        return meaningful ? words + 1 : words;
    }
}
