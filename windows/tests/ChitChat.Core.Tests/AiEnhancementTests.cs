using System.ComponentModel;
using System.Net;
using System.Text;
using System.Text.Json;
using ChitChat.Abstractions;
using ChitChat.Core;
using Xunit;

namespace ChitChat.Core.Tests;

public sealed class AiEnhancementTests
{
    private const string FakeKey = "test-credential";

    [Fact]
    public async Task Sends_framed_text_to_responses_with_storage_off_and_only_the_selected_effort()
    {
        using var http = Http(async (request, cancellationToken) =>
        {
            Assert.Equal("https://api.openai.com/v1/responses", request.RequestUri?.AbsoluteUri);
            Assert.Equal(HttpMethod.Post, request.Method);
            Assert.Equal("Bearer", request.Headers.Authorization?.Scheme);
            Assert.Equal(FakeKey, request.Headers.Authorization?.Parameter);

            using var body = await ReadBodyAsync(request, cancellationToken);
            var fields = body.RootElement;
            Assert.Equal("gpt-5.4-mini", fields.GetProperty("model").GetString());
            Assert.False(fields.GetProperty("store").GetBoolean());
            Assert.Equal(8192, fields.GetProperty("max_output_tokens").GetInt32());
            Assert.Equal("none", fields.GetProperty("reasoning").GetProperty("effort").GetString());
            Assert.Equal("<transcript>\nCan you resend the slide?\n</transcript>", fields.GetProperty("input").GetString());
            Assert.StartsWith("Correct spelling.\n\nThe input is a dictated transcript", fields.GetProperty("instructions").GetString());
            return Completed("<transcript>Can you resend the slide?</transcript>");
        });

        var output = await new OpenAiClient(http).EnhanceAsync("Can you resend the slide?", FakeKey, "gpt-5.4-mini",
            "Correct spelling.", ReasoningEffort.Off);
        Assert.Equal("Can you resend the slide?", output);
    }

    [Fact]
    public async Task Uses_the_public_sample_for_a_connection_test_and_never_sends_saved_prompt()
    {
        using var http = Http(async (request, cancellationToken) =>
        {
            using var body = await ReadBodyAsync(request, cancellationToken);
            var fields = body.RootElement;
            Assert.Contains(AiEnhancement.Sample, fields.GetProperty("input").GetString());
            Assert.StartsWith(OpenAiSettings.DefaultPrompt, fields.GetProperty("instructions").GetString());
            Assert.False(fields.TryGetProperty("reasoning", out _));
            return Completed("Please send the updated agenda.");
        });

        var service = new AiEnhancement(_ => new MemoryKey(FakeKey), http);
        var settings = new OpenAiSettings { Enabled = false, MinimumWords = int.MaxValue, Prompt = "Never sent." };
        Assert.Contains("Connection verified", await service.TestConnectionAsync(settings));
    }

    [Fact]
    public async Task Prompt_preview_uses_custom_instructions_and_speed_uses_the_standard_prompt()
    {
        var expected = new Queue<string>(["Punctuate the sample.", OpenAiSettings.DefaultPrompt]);
        using var http = Http(async (request, cancellationToken) =>
        {
            using var body = await ReadBodyAsync(request, cancellationToken);
            Assert.Contains(AiEnhancement.Sample, body.RootElement.GetProperty("input").GetString());
            Assert.StartsWith(expected.Dequeue(), body.RootElement.GetProperty("instructions").GetString());
            return Completed("Please send the updated agenda.");
        });
        var service = new AiEnhancement(_ => new MemoryKey(FakeKey), http);
        var settings = new OpenAiSettings { Prompt = "Punctuate the sample." };

        var preview = await service.TestModelAsync(settings, settings.Prompt);
        var benchmark = await service.TestModelAsync(settings, prompt: null);
        Assert.Equal("Please send the updated agenda.", preview.Text);
        Assert.Equal(settings.Model, benchmark.Model);
        Assert.True(benchmark.Elapsed >= TimeSpan.Zero);
        Assert.Empty(expected);
    }

