import AppKit
import FoundationModels
import Observation

enum ModelActivity: Equatable {
    case downloading(Double), preparing, canceling
}

/// Shared, refreshed status for the menu and Settings. Availability is not a preference:
/// users may enable AI in advance, or disable it even while Apple's model is unavailable.
@MainActor
@Observable
final class SettingsStatus {
    static let shared = SettingsStatus()
    private(set) var aiMessage = "Checking Apple Intelligence…"
    private(set) var aiReady = false
    private(set) var accessibility = false
    private(set) var microphone = false
    private(set) var installedModels = SettingsStatus.installed()
    private(set) var modelActivity: [SpeechEngineChoice: ModelActivity] = [:]
    private(set) var modelErrors: [SpeechEngineChoice: String] = [:]

    func refresh() {
        let availability = SystemLanguageModel(useCase: .general).availability
        aiReady = availability == .available
        switch availability {
        case .available: aiMessage = "Apple Intelligence is ready."
        case .unavailable(let reason):
            switch reason {
            case .appleIntelligenceNotEnabled: aiMessage = "Enable Apple Intelligence in System Settings. Basic cleanup is used until it’s ready."
            case .modelNotReady: aiMessage = "Apple’s model is preparing or downloading. Basic cleanup is used until it’s ready."
            case .deviceNotEligible: aiMessage = "Apple Intelligence is unavailable on this Mac. Basic cleanup is still available."
            @unknown default: aiMessage = "Apple Intelligence is temporarily unavailable. Basic cleanup is used instead."
            }
        @unknown default: aiMessage = "Apple Intelligence is temporarily unavailable."
        }
        accessibility = Permissions.hasAccessibility
        microphone = Permissions.hasMicrophone
        installedModels = Self.installed()
    }

    /// Engines that can record without a download first. The current choice is always listed.
    var readyEngines: [SpeechEngineChoice] {
        SpeechEngineChoice.allCases.filter { $0 == .apple || $0 == Settings.shared.engine || installedModels.contains($0) }
    }

    /// Downloads and loads the model, then makes it the active engine.
    func install(_ model: SpeechEngineChoice) {
        guard modelActivity[model] == nil else { return }
        modelActivity[model] = .preparing
        modelErrors[model] = nil
        Task {
            do {
                _ = try await ParakeetModels.shared.manager(for: model)
                if modelActivity[model] != .canceling { Settings.shared.engine = model }
            } catch {
                if modelActivity[model] != .canceling { modelErrors[model] = error.localizedDescription }
            }
            modelActivity[model] = nil
            refresh()
            // Canceling cannot interrupt the final load, so free a model that finished anyway.
            prepareSelectedEngine()
        }
    }

    func downloadProgressed(_ model: SpeechEngineChoice, to fraction: Double) {
        guard let activity = modelActivity[model], activity != .canceling else { return }
        modelActivity[model] = fraction < 1 ? .downloading(fraction) : .preparing
    }

    func cancelInstall(_ model: SpeechEngineChoice) {
        guard modelActivity[model] != nil else { return }
        modelActivity[model] = .canceling
        Task { await ParakeetModels.shared.cancel(model) }
    }

    func removeModel(_ model: SpeechEngineChoice) {
        guard model != Settings.shared.engine, modelActivity[model] == nil else { return }
        modelErrors[model] = nil
        Task {
            do { try await ParakeetModels.shared.remove(model) }
            catch { modelErrors[model] = error.localizedDescription }
            refresh()
        }
    }

    /// Parakeet takes about 20 seconds to load from disk. Doing it here keeps that wait out of
    /// the next dictation, and frees the memory of a model that is no longer selected.
    func prepareSelectedEngine() {
        let engine = Settings.shared.engine
        let warm = engine != .apple && ParakeetModels.isInstalled(engine)
        Task.detached(priority: .utility) {
            await ParakeetModels.shared.unload(except: engine)
            guard warm else { return }
            _ = try? await ParakeetModels.shared.manager(for: engine)
            // The choice may have changed while this model loaded.
            await ParakeetModels.shared.unload(except: Settings.shared.engine)
        }
    }

    private static func installed() -> Set<SpeechEngineChoice> {
        Set([.parakeetV2, .parakeetV3].filter(ParakeetModels.isInstalled))
    }

    static func openAppleIntelligence() {
        NSWorkspace.shared.open(URL(string: "x-apple.systempreferences:com.apple.Siri-Settings.extension")!)
    }
}
