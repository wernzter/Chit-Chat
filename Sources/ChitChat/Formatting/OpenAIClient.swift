import Foundation

struct OpenAIClient: AIClient {
    var transport: AINetwork.Transport = AINetwork.transport

    func models(key: String) async throws -> [AIModel] {
        let data = try await send(path: "models", key: key)
        struct Catalog: Decodable { struct Model: Decodable { let id: String }; let data: [Model] }
        guard let catalog = try? JSONDecoder().decode(Catalog.self, from: data) else { throw AIError.invalidResponse }
        return catalog.data.map(\.id).filter(Self.isTextCandidate).sorted().map { AIModel(id: $0) }
    }

    /// The catalog has no capability flags. This is a convenience filter, not a guarantee;
    /// custom IDs are supported and API errors always preserve the local transcript.
    static func isTextCandidate(_ id: String) -> Bool {
        let name = id.lowercased()
        return (name.hasPrefix("gpt-") || name.hasPrefix("chatgpt-") || name.range(of: "^o[0-9]", options: .regularExpression) != nil || name.hasPrefix("ft:"))
            && !["audio", "realtime", "transcribe", "tts", "image", "search", "deep-research", "instruct"].contains(where: name.contains)
    }

    func enhance(_ text: String, key: String, model: String, prompt: String,
                 effort: ReasoningEffort = .modelDefault) async throws -> String {
        guard AIReasoning.options(for: model, provider: .openAI).contains(effort) else { throw AIError.unsupportedEffort }
        struct Reasoning: Encodable { let effort: String }
        struct Request: Encodable {
            let model: String, instructions: String, input: String
            let reasoning: Reasoning?
            let store = false
            let max_output_tokens = 8192
        }
        let body = try JSONEncoder().encode(Request(model: model, instructions: TranscriptFraming.instructions(prompt),
            input: TranscriptFraming.input(text),
            reasoning: effort == .modelDefault ? nil : Reasoning(effort: effort.rawValue)))
        return try Self.output(from: await send(path: "responses", key: key, body: body))
    }

    private func send(path: String, key: String, body: Data? = nil) async throws -> Data {
        try await AINetwork.fetch("https://api.openai.com/v1/\(path)", headers: ["Authorization": "Bearer \(key)"],
                                  body: body, using: transport)
    }

    static func output(from data: Data) throws -> String {
        struct Response: Decodable {
            struct Item: Decodable {
                struct Content: Decodable { let type: String; let text: String? }
                let type: String; let content: [Content]?
            }
            let status: String
            let output: [Item]
        }
        guard let response = try? JSONDecoder().decode(Response.self, from: data) else { throw AIError.invalidResponse }
        guard response.status == "completed" else { throw AIError.incomplete }
        let content = response.output.filter { $0.type == "message" }.flatMap { $0.content ?? [] }
        guard !content.contains(where: { $0.type == "refusal" }) else { throw AIError.noText }
        return try TranscriptFraming.output(content.filter { $0.type == "output_text" }.compactMap(\.text))
    }
}