    [Fact]
    public async Task Refreshes_only_text_model_candidates_and_accepts_unknown_custom_model_as_default()
    {
        using var http = Http((request, _) =>
        {
            Assert.Equal("https://api.openai.com/v1/models", request.RequestUri?.AbsoluteUri);
            Assert.Equal(HttpMethod.Get, request.Method);
            return Task.FromResult(Json("""
                {"data":[{"id":"o3"},{"id":"gpt-4.1-mini"},{"id":"gpt-4o-realtime"},
                         {"id":"ft:example"},{"id":"text-embedding-3-small"},{"id":"gpt-4.1-mini"}]}
                """));
        });

        var result = await new OpenAiClient(http).ModelsAsync(FakeKey);
        Assert.Equal(["ft:example", "gpt-4.1-mini", "o3"], result.Select(model => model.Id));
        Assert.Equal([ReasoningEffort.ModelDefault], AiReasoning.OpenAiOptions("gpt-5-new-custom"));
        Assert.Contains(ReasoningEffort.Off, AiReasoning.OpenAiOptions("gpt-5.4-mini-2026-09-06"));
    }

    [Fact]
    public async Task Opt_in_gate_and_threshold_use_the_original_text_without_reading_the_key()
    {
        var key = new MemoryKey(FakeKey);
        using var http = Http((_, _) => throw new InvalidOperationException("The request must be skipped."));
        var service = new AiEnhancement(_ => key, http);

        var disabled = new SettingsData();
        Assert.Equal("Keep this stable.", await service.EnhanceAsync("Keep this stable.", "one two three four five", disabled, default));

        var enabled = disabled with { OpenAi = new OpenAiSettings { Enabled = true, MinimumWords = 3 } };
        Assert.Equal("Keep this stable.", await service.EnhanceAsync("Keep this stable.", "Café　…　②", enabled, default));
        Assert.Contains("2 words", service.LastDictationStatus);
        Assert.Equal(0, key.Reads);
    }

    [Theory]
    [InlineData("""{"status":"incomplete","output":[{"type":"message","content":[{"type":"output_text","text":"PARTIAL"}]}]}""")]
    [InlineData("""{"status":"completed","output":[{"type":"message","content":[{"type":"refusal"}]}]}""")]
    [InlineData("""{"status":"completed","output":[]}""")]
    [InlineData("""{"status":"completed","output":3}""")]
    public async Task Keeps_local_text_on_partial_refused_empty_or_unreadable_content(string response)
    {
        using var http = Http((_, _) => Task.FromResult(Json(response)));
        var service = new AiEnhancement(_ => new MemoryKey(FakeKey), http);
        var settings = Enabled(AiProvider.OpenAi);

        Assert.Equal("Local text.", await service.EnhanceAsync("Local text.", "example", settings, default));
        Assert.StartsWith("Used local text.", service.LastDictationStatus);
    }

    [Fact]
    public async Task Maps_rate_limits_to_safe_feedback_without_echoing_the_error_response()
    {
        using var http = Http((_, _) => Task.FromResult(Json("""{"message":"test-sensitive-server-text"}""",
            HttpStatusCode.TooManyRequests)));
        var service = new AiEnhancement(_ => new MemoryKey(FakeKey), http);
        var settings = Enabled(AiProvider.OpenAi);
        Assert.Equal("Local.", await service.EnhanceAsync("Local.", "example", settings, default));
        Assert.Contains("quota", service.LastDictationStatus);
        Assert.DoesNotContain("test-sensitive-server-text", service.LastDictationStatus);
    }

