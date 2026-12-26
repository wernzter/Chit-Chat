using System.Globalization;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using ChitChat.Abstractions;
using ChitChat.Core;

namespace ChitChat.App.Views;

/// <summary>Windows settings for optional cloud transcript enhancement with OpenAI or Claude.</summary>
public sealed class AiSettingsView : UserControl
{
    private readonly AppSettings _settings;
    private readonly AiEnhancement _enhancement;
    private readonly RadioButton _openAi = new() { Content = "OpenAI", GroupName = "AiProvider" };
    private readonly RadioButton _claude = new() { Content = "Claude", GroupName = "AiProvider" };
    private readonly TextBox _key = new() { PasswordChar = '●', IsUndoEnabled = false };
    private readonly HyperlinkButton _keyLink = new() { Content = "Get an API key" };
    private readonly TextBox _customModel = new() { Watermark = "Enter a model ID" };
    private readonly NumericUpDown _minimum = new()
    {
        Minimum = 0, Maximum = int.MaxValue, ClipValueToMinMax = true, Increment = 1, FormatString = "0",
        HorizontalAlignment = HorizontalAlignment.Left, MinWidth = 104,
    };
    private readonly ComboBox _sort = new() { MinWidth = 150 };
    private readonly ComboBox _model = new() { HorizontalAlignment = HorizontalAlignment.Stretch };
    private readonly ComboBox _effort = new() { HorizontalAlignment = HorizontalAlignment.Stretch };
    private readonly TextBox _prompt = new() { AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MinHeight = 126 };
    private readonly SelectableTextBlock _preview = new() { TextWrapping = TextWrapping.Wrap, IsVisible = false };
    private readonly TextBlock _keyHeading = ViewKit.Heading("");
    private readonly TextBlock _dataNote = ViewKit.Note("");
    private readonly TextBlock _keyState = ViewKit.Note("");
    private readonly TextBlock _keyNote = ViewKit.Caption("");
    private readonly TextBlock _effortHelp = ViewKit.Caption("");
    private readonly TextBlock _lastDictation = ViewKit.Note("");
    private readonly TextBlock _providerStatus = Status();
    private readonly TextBlock _keyStatus = Status();
    private readonly TextBlock _modelStatus = Status();
    private readonly TextBlock _promptStatus = Status();
    private readonly ToggleSwitch _enabled;
    private readonly Button _saveKey = new() { Content = "Save key" };
    private readonly Button _removeKey = new() { Content = "Remove key" };
    private readonly Button _testConnection = new() { Content = "Test connection" };
    private readonly Button _refresh = new() { Content = "Refresh models" };
    private readonly Button _useCustomModel = new() { Content = "Use model" };
    private readonly Button _testSpeed = new() { Content = "Measure speed" };
    private readonly Button _testPrompt = new() { Content = "Test prompt" };
    private readonly DispatcherTimer _savePrompt = new() { Interval = TimeSpan.FromMilliseconds(350) };
    private CancellationTokenSource? _request;
    private bool _synchronizing;

