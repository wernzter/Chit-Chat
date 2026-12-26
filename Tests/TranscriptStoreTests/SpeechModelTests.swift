import Foundation
import Testing
@testable import ChitChat

@MainActor struct SpeechModelTests {
    @Test func installsThatChoseParakeetBeforeV2KeepV3() {
        let name = "ChitChatSpeechTests.\(UUID())"
        let defaults = UserDefaults(suiteName: name)!
        defer { defaults.removePersistentDomain(forName: name) }
        #expect(Settings(defaults: defaults).engine == .apple)
        defaults.set("parakeet", forKey: "engine")
        let settings = Settings(defaults: defaults)
        #expect(settings.engine == .parakeetV3)
        settings.engine = .parakeetV2
        #expect(Settings(defaults: defaults).engine == .parakeetV2)
    }

    @Test func interruptedDownloadIsNotInstalled() throws {
        let manager = FileManager.default
        let root = manager.temporaryDirectory.appendingPathComponent("ChitChatSpeechTests-\(UUID())")
        defer { try? manager.removeItem(at: root) }
        let weights = root.appendingPathComponent("Encoder.mlmodelc/weights")
        try manager.createDirectory(at: weights, withIntermediateDirectories: true)
        #expect(!ParakeetModels.isComplete(root))
        try Data().write(to: root.appendingPathComponent("Encoder.mlmodelc/coremldata.bin"))
        #expect(ParakeetModels.isComplete(root))
        let partial = weights.appendingPathComponent("weight.bin.partial")
        try Data().write(to: partial)
        #expect(!ParakeetModels.isComplete(root))
    }
}