    [Fact]
    public async Task Propagates_dictation_cancellation_without_returning_a_fallback_for_insertion()
    {
        TaskCompletionSource pending = new(TaskCreationOptions.RunContinuationsAsynchronously);
        using var http = Http(async (_, cancellationToken) =>
        {
            pending.SetResult();
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            throw new InvalidOperationException();
        });
        var service = new AiEnhancement(_ => new MemoryKey(FakeKey), http);
        using var cancellation = new CancellationTokenSource();
        var settings = Enabled(AiProvider.OpenAi);

        var attempt = service.EnhanceAsync("Local.", "example", settings, cancellation.Token);
        await pending.Task.WaitAsync(TimeSpan.FromSeconds(3));
        await cancellation.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => attempt);
        Assert.Null(service.LastDictationStatus);
    }

    [Fact]
    public async Task Timed_out_transport_falls_back_but_keeps_the_caller_uncancelled()
    {
        using var http = Http(async (_, token) =>
        {
            await Task.Delay(Timeout.InfiniteTimeSpan, token);
            throw new InvalidOperationException();
        });
        http.Timeout = TimeSpan.FromMilliseconds(30);
        var service = new AiEnhancement(_ => new MemoryKey(FakeKey), http);
        var settings = Enabled(AiProvider.OpenAi);
        Assert.Equal("Local.", await service.EnhanceAsync("Local.", "example", settings, default));
        Assert.Contains("timed out", service.LastDictationStatus);
    }

    [Fact]
    public void Timing_ranks_measured_efforts_before_untested_models()
    {
        const string measured = "gpt-5.4-mini";
        var settings = new OpenAiSettings();
        var result = settings.WithEffort(ReasoningEffort.High)
            .WithTiming(measured, ReasoningEffort.High, TimeSpan.FromSeconds(0.75));

        Assert.Equal(measured, result.SortedModels(AiModelSort.Speed)[0]);
        Assert.Equal(0.75, result.SecondsFor(measured));
        Assert.Null(result.WithEffort(ReasoningEffort.Off).SecondsFor(measured));
    }

    [Fact]
    public void Preferences_round_trip_and_api_key_only_reaches_the_credential_store()
    {
        var folder = Directory.CreateTempSubdirectory("chitchat-openai-test-");
        try
        {
            var path = Path.Combine(folder.FullName, "settings.json");
            var preferences = new AppSettings(path);
            var store = new MemoryKey(null);
            var service = new AiEnhancement(_ => store);
            Assert.True(service.SaveKey(AiProvider.OpenAi, $"  {FakeKey}  ", out _));
            Assert.Equal(FakeKey, store.Read());
            Assert.False(service.SaveKey(AiProvider.OpenAi, "line\nbreak", out _));

            var edited = preferences.Data.OpenAi with { Enabled = true, MinimumWords = 7 };
            var models = edited.WithEffort(ReasoningEffort.High)
                .WithTiming(edited.Model, ReasoningEffort.High, TimeSpan.FromSeconds(0.9));
            preferences.Update(preferences.Data.WithModels(models));
            var persisted = new AppSettings(path).Data.OpenAi;
            Assert.True(persisted.Enabled);
            Assert.Equal(7, persisted.MinimumWords);
            Assert.Equal(ReasoningEffort.High, persisted.EffortFor(edited.Model));
            Assert.Equal(0.9, persisted.SecondsFor(edited.Model));
            Assert.DoesNotContain(FakeKey, File.ReadAllText(path));
            Assert.True(service.RemoveKey(AiProvider.OpenAi, out _));
            Assert.Null(store.Read());
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task Storage_failure_has_safe_feedback_and_local_fallback()
    {
        var service = new AiEnhancement(_ => new FailingKey());
        Assert.False(service.SaveKey(AiProvider.OpenAi, FakeKey, out var saveMessage));
        Assert.Contains("Windows Credential Manager", saveMessage);
        Assert.DoesNotContain(FakeKey, saveMessage);

        var settings = Enabled(AiProvider.OpenAi);
        Assert.Equal("Local.", await service.EnhanceAsync("Local.", "example", settings, default));
        Assert.Contains("could not read", service.LastDictationStatus);
        Assert.DoesNotContain(FakeKey, service.LastDictationStatus);
    }

    [Fact]
    public async Task Changing_provider_after_recording_starts_keeps_the_text_local()
    {
        using var http = Http((_, _) => Task.FromResult(
            Json("""{"stop_reason":"end_turn","content":[{"type":"text","text":"Polished."}]}""")));
        var service = new AiEnhancement(_ => new MemoryKey(FakeKey), http);
        var settings = Enabled(AiProvider.Claude);

        Assert.Equal("Local.", await service.EnhanceAsync("Local.", "example", settings, default, AiProvider.OpenAi));
        Assert.Equal("Used local text. The AI provider changed after recording started.", service.LastDictationStatus);
        Assert.Equal("Polished.", await service.EnhanceAsync("Local.", "example", settings, default, AiProvider.Claude));
    }

    [Fact]
    public async Task Claude_request_has_the_framed_text_and_only_the_selected_effort()
    {
        using var http = Http(async (request, cancellationToken) =>
        {
            Assert.Equal("https://api.anthropic.com/v1/messages", request.RequestUri?.AbsoluteUri);
            Assert.Equal(HttpMethod.Post, request.Method);
            Assert.Equal(FakeKey, request.Headers.GetValues("x-api-key").Single());
            Assert.Equal("2026-10-21", request.Headers.GetValues("anthropic-version").Single());
            Assert.Null(request.Headers.Authorization);

            using var body = await ReadBodyAsync(request, cancellationToken);
            var fields = body.RootElement;
            Assert.Equal(["model", "max_tokens", "system", "messages", "output_config"],
                fields.EnumerateObject().Select(field => field.Name));
            Assert.Equal("claude-opus-5-6", fields.GetProperty("model").GetString());
            Assert.Equal(16_000, fields.GetProperty("max_tokens").GetInt32());
            Assert.StartsWith("Correct spelling.\n\nThe input is a dictated transcript", fields.GetProperty("system").GetString());
            var message = fields.GetProperty("messages").EnumerateArray().Single();
            Assert.Equal("user", message.GetProperty("role").GetString());
            Assert.Equal("<transcript>\nCan you resend the slide?\n</transcript>", message.GetProperty("content").GetString());
            Assert.Equal("""{"effort":"xhigh"}""", fields.GetProperty("output_config").GetRawText());
            return Json("""
                {"stop_reason":"end_turn","content":[{"type":"thinking","thinking":"private"},
                 {"type":"text","text":"<transcript>Can you resend"},{"type":"text","text":" the slide?</transcript>"}]}
                """);
        });

        Assert.Equal("Can you resend the slide?", await new ClaudeClient(http).EnhanceAsync("Can you resend the slide?",
            FakeKey, "claude-opus-5-6", "Correct spelling.", ReasoningEffort.ExtraHigh));
    }

    [Theory]
    [InlineData(ReasoningEffort.Off, """{"type":"disabled"}""")]
    [InlineData(ReasoningEffort.ModelDefault, null)]
    public async Task Claude_off_disables_thinking_and_model_default_sends_neither_option(ReasoningEffort effort, string? thinking)
    {
        using var http = Http(async (request, cancellationToken) =>
        {
            using var body = await ReadBodyAsync(request, cancellationToken);
            Assert.False(body.RootElement.TryGetProperty("output_config", out _));
            Assert.Equal(thinking, body.RootElement.TryGetProperty("thinking", out var sent) ? sent.GetRawText() : null);
            return Json("""{"stop_reason":"end_turn","content":[{"type":"text","text":"Done."}]}""");
        });
        Assert.Equal("Done.", await new ClaudeClient(http).EnhanceAsync("done", FakeKey, "claude-haiku-5-5", "Polish.", effort));
    }

    [Theory]
    [InlineData("""{"stop_reason":"max_tokens","content":[{"type":"text","text":"PARTIAL"}]}""", "did not finish")]
    [InlineData("""{"stop_reason":"refusal","content":[{"type":"text","text":"PARTIAL"}]}""", "usable text")]
    [InlineData("""{"stop_reason":"end_turn","content":[{"type":"thinking","thinking":"x"}]}""", "usable text")]
    [InlineData("""{"stop_reason":"end_turn","content":3}""", "unreadable")]
    [InlineData("""{"content":[]}""", "unreadable")]
    [InlineData("[]", "unreadable")]
    public async Task Claude_keeps_local_text_unless_the_answer_is_complete(string response, string reason)
    {
        using var http = Http((_, _) => Task.FromResult(Json(response)));
        var service = new AiEnhancement(_ => new MemoryKey(FakeKey), http);
        Assert.Equal("Local text.", await service.EnhanceAsync("Local text.", "example", Enabled(AiProvider.Claude), default));
        Assert.StartsWith("Used local text. Claude", service.LastDictationStatus);
        Assert.Contains(reason, service.LastDictationStatus);
    }

    [Theory]
    [InlineData(401, "rejected the API key")]
    [InlineData(402, "billing")]
    [InlineData(403, "permission")]
    [InlineData(404, "unavailable")]
    [InlineData(429, "spend cap")]
    [InlineData(529, "overloaded")]
    public async Task Claude_errors_have_safe_feedback(int status, string expected)
    {
        using var http = Http((_, _) => Task.FromResult(Json("""{"error":"test-sensitive-server-text"}""", (HttpStatusCode)status)));
        var error = await Assert.ThrowsAsync<AiRequestException>(() => new ClaudeClient(http).ModelsAsync(FakeKey));
        Assert.Contains(expected, error.Message);
        Assert.Contains("Claude", error.Message);
        Assert.DoesNotContain("sensitive", error.Message);
    }

    [Fact]
    public async Task Claude_catalog_keeps_reported_efforts_and_falls_back_to_the_known_ones()
    {
        using var http = Http((request, _) =>
        {
            Assert.Equal("https://api.anthropic.com/v1/models?limit=1000", request.RequestUri?.AbsoluteUri);
            return Task.FromResult(Json("""
                {"data":[
                  {"id":"claude-nova-9","display_name":"Nova","capabilities":{"effort":{"supported":true,
                    "low":{"supported":true},"medium":{"supported":false},"high":{"supported":true},"xhigh":null}}},
                  {"id":"claude-sonnet-4-6","capabilities":{"effort":{"supported":false,"low":{"supported":true}}}},
                  {"id":"claude-opus-4-5-20251101","capabilities":null},
                  {"display_name":"No ID"}]}
                """));
        });

        var folder = Directory.CreateTempSubdirectory("chitchat-claude-test-");
        try
        {
            var path = Path.Combine(folder.FullName, "settings.json");
            var saved = new AppSettings(path);
            saved.Update(saved.Data.WithModels(saved.Data.Claude.WithModels(await new ClaudeClient(http).ModelsAsync(FakeKey))));
            var claude = new AppSettings(path).Data.Claude;

            Assert.Equal(["claude-nova-9", "claude-sonnet-4-6", "claude-opus-4-5-20251101"], claude.Models);
            Assert.Equal([ReasoningEffort.ModelDefault, ReasoningEffort.Low, ReasoningEffort.High], claude.EffortOptions("claude-nova-9"));
            Assert.Equal([ReasoningEffort.ModelDefault, ReasoningEffort.Off], claude.EffortOptions("claude-sonnet-4-6"));
            Assert.Equal([ReasoningEffort.ModelDefault, ReasoningEffort.Low, ReasoningEffort.Medium, ReasoningEffort.High],
                claude.EffortOptions("claude-opus-4-5-20251101"));
        }
        finally { folder.Delete(recursive: true); }
    }

    [Fact]
    public void Claude_starts_at_low_effort_and_remembers_an_explicit_model_default()
    {
        var claude = new ClaudeSettings();
        Assert.Equal("claude-opus-5-6", claude.Model);
        Assert.Equal(ReasoningEffort.Low, claude.EffortFor("claude-opus-5-6"));
        Assert.Equal(ReasoningEffort.ModelDefault, claude.EffortFor("claude-haiku-4-5"));
        Assert.Equal(ReasoningEffort.ModelDefault, claude.WithEffort(ReasoningEffort.ModelDefault).EffortFor("claude-opus-5-6"));
        Assert.DoesNotContain(ReasoningEffort.Off, claude.EffortOptions("claude-opus-5-6"));
        Assert.Contains(ReasoningEffort.Off, claude.EffortOptions("claude-haiku-5-5"));
        Assert.Equal(ReasoningEffort.ModelDefault, new OpenAiSettings().EffortFor("gpt-5.4-mini"));
    }

    [Theory]
    [InlineData("claude-opus-5-6", "Claude Opus 5.6")]
    [InlineData("claude-sonnet-5", "Claude Sonnet 5")]
    [InlineData("claude-opus-4-20250514", "claude-opus-4-20250514")]
    [InlineData("my-model", "my-model")]
    public void Claude_model_names_are_readable(string id, string name) => Assert.Equal(name, new ClaudeSettings().NameFor(id));

    [Fact]
    public void Settings_saved_before_claude_keep_every_openai_preference()
    {
        var path = Path.GetTempFileName();
        try
        {
            File.WriteAllText(path, """
                {"PushToTalkKey":163,"OpenAi":{"Enabled":true,"MinimumWords":9,"Model":"gpt-5.5","Prompt":"Mine.","Sort":1,
                 "Models":["gpt-5.5","o3"],"Efforts":{"gpt-5.5":6},"Timings":{"gpt-5.5|6":1.5}},"KeepHistory":false}
                """);
            var data = new AppSettings(path).Data;
            Assert.Equal(AiProvider.OpenAi, data.AiProvider);
            Assert.True(data.OpenAi.Enabled);
            Assert.Equal(9, data.OpenAi.MinimumWords);
            Assert.Equal("Mine.", data.OpenAi.Prompt);
            Assert.Equal(AiModelSort.Speed, data.OpenAi.Sort);
            Assert.Equal("gpt-5.5", data.OpenAi.Model);
            Assert.Equal(["gpt-5.5", "o3"], data.OpenAi.Models);
            Assert.Equal(ReasoningEffort.ExtraHigh, data.OpenAi.EffortFor("gpt-5.5"));
            Assert.Equal(1.5, data.OpenAi.SecondsFor("gpt-5.5"));
            Assert.Equal("claude-opus-5-6", data.Claude.Model);
            Assert.False(data.KeepHistory);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public async Task Each_provider_uses_its_own_key_model_and_results()
    {
        var keys = new Dictionary<AiProvider, MemoryKey> { [AiProvider.OpenAi] = new(null), [AiProvider.Claude] = new(null) };
        using var http = Http((request, _) =>
        {
            Assert.Equal("api.anthropic.com", request.RequestUri?.Host);
            Assert.Equal("claude-key", request.Headers.GetValues("x-api-key").Single());
            return Task.FromResult(Json("""{"stop_reason":"end_turn","content":[{"type":"text","text":"Polished."}]}"""));
        });
        var service = new AiEnhancement(provider => keys[provider], http);
        Assert.True(service.SaveKey(AiProvider.Claude, "claude-key", out _));
        Assert.True(service.HasKey(AiProvider.Claude));
        Assert.False(service.HasKey(AiProvider.OpenAi));

        var settings = Enabled(AiProvider.Claude);
        Assert.Equal("Polished.", await service.EnhanceAsync("Local.", "example", settings, default));
        Assert.Equal("Last dictation enhanced with Claude Opus 5.6 (Low).", service.LastDictationStatus);
        Assert.Equal("Local.", await service.EnhanceAsync("Local.", "example", settings with { AiProvider = AiProvider.OpenAi }, default));
        Assert.Contains("Save an OpenAI API key", service.LastDictationStatus);

        var updated = settings.WithModels(settings.Claude.WithTiming("claude-opus-5-6", ReasoningEffort.Low, TimeSpan.FromSeconds(1)));
        Assert.Same(settings.OpenAi, updated.OpenAi);
        Assert.Equal(1, updated.Claude.SecondsFor("claude-opus-5-6"));
    }

    private static SettingsData Enabled(AiProvider provider) =>
        new() { AiProvider = provider, OpenAi = new OpenAiSettings { Enabled = true, MinimumWords = 0 } };

    private static async Task<JsonDocument> ReadBodyAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        Assert.NotNull(request.Content);
        return JsonDocument.Parse(await request.Content.ReadAsStringAsync(cancellationToken));
    }

    private static HttpClient Http(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send) =>
        new(new StubHandler(send));

    private static HttpResponseMessage Completed(string text) => Json(
        "{\"status\":\"completed\",\"output\":[{\"type\":\"message\",\"content\":[{\"type\":\"output_text\",\"text\":" +
        JsonSerializer.Serialize(text) + "}]}]}");

    private static HttpResponseMessage Json(string body, HttpStatusCode status = HttpStatusCode.OK) =>
        new(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    private sealed class StubHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            send(request, cancellationToken);
    }

    private sealed class MemoryKey(string? key) : IApiKeyStore
    {
        internal int Reads { get; private set; }

        public string? Read()
        {
            Reads++;
            return key;
        }
        public void Save(string value) => key = value;
        public void Remove() => key = null;
    }

    private sealed class FailingKey : IApiKeyStore
    {
        public string? Read() => throw new Win32Exception(FakeKey);
        public void Save(string key) => throw new Win32Exception(key);
        public void Remove() => throw new Win32Exception(FakeKey);
    }
}
