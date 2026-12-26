import Foundation

enum ReasoningEffort: String, CaseIterable, Sendable {
    case modelDefault = "default", off = "none", minimal, low, medium, high, xhigh, max

    var label: String {
        switch self {
        case .modelDefault: "Model default"
        case .off: "Off"
        case .xhigh: "Extra high"
        case .max: "Maximum"
        default: rawValue.capitalized
        }
    }
}

/// Explicit model contracts from the official OpenAI and Claude model pages (2026-12-26).
/// Match only aliases and dated snapshots; never assume a chat/pro/custom variant
/// inherits its family's capabilities. Unknown models use the API default.
enum AIReasoning {
    /// `reported` holds the levels from the provider's own catalog, which wins over the table.
    static func options(for model: String, provider: AIProvider, reported: [ReasoningEffort]? = nil) -> [ReasoningEffort] {
        switch provider {
        case .openAI: [.modelDefault] + openAI(model)
        case .claude: [.modelDefault] + (claudeCanDisableThinking(model) ? [.off] : []) + (reported ?? claude(model))
        }
    }

    private static func openAI(_ model: String) -> [ReasoningEffort] {
        switch model.replacingOccurrences(of: "-\\d{4}-\\d{2}-\\d{2}$", with: "", options: .regularExpression) {
        case "gpt-5", "gpt-5-mini", "gpt-5-nano": [.minimal, .low, .medium, .high]
        case "gpt-5-pro": [.high]
        case "o3": [.low, .medium, .high]
        case "gpt-5.1": [.off, .low, .medium, .high]
        case "gpt-5.2", "gpt-5.4", "gpt-5.4-mini", "gpt-5.4-nano", "gpt-5.5": [.off, .low, .medium, .high, .xhigh]
        case "gpt-5.6", "gpt-5.6-sol", "gpt-5.6-terra", "gpt-5.6-luna", "gpt-6-sol", "gpt-6-luna", "gpt-6.1-terra":
            [.off, .low, .medium, .high, .xhigh, .max]
        case "gpt-6-astra", "gpt-6.1-sol", "gpt-6.3-astra": [.low, .medium, .high, .xhigh, .max]
        case "gpt-5.2-codex", "gpt-5.3-codex": [.low, .medium, .high, .xhigh]
        case "gpt-5.4-pro", "gpt-5.5-pro": [.medium, .high, .xhigh]
        default: []
        }
    }

    private static func claude(_ model: String) -> [ReasoningEffort] {
        switch model {
        case "claude-opus-5-6", "claude-opus-5-5", "claude-opus-5", "claude-opus-4-8", "claude-opus-4-7",
             "claude-sonnet-5-6", "claude-sonnet-5-5", "claude-sonnet-5", "claude-haiku-5-5",
             "claude-fable-5-2", "claude-fable-5-1", "claude-fable-5":
            [.low, .medium, .high, .xhigh, .max]
        case "claude-opus-4-6", "claude-sonnet-4-6": [.low, .medium, .high, .max]
        case "claude-opus-4-5": [.low, .medium, .high]
        default: []
        }
    }

    /// The catalog does not report this, and other models reject the request.
    private static func claudeCanDisableThinking(_ model: String) -> Bool {
        ["claude-haiku-5-5", "claude-opus-5", "claude-sonnet-5", "claude-opus-4-8", "claude-opus-4-7",
         "claude-opus-4-6", "claude-sonnet-4-6"].contains(model)
    }

    static func explanation(for options: [ReasoningEffort]) -> String {
        if options.count == 1 { return "Chit-Chat has no verified effort levels for this model, so it uses the model’s default." }
        return options.contains(.off) ? "Lower is faster. Off skips reasoning." : "Lower is faster. This model always reasons."
    }
}
