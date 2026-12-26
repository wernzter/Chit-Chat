import Foundation
import Testing
@testable import ChitChat

private func reply(_ request: URLRequest, _ json: String, status: Int = 200) -> (Data, HTTPURLResponse) {
    (Data(json.utf8), HTTPURLResponse(url: request.url!, statusCode: status, httpVersion: nil, headerFields: nil)!)
}

private let polished = #"{"stop_reason":"end_turn","content":[{"type":"thinking","thinking":""},{"type":"text","text":"Polished text."}]}"#

struct ClaudeClientTests {
    private func sentBody(effort: ReasoningEffort) async throws -> [String: Any] {
        nonisolated(unsafe) var body: [String: Any] = [:]
        let client = ClaudeClient(transport: { request in
            #expect(request.url?.absoluteString == "https://api.anthropic.com/v1/messages")
            #expect(request.httpMethod == "POST")
            #expect(request.value(forHTTPHeaderField: "x-api-key") == "test-only-key")
            #expect(request.value(forHTTPHeaderField: "anthropic-version") == "2026-10-21")
            #expect(request.value(forHTTPHeaderField: "Authorization") == nil)
            body = try #require(JSONSerialization.jsonObject(with: request.httpBody!) as? [String: Any])
            return reply(request, polished)
        })
        let text = try await client.enhance("source words", key: "test-only-key", model: "claude-haiku-5-5",
                                            prompt: "Fix grammar.", effort: effort)
        #expect(text == "Polished text.")
        return body
    }

    @Test func sendsMessagesRequestWithSeparatePrompt() async throws {
        let body = try await sentBody(effort: .low)
        #expect(body["system"] as? String == TranscriptFraming.instructions("Fix grammar."))
        #expect((body["messages"] as? [[String: String]]) == [["role": "user", "content": TranscriptFraming.input("source words")]])
        #expect(body["model"] as? String == "claude-haiku-5-5")
        #expect(body["max_tokens"] as? Int == 16_000)
        #expect((body["output_config"] as? [String: String]) == ["effort": "low"])
        #expect(body["thinking"] == nil)
    }

    @Test func offDisablesThinkingAndModelDefaultSendsNeither() async throws {
        let off = try await sentBody(effort: .off)
        #expect((off["thinking"] as? [String: String]) == ["type": "disabled"])
        #expect(off["output_config"] == nil)
        let standard = try await sentBody(effort: .modelDefault)
        #expect(standard["thinking"] == nil && standard["output_config"] == nil)
    }

