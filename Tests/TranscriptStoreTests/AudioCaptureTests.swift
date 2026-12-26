import AVFoundation
import Testing
@testable import ChitChat

@MainActor struct AudioCaptureTests {
    /// Audio arrives on Core Audio's own thread. A tap isolated to the main actor traps there.
    @Test(.timeLimit(.minutes(1))) func tapDeliversAudioOffTheMainThread() async throws {
        let engine = AVAudioEngine()
        let format = try #require(AVAudioFormat(standardFormatWithSampleRate: 48_000, channels: 2))
        let output = try #require(AVAudioFormat(standardFormatWithSampleRate: 16_000, channels: 1))
        try engine.enableManualRenderingMode(.offline, format: format, maximumFrameCount: 4096)
        let player = AVAudioPlayerNode()
        engine.attach(player)
        engine.connect(player, to: engine.mainMixerNode, format: format)

        let chunks = AsyncStream<AVAudioFormat>.makeStream()
        try AudioCapture.tap(engine.mainMixerNode, format: format, outputFormat: output,
                             onBuffer: { chunks.continuation.yield($0.buffer.format) }, onLevel: { _ in })
        try engine.start()
        defer { engine.stop() }
        let rendered = try #require(AVAudioPCMBuffer(pcmFormat: engine.manualRenderingFormat, frameCapacity: 4096))
        for _ in 0..<4 { _ = try engine.renderOffline(4096, to: rendered) }

        var received = chunks.stream.makeAsyncIterator()
        #expect(await received.next() == output)
    }
}
