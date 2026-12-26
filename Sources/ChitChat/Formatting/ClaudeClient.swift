import Foundation

/// Anthropic publishes no Swift SDK, so this calls the Messages and Models endpoints directly.
struct ClaudeClient: AIClient {
    var transport: AINetwork.Transport = AINetwork.transport

    func models(key: String) async throws -> [AIModel] {
        struct Catalog: Decodable {
            struct Support: Decodable { let supported: Bool }
            struct Effort: Decodable {
                let supported: Bool
                let low, medium, high, xhigh, max: Support?
            }
            struct Capabilities: Decodable { let effort: Effort? }
            struct Model: Decodable { let id: String; let capabilities: Capabilities? }
            let data: [Model]
        }
        let data = try await send(path: "models?limit=1000", key: key)
        guard let catalog = try? JSONDecoder().decode(Catalog.self, from: data) else { throw AIError.invalidResponse }
        return catalog.data.map { model in
            AIModel(id: model.id, efforts: model.capabilities?.effort.map { effort in
                guard effort.supported else { return [] }
                let levels: [(ReasoningEffort, Catalog.Support?)] = [
                    (.low, effort.low), (.medium, effort.medium), (.high, effort.high), (.xhigh, effort.xhigh), (.max, effort.max)
                ]
                return levels.filter { $0.1?.supported == true }.map(\.0)
            })
        }
    }

    func enhance(_ text: String, key: String, model: String, prompt: String,
                 effort: ReasoningEffort = .modelDefault) async throws -> String {
        struct Message: Encodable { let role = "user"; let content: String }
        struct Output: Encodable { let effort: String }
        struct Thinking: Encodable { let type = "disabled" }
        struct Request: Encodable {
            let model: String, system: String, messages: [Message]
            let output_config: Output?
            let thinking: Thinking?
            // Thinking tokens count toward this limit too.
            let max_tokens = 16_000
        }
        let body = try JSONEncoder().encode(Request(model: model, system: TranscriptFraming.instructions(prompt),
            messages: [Message(content: TranscriptFraming.input(text))],
            output_config: effort == .modelDefault || effort == .off ? nil : Output(effort: effort.rawValue),
            thinking: effort == .off ? Thinking() : nil))
        return try Self.output(from: await send(path: "messages", key: key, body: body))
    }

    private func send(path: String, key: String, body: Data? = nil) async throws -> Data {
        try await AINetwork.fetch("https://api.anthropic.com/v1/\(path)",
                                  headers: ["x-api-key": key, "anthropic-version": "2026-10-21"],
                                  body: body, using: transport)
    }

    static func output(from data: Data) throws -> String {
        struct Response: Decodable {
            struct Content: Decodable { let type: String; let text: String? }
            let stop_reason: String?
            let content: [Content]
        }
        guard let response = try? JSONDecoder().decode(Response.self, from: data) else { throw AIError.invalidResponse }
        guard response.stop_reason != "refusal" else { throw AIError.noText }
        guard response.stop_reason == "end_turn" else { throw AIError.incomplete }
        return try TranscriptFraming.output(response.content.filter { $0.type == "text" }.compactMap(\.text))
    }
}