    @Test(arguments: [
        (#"{"stop_reason":"max_tokens","content":[{"type":"text","text":"Partial"}]}"#, AIError.incomplete),
        (#"{"stop_reason":"refusal","content":[{"type":"text","text":"Partial"}]}"#, .noText),
        (#"{"stop_reason":"end_turn","content":[]}"#, .noText),
        ("not-json", .invalidResponse)
    ])
    func rejectsUnfinishedRefusedEmptyAndMalformedOutput(json: String, expected: AIError) {
        #expect(throws: expected) { try ClaudeClient.output(from: Data(json.utf8)) }
    }

    @Test func catalogReportsEffortLevels() async throws {
        let client = ClaudeClient(transport: { request in
            #expect(request.httpMethod == "GET")
            #expect(request.url?.absoluteString == "https://api.anthropic.com/v1/models?limit=1000")
            return reply(request, #"""
            {"data":[
              {"id":"claude-new-6","capabilities":{"effort":{"supported":true,"low":{"supported":true},"medium":{"supported":true},"high":{"supported":true},"xhigh":{"supported":false}}}},
              {"id":"claude-old","capabilities":{"effort":{"supported":false}}},
              {"id":"claude-unknown","capabilities":null}
            ]}
            """#)
        })
        #expect(try await client.models(key: "test") == [
            AIModel(id: "claude-new-6", efforts: [.low, .medium, .high]),
            AIModel(id: "claude-old", efforts: []),
            AIModel(id: "claude-unknown", efforts: nil)
        ])
    }

    @Test func namesFollowThePublishedForm() {
        #expect(AIProvider.displayName("claude-opus-5-6") == "Claude Opus 5.6")
        #expect(AIProvider.displayName("claude-fable-5") == "Claude Fable 5")
        #expect(AIProvider.displayName("claude-haiku-4-5-20251001") == "claude-haiku-4-5-20251001")
        #expect(AIProvider.displayName("gpt-6-luna") == "gpt-6-luna")
    }
}

@MainActor struct AIProviderTests {
    private func defaults() -> (UserDefaults, String) {
        let name = "ChitChatProviderTests.\(UUID())"
        return (UserDefaults(suiteName: name)!, name)
    }

    @Test func existingOpenAISettingsSurviveAndClaudeKeepsItsOwn() {
        let (defaults, name) = defaults()
        defer { defaults.removePersistentDomain(forName: name) }
        defaults.set(true, forKey: "openAI.enabled")
        defaults.set("gpt-6-luna", forKey: "openAI.model")
        defaults.set(["gpt-5.6-luna": "none"], forKey: "openAI.efforts")
        let ai = AIEnhancement(defaults: defaults, readKey: { _ in nil })
        #expect(ai.provider == .openAI && ai.enabled && ai.model == "gpt-6-luna")
        #expect(ai.effort(for: "gpt-5.6-luna") == .off)
        ai.prompt = "Shared prompt"
        ai.provider = .claude
        #expect(ai.model == "claude-opus-5-6" && ai.enabled && ai.prompt == "Shared prompt")
        ai.model = "claude-haiku-5-5"
        ai.effort = .off
        let reloaded = AIEnhancement(defaults: defaults, readKey: { _ in nil })
        #expect(reloaded.provider == .claude && reloaded.model == "claude-haiku-5-5" && reloaded.effort == .off)
        reloaded.provider = .openAI
        #expect(reloaded.model == "gpt-6-luna")
    }

    @Test func claudeStartsAtLowEffortAndRemembersModelDefault() {
        let (defaults, name) = defaults()
        defer { defaults.removePersistentDomain(forName: name) }
        let ai = AIEnhancement(defaults: defaults, readKey: { _ in nil })
        #expect(ai.effort == .modelDefault)
        ai.provider = .claude
        #expect(ai.effort == .low && !ai.effortOptions.contains(.off))
        ai.effort = .modelDefault
        #expect(AIEnhancement(defaults: defaults, readKey: { _ in nil }).effort == .modelDefault)
        ai.model = "claude-haiku-4-5"
        #expect(ai.effortOptions == [.modelDefault] && ai.effort == .modelDefault)
    }

    @Test func dictationUsesOnlyTheSelectedProvidersKeyAndEndpoint() async throws {
        let (defaults, name) = defaults()
        defer { defaults.removePersistentDomain(forName: name) }
        let ai = AIEnhancement(defaults: defaults, openAI: OpenAIClient(transport: { _ in
            Issue.record("Claude dictation reached OpenAI")
            throw AIError.invalidResponse
        }), claude: ClaudeClient(transport: { reply($0, polished) }), readKey: { provider in
            #expect(provider == .claude)
            return "test-only-claude"
        })
        ai.provider = .claude
        ai.enabled = true
        #expect(try await ai.enhance("Local text") == "Polished text.")
        #expect(ai.lastDictationStatus == "Last dictation enhanced with Claude Opus 5.6 (Low).")
    }

    @Test func changingProviderAfterRecordingStartsKeepsTheTextLocal() async throws {
        let (defaults, name) = defaults()
        defer { defaults.removePersistentDomain(forName: name) }
        let ai = AIEnhancement(defaults: defaults, claude: ClaudeClient(transport: { reply($0, polished) }),
                               readKey: { _ in "test" })
        ai.enabled = true
        ai.provider = .claude
        #expect(try await ai.enhance("Local text", startedWith: .openAI) == "Local text")
        #expect(ai.lastDictationStatus == "Used local text: the AI provider changed after recording started.")
        #expect(try await ai.enhance("Local text", startedWith: .claude) == "Polished text.")
    }

    @Test func refreshPersistsReportedEffortsAndSurvivesAProviderSwitch() async {
        let (defaults, name) = defaults()
        defer { defaults.removePersistentDomain(forName: name) }
        let gate = AsyncStream<Void>.makeStream()
        let started = AsyncStream<Void>.makeStream()
        let ai = AIEnhancement(defaults: defaults, claude: ClaudeClient(transport: { request in
            started.continuation.finish()
            for await _ in gate.stream {}
            return reply(request, #"{"data":[{"id":"claude-new-6","capabilities":{"effort":{"supported":true,"low":{"supported":true}}}}]}"#)
        }), readKey: { _ in "test" })
        let openAIModels = ai.sortedModels
        ai.provider = .claude
        let refresh = Task { await ai.refreshModels() }
        for await _ in started.stream {}
        ai.provider = .openAI
        gate.continuation.finish()
        await refresh.value
        #expect(ai.sortedModels == openAIModels && ai.message.isEmpty)
        let reloaded = AIEnhancement(defaults: defaults, readKey: { _ in nil })
        reloaded.provider = .claude
        reloaded.model = "claude-new-6"
        #expect(reloaded.effortOptions == [.modelDefault, .low])
    }

    @Test func keysAreStoredAndRemovedPerProvider() throws {
        let (defaults, name) = defaults()
        let root = FileManager.default.temporaryDirectory.appendingPathComponent(name)
        defer {
            defaults.removePersistentDomain(forName: name)
            try? FileManager.default.removeItem(at: root)
        }
        let store = { (provider: AIProvider) in APIKeyStore(fileURL: root.appendingPathComponent(provider.keyFileName)) }
        let ai = AIEnhancement(defaults: defaults, keyStore: store)
        #expect(ai.saveKey("test-openai"))
        ai.provider = .claude
        #expect(ai.saveKey("test-claude"))
        #expect(ai.savedKeys == [.openAI, .claude])
        ai.removeKey()
        #expect(ai.savedKeys == [.openAI])
        #expect(try store(.openAI).read() == "test-openai")
    }

    @Test func missingKeyNamesTheProvider() async {
        let (defaults, name) = defaults()
        defer { defaults.removePersistentDomain(forName: name) }
        let ai = AIEnhancement(defaults: defaults, readKey: { _ in nil })
        ai.provider = .claude
        await ai.testConnection()
        #expect(ai.connectionTest == .failed("Add an API key for Claude in Settings → AI enhancement."))
    }
}