    /// <summary>Creates the preferences controls for the current desktop session.</summary>
    /// <param name="settings">Application preference store.</param>
    /// <param name="enhancement">Service that accesses Windows credentials and the AI providers.</param>
    public AiSettingsView(AppSettings settings, AiEnhancement enhancement)
    {
        _settings = settings;
        _enhancement = enhancement;
        var shared = _settings.Data.OpenAi;
        _enabled = ViewKit.Toggle("Enhance dictation with AI", shared.Enabled,
            value => { if (!_synchronizing) UpdateShared(current => current with { Enabled = value }, _providerStatus); });
        _prompt.Text = shared.Prompt;
        _minimum.Value = Math.Max(0, shared.MinimumWords);
        _sort.ItemsSource = new Option<AiModelSort>[]
        {
            new(AiModelSort.Name, "Name"), new(AiModelSort.Speed, "Fastest tested"),
        };
        _sort.SelectedIndex = shared.Sort == AiModelSort.Speed ? 1 : 0;

        var providers = ViewKit.Row(_openAi, _claude);
        providers.Spacing = ViewKit.Inset;
        AutomationProperties.SetName(providers, "AI provider");
        AutomationProperties.SetName(_key, "API key");
        AutomationProperties.SetName(_customModel, "Custom model ID");
        AutomationProperties.SetName(_preview, "Sample result");
        var resetPrompt = ViewKit.Action("Restore default prompt", () =>
        {
            _prompt.Text = OpenAiSettings.DefaultPrompt;
            CommitPrompt();
        });
        var custom = new Expander
        {
            Header = "Use a custom model ID", HorizontalAlignment = HorizontalAlignment.Stretch,
            Content = ViewKit.Split(_customModel, _useCustomModel),
        };

        Content = ViewKit.Column(
            ViewKit.Card(ViewKit.Column(_enabled, _dataNote, _lastDictation,
                ViewKit.Field("Minimum words for AI", _minimum),
                ViewKit.Caption("Shorter dictations stay on this PC. Set 0 to remove the minimum."))),
            ViewKit.Section("Provider", providers,
                ViewKit.Caption("Each provider keeps its own key, model, and reasoning effort. A switch applies to your next recording."), _providerStatus),
            ViewKit.Card(ViewKit.Column(_keyHeading, _keyState, ViewKit.Split(_key, _saveKey),
                Actions(_testConnection, _removeKey, _keyLink), _keyStatus, _keyNote)),
            ViewKit.Section("Model & speed",
                ViewKit.Split(ViewKit.Field("Model", _model), ViewKit.Field("Sort models by", _sort)),
                ViewKit.Field("Reasoning effort", _effort), _effortHelp,
                Actions(_testSpeed, _refresh), _modelStatus, custom),
            ViewKit.Section("Prompt", ViewKit.Field("Instructions", _prompt),
                ViewKit.Caption("Saved as you type and used with both providers."),
                Actions(_testPrompt, resetPrompt),
                ViewKit.Caption($"The test sends this sample: “{AiEnhancement.Sample}”"), _promptStatus, _preview));

        WireInputs();
        WireActions();
        ShowProvider();
        AttachedToVisualTree += (_, _) =>
        {
            _enhancement.DictationStatusChanged += OnDictationStatusChanged;
            _settings.Changed += RefreshSharedSettings;
            RefreshSharedSettings(null, EventArgs.Empty);
            ShowKeyState();
        };
        DetachedFromVisualTree += (_, _) =>
        {
            _enhancement.DictationStatusChanged -= OnDictationStatusChanged;
            _settings.Changed -= RefreshSharedSettings;
            _request?.Cancel();
            _key.Clear();
            CommitPrompt();
        };
    }

    private AiProvider Provider => _settings.Data.AiProvider;

    private AiModelSettings Models => _settings.Data.ModelsFor(Provider);

    private static TextBlock Status()
    {
        var status = ViewKit.Note("");
        status.IsVisible = false;
        AutomationProperties.SetLiveSetting(status, AutomationLiveSetting.Polite);
        return status;
    }

    private static WrapPanel Actions(params Control[] controls)
    {
        var panel = new WrapPanel { ItemSpacing = ViewKit.Gap, LineSpacing = ViewKit.Gap };
        panel.Children.AddRange(controls);
        return panel;
    }

    private void WireInputs()
    {
        _openAi.IsCheckedChanged += (_, _) => { if (_openAi.IsChecked == true) ChooseProvider(AiProvider.OpenAi); };
        _claude.IsCheckedChanged += (_, _) => { if (_claude.IsChecked == true) ChooseProvider(AiProvider.Claude); };
        _key.TextChanged += (_, _) =>
        {
            _testConnection.Content = string.IsNullOrEmpty(_key.Text) ? "Test connection" : "Save & test connection";
            UpdateActions();
        };
        _customModel.TextChanged += (_, _) => UpdateActions();
        _minimum.ValueChanged += (_, _) =>
        {
            if (!_synchronizing && _minimum.Value is { } minimum)
                UpdateShared(current => current with { MinimumWords = (int)minimum }, _providerStatus);
        };
        _sort.SelectionChanged += (_, _) =>
        {
            if (_synchronizing || _sort.SelectedItem is not Option<AiModelSort> choice) return;
            if (UpdateShared(current => current with { Sort = choice.Value }, _modelStatus)) RebuildPicker();
        };
        _model.SelectionChanged += (_, _) =>
        {
            if (!_synchronizing && _model.SelectedItem is Option<string> choice) UseModel(choice.Value);
        };
        _effort.SelectionChanged += (_, _) =>
        {
            if (_synchronizing || _effort.SelectedItem is not Option<ReasoningEffort> choice) return;
            if (!UpdateModels(Provider, current => current.WithEffort(choice.Value))) return;
            ClearResults();
            RebuildPicker();
        };
        _prompt.TextChanged += (_, _) =>
        {
            _savePrompt.Stop();
            _savePrompt.Start();
            UpdateActions();
        };
        _savePrompt.Tick += (_, _) => CommitPrompt();
    }

