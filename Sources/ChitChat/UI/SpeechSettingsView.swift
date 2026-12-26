import SwiftUI

struct SpeechSettingsView: View {
    @State private var settings = Settings.shared
    @State private var status = SettingsStatus.shared
    @State private var removing: SpeechEngineChoice?

    var body: some View {
        SettingsCard(title: "Speech engine",
                     detail: "All engines run on this Mac. A change applies to your next recording.") {
            VStack(spacing: DS.Space.base) {
                ForEach(SpeechEngineChoice.allCases, id: \.self, content: row)
            }
        }
        .confirmationDialog("Delete \(removing?.displayName ?? "model")?", isPresented: .init(
            get: { removing != nil }, set: { if !$0 { removing = nil } }), presenting: removing) { engine in
            Button("Delete model", role: .destructive) { status.removeModel(engine) }
            Button("Cancel", role: .cancel) {}
        } message: { _ in
            Text("You can download it again later. Other apps that use FluidAudio share this copy.")
        }
    }

    private func row(_ engine: SpeechEngineChoice) -> some View {
        let selected = settings.engine == engine
        return VStack(alignment: .leading, spacing: DS.Space.base) {
            HStack(spacing: DS.Space.base) {
                VStack(alignment: .leading, spacing: DS.Space.tight) {
                    HStack(spacing: DS.Space.snug) {
                        Text(engine.displayName).font(DS.Font.bodyEmphasis)
                        ForEach(engine.tags, id: \.self) { Tag($0) }
                    }
                    Note(engine.summary)
                }
                Spacer(minLength: DS.Space.base)
                actions(engine, selected: selected)
            }
            if case .downloading(let fraction) = status.modelActivity[engine] {
                ProgressView(value: fraction).accessibilityLabel("Downloading \(engine.displayName)")
            }
            if let error = status.modelErrors[engine] {
                StatusLabel(text: "\(engine.displayName) isn’t ready. \(error)", kind: .problem)
            }
        }
        .modifier(ChoiceOutline(selected: selected))
        .accessibilityElement(children: .contain)
        .accessibilityLabel(engine.displayName)
    }

    @ViewBuilder private func actions(_ engine: SpeechEngineChoice, selected: Bool) -> some View {
        let installed = engine == .apple || status.installedModels.contains(engine)
        if let activity = status.modelActivity[engine] {
            switch activity {
            case .downloading(let fraction):
                Text(fraction, format: .percent.precision(.fractionLength(0))).font(DS.Font.counter)
            case .preparing:
                ProgressView().controlSize(.small)
                Text("Preparing…").font(DS.Font.label)
            case .canceling:
                Text("Canceling…").font(DS.Font.label)
            }
            Button("Cancel") { status.cancelInstall(engine) }
                .disabled(activity == .canceling)
                .accessibilityLabel("Cancel \(engine.displayName) download")
        } else if !installed {
            Button("Download (\(DS.Speech.modelSize))") { status.install(engine) }
                .accessibilityLabel("Download \(engine.displayName), \(DS.Speech.modelSize)")
        } else if selected {
            StatusLabel(text: "In use", kind: .good)
        } else {
            if engine != .apple {
                Button("Delete", role: .destructive) { removing = engine }
                    .accessibilityLabel("Delete \(engine.displayName)")
            }
            Button("Use") { settings.engine = engine }
                .accessibilityLabel("Use \(engine.displayName)")
        }
    }
}

private extension SpeechEngineChoice {
    var tags: [String] {
        switch self {
        case .apple: ["Live text", "Managed by macOS"]
        case .parakeetV2: ["English only"]
        case .parakeetV3: ["25 languages"]
        }
    }
    var summary: String {
        switch self {
        case .apple: "Shows words as you speak and uses your dictionary as recognition hints."
        case .parakeetV2: "The best choice for English. Transcribes when you stop."
        case .parakeetV3: "For European languages, detected automatically. Transcribes when you stop."
        }
    }
}
