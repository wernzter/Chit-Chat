using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.Json.Serialization;
using ChitChat.Abstractions;

namespace ChitChat.Core;

/// <summary>Small HTTPS client for the OpenAI text catalog and Responses endpoint.</summary>
/// <param name="httpClient">Optional HTTP client for testing.</param>
public sealed class OpenAiClient(HttpClient? httpClient = null) : AiClient(httpClient)
{
    private static readonly Uri CatalogEndpoint = new("https://api.openai.com/v1/models");
    private static readonly Uri ResponsesEndpoint = new("https://api.openai.com/v1/responses");
    private static readonly string[] ExcludedModelParts =
        ["audio", "realtime", "transcribe", "tts", "image", "search", "deep-research", "instruct"];

    private protected override AiProvider Provider => AiProvider.OpenAi;

    private protected override void Authorize(HttpRequestHeaders headers, string key) =>
        headers.Authorization = new AuthenticationHeaderValue("Bearer", key);

    /// <summary>Fetches model IDs likely to accept text. The catalog cannot confirm Responses compatibility.</summary>
    /// <param name="key">OpenAI API key.</param>
    /// <param name="cancellationToken">Cancels the request.</param>
    public override async Task<IReadOnlyList<AiModel>> ModelsAsync(string key, CancellationToken cancellationToken = default)
    {
        using var document = await SendAsync(CatalogEndpoint, key, body: null, cancellationToken).ConfigureAwait(false);
        if (!TryArray(document.RootElement, "data", out var models)) throw InvalidResponse();

        return models.EnumerateArray().Select(entry => ReadString(entry, "id")).OfType<string>()
            .Where(IsTextCandidate).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)
            .Select(id => new AiModel(id)).ToArray();
    }

    /// <inheritdoc />
    public override async Task<string> EnhanceAsync(string text, string key, string model, string prompt,
                                                    ReasoningEffort effort, CancellationToken cancellationToken = default)
    {
        RequireInput(model, prompt);
        if (!AiReasoning.OpenAiOptions(model).Contains(effort))
            throw new AiRequestException("The selected model does not support this reasoning effort.");

        var reasoning = effort == ReasoningEffort.ModelDefault ? null : new ReasoningOption(AiReasoning.ApiName(effort));
        var request = new ResponseRequest(model, Instructions(prompt), Frame(text), reasoning);
        var json = JsonSerializer.Serialize(request, OpenAiJsonContext.Default.ResponseRequest);
        using var document = await SendAsync(ResponsesEndpoint, key, json, cancellationToken).ConfigureAwait(false);
        return ReadOutput(document.RootElement);
    }

    private string ReadOutput(JsonElement result)
    {
        var status = ReadString(result, "status") ?? throw InvalidResponse();
        if (status != "completed") throw Unfinished();
        if (!TryArray(result, "output", out var output)) throw InvalidResponse();

        var parts = new List<string>();
        foreach (var item in output.EnumerateArray())
        {
            if (ReadString(item, "type") != "message" || !TryArray(item, "content", out var content)) continue;
            foreach (var part in content.EnumerateArray())
            {
                var type = ReadString(part, "type");
                if (type == "refusal") throw NoUsableText();
                if (type == "output_text" && ReadString(part, "text") is { } text) parts.Add(text);
            }
        }

        return Unframe(string.Join('\n', parts));
    }

    private static bool IsTextCandidate(string id)
    {
        var name = id.ToLowerInvariant();
        var textFamily = name.StartsWith("gpt-", StringComparison.Ordinal) ||
                         name.StartsWith("chatgpt-", StringComparison.Ordinal) ||
                         name.StartsWith("ft:", StringComparison.Ordinal) ||
                         (name.Length >= 2 && name[0] == 'o' && char.IsAsciiDigit(name[1]));
        return textFamily && !ExcludedModelParts.Any(part => name.Contains(part, StringComparison.Ordinal));
    }
}

internal sealed record ReasoningOption([property: JsonPropertyName("effort")] string Effort);

internal sealed record ResponseRequest(
    [property: JsonPropertyName("model")] string Model,
    [property: JsonPropertyName("instructions")] string Instructions,
    [property: JsonPropertyName("input")] string Input,
    [property: JsonPropertyName("reasoning"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] ReasoningOption? Reasoning)
{
    [JsonPropertyName("store")]
    public bool Store { get; init; }
    [JsonPropertyName("max_output_tokens")]
    public int MaxOutputTokens { get; init; } = 8192;
}

[JsonSerializable(typeof(ResponseRequest))]
internal sealed partial class OpenAiJsonContext : JsonSerializerContext;