    private void WireActions()
    {
        _saveKey.Click += (_, _) => SavePendingKey();
        _removeKey.Click += (_, _) =>
        {
            var removed = _enhancement.RemoveKey(Provider, out var message);
            ShowKeyState();
            Show(_keyStatus, message);
            if (!removed) return;
            _key.Clear();
            if (UpdateShared(current => current with { Enabled = false }, _keyStatus))
                RefreshSharedSettings(null, EventArgs.Empty);
        };
        _testConnection.Click += async (_, _) =>
        {
            if (!string.IsNullOrEmpty(_key.Text) && !SavePendingKey()) return;
            var models = Models;
            await RunAsync(_keyStatus, async token => await _enhancement.TestConnectionAsync(models, token));
        };
        _refresh.Click += async (_, _) =>
        {
            var provider = Provider;
            await RunAsync(_modelStatus, async token =>
            {
                var found = await _enhancement.RefreshModelsAsync(provider, token);
                token.ThrowIfCancellationRequested();
                if (!UpdateModels(provider, current => current.WithModels(found))) return null;
                RebuildPicker();
                return $"Found {found.Count} models. Test the selected model to confirm it works.";
            });
        };
        _useCustomModel.Click += (_, _) =>
        {
            var model = _customModel.Text?.Trim();
            if (!string.IsNullOrEmpty(model) && UseModel(model)) _customModel.Clear();
        };
        _testSpeed.Click += async (_, _) =>
        {
            var models = Models;
            await RunAsync(_modelStatus, async token =>
            {
                var result = await _enhancement.TestModelAsync(models, prompt: null, token);
                token.ThrowIfCancellationRequested();
                if (!UpdateModels(models.Provider, current => current.WithTiming(result.Model, result.Effort, result.Elapsed)))
                    return null;
                RebuildPicker();
                return $"{models.NameFor(result.Model)} answered in {Seconds(result.Elapsed)} seconds.";
            });
        };
        _testPrompt.Click += async (_, _) =>
        {
            if (!CommitPrompt()) return;
            var (models, prompt) = (Models, _settings.Data.OpenAi.Prompt);
            ClearPreview();
            await RunAsync(_promptStatus, async token =>
            {
                var result = await _enhancement.TestModelAsync(models, prompt, token);
                token.ThrowIfCancellationRequested();
                _preview.Text = result.Text;
                _preview.IsVisible = true;
                return $"{models.NameFor(result.Model)} answered in {Seconds(result.Elapsed)} seconds:";
            });
        };
    }

    private static string Seconds(TimeSpan elapsed) => elapsed.TotalSeconds.ToString("0.00", CultureInfo.CurrentCulture);

    private void ChooseProvider(AiProvider provider)
    {
        if (_synchronizing || provider == Provider) return;
        if (Save(data => data with { AiProvider = provider }, _providerStatus))
        {
            _request?.Cancel();
            // An unsaved key belongs to the provider that was showing when it was typed.
            _key.Clear();
            _customModel.Clear();
            ClearResults();
        }
        ShowProvider();
    }

    private void ShowProvider()
    {
        var claude = Provider == AiProvider.Claude;
        _synchronizing = true;
        _claude.IsChecked = claude;
        _openAi.IsChecked = !claude;
        _synchronizing = false;

        var (company, subscription, keys) = claude
            ? ("Anthropic", "a Claude subscription", "https://platform.claude.com/settings/keys")
            : ("OpenAI", "a ChatGPT subscription", "https://platform.openai.com/api-keys");
        _dataNote.Text = $"Sends each transcript and your prompt to {company} after local cleanup. Audio stays on this PC. If enhancement fails, the local text is used.";
        _keyHeading.Text = $"{Provider.Name()} API key";
        _keyNote.Text = $"Stored in Windows Credential Manager. Requests and tests use paid tokens billed to your {company} API account, which is separate from {subscription}.";
        _keyLink.NavigateUri = new Uri(keys);
        ShowKeyState();
        RebuildPicker();
    }

    private void ShowKeyState()
    {
        var saved = _enhancement.HasKey(Provider);
        _keyState.Text = !_enhancement.HasCredentialStore ? "Windows Credential Manager is unavailable." : saved switch
        {
            true => "A key is saved.",
            false => "No key saved yet.",
            null => "Windows Credential Manager could not read the saved key.",
        };
        _key.Watermark = saved == true ? "Enter a new key to replace it" : "Enter your API key";
        _removeKey.IsVisible = saved != false;
    }

    private bool SavePendingKey()
    {
        var saved = _enhancement.SaveKey(Provider, _key.Text ?? "", out var message);
        if (saved)
        {
            _key.Clear();
            ShowKeyState();
        }
        Show(_keyStatus, message);
        return saved;
    }

    private bool UseModel(string model)
    {
        if (!UpdateModels(Provider, current => current with { Model = model })) return false;
        ClearResults();
        RebuildPicker();
        return true;
    }

    private bool CommitPrompt()
    {
        _savePrompt.Stop();
        return UpdateShared(current => current with { Prompt = _prompt.Text ?? "" }, _promptStatus);
    }

