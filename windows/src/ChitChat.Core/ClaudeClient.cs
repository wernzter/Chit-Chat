using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.Json.Serialization;
using ChitChat.Abstractions;

namespace ChitChat.Core;

/// <summary>Small HTTPS client for the Claude model catalog and Messages endpoint.</summary>
/// <param name="httpClient">Optional HTTP client for testing.</param>
public sealed class ClaudeClient(HttpClient? httpClient = null) : AiClient(httpClient)
{
    private const string ApiVersion = "2026-10-21";
    private static readonly Uri CatalogEndpoint = new("https://api.anthropic.com/v1/models?limit=1000");
    private static readonly Uri MessagesEndpoint = new("https://api.anthropic.com/v1/messages");
    private static readonly ReasoningEffort[] Levels =
        [ReasoningEffort.Low, ReasoningEffort.Medium, ReasoningEffort.High, ReasoningEffort.ExtraHigh, ReasoningEffort.Maximum];

    private protected override AiProvider Provider => AiProvider.Claude;

    private protected override void Authorize(HttpRequestHeaders headers, string key)
    {
        headers.Add("x-api-key", key);
        headers.Add("anthropic-version", ApiVersion);
    }

    /// <inheritdoc />
    public override async Task<IReadOnlyList<AiModel>> ModelsAsync(string key, CancellationToken cancellationToken = default)
    {
        using var document = await SendAsync(CatalogEndpoint, key, body: null, cancellationToken).ConfigureAwait(false);
        if (!TryArray(document.RootElement, "data", out var models)) throw InvalidResponse();

        return models.EnumerateArray()
            .Where(entry => !string.IsNullOrWhiteSpace(ReadString(entry, "id")))
            .Select(entry => new AiModel(ReadString(entry, "id")!, ReadEffortLevels(entry)))
            .DistinctBy(model => model.Id, StringComparer.Ordinal).ToArray();
    }

    /// <inheritdoc />
    public override async Task<string> EnhanceAsync(string text, string key, string model, string prompt,
                                                    ReasoningEffort effort, CancellationToken cancellationToken = default)
    {
        RequireInput(model, prompt);
        var request = new MessageRequest(model, 16_000, Instructions(prompt), [new("user", Frame(text))],
            effort is ReasoningEffort.ModelDefault or ReasoningEffort.Off ? null : new(AiReasoning.ApiName(effort)),
            effort == ReasoningEffort.Off ? new("disabled") : null);
        var json = JsonSerializer.Serialize(request, ClaudeJsonContext.Default.MessageRequest);
        using var document = await SendAsync(MessagesEndpoint, key, json, cancellationToken).ConfigureAwait(false);
        return ReadMessage(document.RootElement);
    }

    private string ReadMessage(JsonElement result)
    {
        switch (ReadString(result, "stop_reason"))
        {
            case "end_turn": break;
            case "refusal": throw NoUsableText();
            case null: throw InvalidResponse();
            default: throw Unfinished();
        }
        if (!TryArray(result, "content", out var content)) throw InvalidResponse();
        return Unframe(string.Concat(content.EnumerateArray()
            .Where(block => ReadString(block, "type") == "text").Select(block => ReadString(block, "text"))));
    }

    private static ReasoningEffort[]? ReadEffortLevels(JsonElement model)
    {
        if (!TryObject(model, "capabilities", out var capabilities) || !TryObject(capabilities, "effort", out var effort) ||
            !effort.TryGetProperty("supported", out _)) return null;
        return IsSupported(effort)
            ? Levels.Where(level => TryObject(effort, AiReasoning.ApiName(level), out var entry) && IsSupported(entry)).ToArray()
            : [];
    }

    private static bool TryObject(JsonElement element, string name, out JsonElement child)
    {
        child = default;
        return element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out child) &&
               child.ValueKind == JsonValueKind.Object;
    }

    private static bool IsSupported(JsonElement capability) =>
        capability.TryGetProperty("supported", out var supported) && supported.ValueKind == JsonValueKind.True;
}

internal sealed record MessageRequest(string Model, int MaxTokens, string System, InputMessage[] Messages,
                                      OutputOption? OutputConfig, ThinkingOption? Thinking);
internal sealed record InputMessage(string Role, string Content);
internal sealed record OutputOption(string Effort);
internal sealed record ThinkingOption(string Type);

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.SnakeCaseLower,
                             DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(MessageRequest))]
internal sealed partial class ClaudeJsonContext : JsonSerializerContext;
