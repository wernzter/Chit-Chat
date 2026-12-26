import AVFoundation
import FluidAudio
import Foundation

actor ParakeetEngine: TranscriptionEngine {
    private static let samplesPerSecond: Double = 16_000
    private static let minimumSamples = 1_600
    private let model: SpeechEngineChoice
    private var clip: Clip?
    private var opening = false

    init(model: SpeechEngineChoice) { self.model = model }

    func preferredInputFormat() async -> AVAudioFormat? {
        AVAudioFormat(standardFormatWithSampleRate: Self.samplesPerSecond, channels: 1)
    }

    func start() async throws -> AsyncThrowingStream<TranscriptionChunk, Error> {
        guard clip == nil, !opening else { throw TranscriptionError.sessionActive }
        opening = true
        defer { opening = false }

        let recognizer = try await ParakeetModels.shared.manager(for: model)
        try Task.checkCancellation()

        let output = AsyncThrowingStream<TranscriptionChunk, Error>.makeStream()
        clip = Clip(recognizer: recognizer, output: output.continuation)
        return output.stream
    }

    func feed(_ chunk: AudioChunk) async {
        // AudioCapture provides the standard mono Float32 format requested by this engine.
        let buffer = chunk.buffer
        guard let samples = buffer.floatChannelData?.pointee else { return }
        clip?.audio.append(contentsOf: UnsafeBufferPointer(start: samples, count: Int(buffer.frameLength)))
    }

    func finish() async {
        guard let completedClip = clip else { return }
        clip = nil

        guard completedClip.audio.count >= Self.minimumSamples else {
            completedClip.output.finish()
            return
        }
        do {
            var decoder = try TdtDecoderState()
            let recognition = try await completedClip.recognizer.transcribe(completedClip.audio, decoderState: &decoder)
            let text = recognition.text.trimmingCharacters(in: .whitespacesAndNewlines)
            completedClip.output.yield(.init(text: text, isFinal: true))
            completedClip.output.finish()
        } catch {
            completedClip.output.finish(throwing: error)
        }
    }

    private struct Clip {
        let recognizer: AsrManager
        let output: AsyncThrowingStream<TranscriptionChunk, Error>.Continuation
        var audio: [Float] = []
    }
}

/// Downloads, loads and removes the Parakeet models. FluidAudio owns the folder layout.
actor ParakeetModels {
    static let shared = ParakeetModels()

    private var loads: [SpeechEngineChoice: Task<AsrManager, Error>] = [:]
    private var loaded: Set<SpeechEngineChoice> = []

    /// A finished load stays here so the next recording starts at once.
    func manager(for model: SpeechEngineChoice) async throws -> AsrManager {
        if let load = loads[model] { return try await load.value }
        let load = Task {
            // Repairs or resumes an incomplete download before loading.
            let data = try await AsrModels.downloadAndLoad(version: model.parakeetVersion) { progress in
                guard case .downloading(_, let files) = progress.phase, files > 0 else { return }
                // The library reserves the second half of its range for compiling.
                let fraction = min(progress.fractionCompleted * 2, 1)
                Task { @MainActor in SettingsStatus.shared.downloadProgressed(model, to: fraction) }
            }
            return AsrManager(models: data)
        }
        loads[model] = load
        do {
            let manager = try await load.value
            loaded.insert(model)
            return manager
        } catch {
            if loads[model] == load { loads[model] = nil }
            throw error
        }
    }

    /// Each loaded model holds hundreds of megabytes, so only the selected one stays in memory.
    func unload(except selected: SpeechEngineChoice) {
        for model in loaded where model != selected { forget(model) }
    }

    private func forget(_ model: SpeechEngineChoice) {
        loaded.remove(model)
        loads[model] = nil
    }

    /// The partial download stays on disk, so downloading again resumes it.
    func cancel(_ model: SpeechEngineChoice) { loads[model]?.cancel() }

    func remove(_ model: SpeechEngineChoice) throws {
        // A load still reading these files would otherwise repair them by downloading again.
        cancel(model)
        forget(model)
        try FileManager.default.removeItem(at: AsrModels.defaultCacheDirectory(for: model.parakeetVersion))
    }

    /// FluidAudio only checks that the model folders exist, which an interrupted download satisfies.
    nonisolated static func isInstalled(_ model: SpeechEngineChoice) -> Bool {
        let directory = AsrModels.defaultCacheDirectory(for: model.parakeetVersion)
        return AsrModels.modelsExist(at: directory, version: model.parakeetVersion) && isComplete(directory)
    }

    nonisolated static func isComplete(_ directory: URL) -> Bool {
        let files = FileManager.default.enumerator(at: directory, includingPropertiesForKeys: nil)?.compactMap { $0 as? URL } ?? []
        return !files.contains { $0.pathExtension == "partial" }
            && files.filter { $0.pathExtension == "mlmodelc" }.allSatisfy {
                FileManager.default.fileExists(atPath: $0.appendingPathComponent("coremldata.bin").path)
            }
    }
}

private extension SpeechEngineChoice {
    var parakeetVersion: AsrModelVersion { self == .parakeetV2 ? .v2 : .v3 }
}