    private bool UpdateShared(Func<OpenAiSettings, OpenAiSettings> change, TextBlock status) =>
        Save(data => data with { OpenAi = change(data.OpenAi) }, status);

    private bool UpdateModels(AiProvider provider, Func<AiModelSettings, AiModelSettings> change) =>
        Save(data => data.WithModels(change(data.ModelsFor(provider))), _modelStatus);

    private bool Save(Func<SettingsData, SettingsData> change, TextBlock status)
    {
        var current = _settings.Data;
        var update = change(current);
        if (update == current) return true;
        try
        {
            _settings.Update(update);
            return true;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            Show(status, "Chit-Chat could not save these preferences.");
            return false;
        }
    }

    private async Task RunAsync(TextBlock status, Func<CancellationToken, Task<string?>> action)
    {
        if (_request is not null) return;
        using var request = new CancellationTokenSource();
        _request = request;
        Show(status, $"Contacting {Provider.Name()}…");
        UpdateActions();
        try
        {
            var message = await action(request.Token);
            request.Token.ThrowIfCancellationRequested();
            if (message is not null) Show(status, message);
        }
        catch (AiRequestException error)
        {
            Show(status, request.IsCancellationRequested ? "" : error.Message);
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested)
        {
            Show(status, "");
        }
        finally
        {
            _request = null;
            UpdateActions();
        }
    }

    private static void Show(TextBlock status, string message)
    {
        status.Text = message;
        status.IsVisible = message.Length > 0;
    }

    private void ClearResults()
    {
        foreach (var status in new[] { _providerStatus, _keyStatus, _modelStatus, _promptStatus }) Show(status, "");
        ClearPreview();
    }

    private void ClearPreview()
    {
        _preview.Text = null;
        _preview.IsVisible = false;
    }

    private void OnDictationStatusChanged(object? sender, EventArgs args) => Dispatcher.UIThread.Post(ShowLastDictation);

    private void RefreshSharedSettings(object? sender, EventArgs args)
    {
        _synchronizing = true;
        _enabled.IsChecked = _settings.Data.OpenAi.Enabled;
        _minimum.Value = Math.Max(0, _settings.Data.OpenAi.MinimumWords);
        _synchronizing = false;
        ShowLastDictation();
    }

    private void ShowLastDictation()
    {
        _lastDictation.Text = _enhancement.LastDictationStatus;
        _lastDictation.IsVisible = _settings.Data.OpenAi.Enabled && !string.IsNullOrEmpty(_lastDictation.Text);
    }

    private void RebuildPicker()
    {
        var preferences = Models;
        _synchronizing = true;
        try
        {
            var models = preferences.SortedModels(_settings.Data.OpenAi.Sort).Select(id =>
            {
                var label = preferences.SecondsFor(id) is { } seconds
                    ? string.Create(CultureInfo.CurrentCulture,
                        $"{preferences.NameFor(id)} · {seconds:0.00} s · {AiReasoning.Label(preferences.EffortFor(id))}")
                    : preferences.NameFor(id);
                return new Option<string>(id, label);
            }).ToArray();
            _model.ItemsSource = models;
            _model.SelectedItem = models.FirstOrDefault(model => model.Value == preferences.Model);

            var efforts = preferences.EffortOptions(preferences.Model)
                .Select(effort => new Option<ReasoningEffort>(effort, AiReasoning.Label(effort))).ToArray();
            _effort.ItemsSource = efforts;
            _effort.SelectedItem = efforts.Single(effort => effort.Value == preferences.EffortFor(preferences.Model));
            _effortHelp.Text = efforts.Length == 1
                ? "This model has no reasoning setting to choose."
                : "Lower effort is faster and uses fewer tokens.";
        }
        finally
        {
            _synchronizing = false;
            UpdateActions();
        }
    }

    private void UpdateActions()
    {
        var idle = _request is null;
        var hasStore = _enhancement.HasCredentialStore;
        _enabled.IsEnabled = hasStore;
        _key.IsEnabled = idle && hasStore;
        _saveKey.IsEnabled = idle && hasStore && !string.IsNullOrEmpty(_key.Text);
        _removeKey.IsEnabled = idle && hasStore;
        _testConnection.IsEnabled = _refresh.IsEnabled = _testSpeed.IsEnabled = idle && hasStore;
        _testPrompt.IsEnabled = idle && hasStore && !string.IsNullOrWhiteSpace(_prompt.Text);
        _useCustomModel.IsEnabled = idle && !string.IsNullOrWhiteSpace(_customModel.Text);
        _customModel.IsEnabled = _sort.IsEnabled = _model.IsEnabled = idle;
        _effort.IsEnabled = idle && _effort.ItemCount > 1;
    }

    private sealed record Option<T>(T Value, string Label)
    {
        public override string ToString() => Label;
    }
}
