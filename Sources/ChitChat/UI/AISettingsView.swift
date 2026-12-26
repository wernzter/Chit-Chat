import SwiftUI

struct AISettingsView: View {
    /// The card that started the last request, so its result appears beside the button.
    private enum Area { case key, model, prompt }

    @State private var ai = AIEnhancement.shared
    @State private var key = ""
    @State private var replacingKey = false
    @State private var customModel = ""
    @State private var area = Area.key

    private var hasKey: Bool { ai.savedKeys.contains(ai.provider) }

    var body: some View {
        SettingsCard {
            SettingToggle(title: "Enhance dictation",
                          detail: "Sends your transcript and prompt to \(ai.provider.name) after local cleanup. Audio stays on this Mac. If it fails, your local text is used.",
                          isOn: $ai.enabled)
            if ai.enabled, !hasKey {
                StatusLabel(text: "Add an API key for \(ai.provider.name) below to start.", kind: .attention)
            } else if ai.enabled, let status = ai.lastDictationStatus {
                Note(status)
            }
            Divider()
            AIWordLimitSetting()
        }
        SettingsCard(title: "Provider", detail: "Each remembers its own key, model and reasoning effort. A switch applies to your next recording.") {
            HStack(spacing: DS.Space.base) {
                ForEach(AIProvider.allCases, id: \.self, content: providerButton)
            }
            .disabled(ai.busy)
            Divider()
            keySection
        }
        SettingsCard(title: "Model and speed") { modelSection }
        SettingsCard(title: "Prompt", detail: "Tells the model how to edit your transcript. Shared by both providers and saved as you type.") {
            promptSection
        }
        .onAppear { ai.refreshKeyStatus() }
        .onDisappear { key = "" }
        .onChange(of: ai.provider) { key = ""; replacingKey = false; customModel = "" }
    }

    private func providerButton(_ provider: AIProvider) -> some View {
        let selected = ai.provider == provider
        return Button { ai.provider = provider } label: {
            HStack(spacing: DS.Space.base) {
                Image(systemName: selected ? "largecircle.fill.circle" : "circle")
                    .foregroundStyle(selected ? DS.Color.accent : DS.Color.inkSecondary)
                VStack(alignment: .leading, spacing: DS.Space.hair) {
                    Text(provider.name).font(DS.Font.bodyEmphasis)
                    Note(ai.savedKeys.contains(provider) ? "Key saved" : "No key yet")
                }
            }
            .modifier(ChoiceOutline(selected: selected))
            .contentShape(Rectangle())
        }
        .buttonStyle(.plain)
        .accessibilityAddTraits(selected ? .isSelected : [])
    }

    // MARK: Key

    @ViewBuilder private var keySection: some View {
        if hasKey, !replacingKey {
            SettingRow(title: "\(ai.provider.name) API key", detail: "Saved on this Mac, readable only by your account. Not encrypted.") {
                HStack {
                    Button("Test connection") { test() }.disabled(ai.busy)
                    Button("Replace…") { replacingKey = true }
                    Button("Remove", role: .destructive) { area = .key; ai.removeKey() }.disabled(ai.busy)
                }
            }
        } else {
            VStack(alignment: .leading, spacing: DS.Space.snug) {
                HStack {
                    Text("\(ai.provider.name) API key").font(DS.Font.bodyEmphasis)
                    Spacer()
                    Link("Get an API key", destination: ai.provider.keysURL).font(DS.Font.label)
                }
                HStack {
                    SecureField("Paste your API key", text: $key)
                        .textFieldStyle(.roundedBorder)
                        .accessibilityLabel("\(ai.provider.name) API key")
                        .onSubmit(saveAndTest)
                    Button("Save & test", action: saveAndTest).disabled(key.isEmpty || ai.busy)
                    if replacingKey { Button("Cancel") { key = ""; replacingKey = false } }
                }
                Note("Stored on this Mac, readable only by your account but not encrypted. Usage is billed to your API account, separately from any ChatGPT or Claude subscription.")
            }
        }
        switch ai.connectionTest {
        case .notTested: EmptyView()
        case .testing: working("Testing your key and model…")
        case .passed(let result): StatusLabel(text: result, kind: .good)
        case .failed(let reason): StatusLabel(text: reason, kind: .problem)
        }
        result(for: .key)
    }

    private func saveAndTest() {
        area = .key
        guard !ai.busy, ai.saveKey(key) else { return }
        key = ""
        replacingKey = false
        test()
    }

    private func test() {
        area = .key
        Task { await ai.testConnection() }
    }

    // MARK: Model

    @ViewBuilder private var modelSection: some View {
        SettingRow(title: "Model") {
            HStack {
                Picker("Model", selection: $ai.model) {
                    ForEach(ai.sortedModels, id: \.self) { Text(modelLabel($0)).tag($0) }
                }
                .fixedSize()
                Button { run(.model) { await ai.refreshModels() } } label: { Image(systemName: "arrow.clockwise") }
                    .help("Load the models available to your account")
                    .accessibilityLabel("Refresh models")
                    .disabled(ai.busy || !hasKey)
            }
        }
        SettingRow(title: "Reasoning effort", detail: AIReasoning.explanation(for: ai.effortOptions)) {
            Picker("Reasoning effort", selection: $ai.effort) {
                ForEach(ai.effortOptions, id: \.self) { Text($0.label).tag($0) }
            }
            .fixedSize()
            .disabled(ai.effortOptions.count == 1)
        }
        Divider()
        SettingRow(title: "Speed", detail: "Times a short sample with this model and effort. Uses a few paid tokens.") {
            HStack {
                if let seconds = ai.timings[ai.model] {
                    Text("\(seconds, format: .number.precision(.fractionLength(2))) s").font(DS.Font.counter)
                }
                Button("Measure") { run(.model) { await ai.testModel(speedOnly: true) } }.disabled(ai.busy || !hasKey)
            }
        }
        SettingRow(title: "Sort models by") {
            Picker("Sort models by", selection: $ai.sort) {
                ForEach(AIModelSort.allCases, id: \.self) { Text($0.rawValue).tag($0) }
            }
            .fixedSize()
        }
        DisclosureGroup("Use a model that isn’t listed") {
            HStack {
                TextField("Model ID", text: $customModel).textFieldStyle(.roundedBorder).onSubmit(useCustomModel)
                Button("Use model", action: useCustomModel).disabled(trimmedCustomModel.isEmpty)
            }
            .padding(.top, DS.Space.snug)
        }
        .font(DS.Font.label)
        result(for: .model)
    }

    private var trimmedCustomModel: String { customModel.trimmingCharacters(in: .whitespacesAndNewlines) }

    private func useCustomModel() {
        guard !trimmedCustomModel.isEmpty else { return }
        ai.model = trimmedCustomModel
        customModel = ""
    }

    private func modelLabel(_ model: String) -> String {
        let name = AIProvider.displayName(model)
        return ai.timings[model].map { "\(name) · \(String(format: "%.2f", $0)) s" } ?? name
    }

    // MARK: Prompt

    @ViewBuilder private var promptSection: some View {
        TextEditor(text: $ai.prompt)
            .font(DS.Preferences.bodyFont)
            .scrollContentBackground(.hidden)
            .frame(height: DS.Preferences.promptHeight)
            .padding(DS.Space.snug)
            .background(DS.Color.panel, in: RoundedRectangle(cornerRadius: DS.Radius.control))
            .overlay(RoundedRectangle(cornerRadius: DS.Radius.control)
                .strokeBorder(DS.Color.seam, lineWidth: DS.Border.hairline))
            .accessibilityLabel("Enhancement prompt")
        HStack {
            Button("Try prompt on a sample") { run(.prompt) { await ai.testModel(speedOnly: false) } }
                .disabled(ai.busy || !hasKey || ai.prompt.allSatisfy(\.isWhitespace))
            Spacer()
            Button("Restore default") { ai.prompt = AIEnhancement.defaultPrompt }
                .disabled(ai.prompt == AIEnhancement.defaultPrompt)
        }
        if !ai.preview.isEmpty {
            VStack(alignment: .leading, spacing: DS.Space.snug) {
                Text("Before").font(DS.Font.section).foregroundStyle(DS.Color.inkSecondary)
                Text(AIEnhancement.speedSample).foregroundStyle(DS.Color.inkSecondary)
                Text("After").font(DS.Font.section).foregroundStyle(DS.Color.inkSecondary)
                Text(ai.preview).textSelection(.enabled)
            }
        }
        result(for: .prompt)
    }

    // MARK: Results

    private func run(_ area: Area, _ request: @escaping () async -> Void) {
        self.area = area
        Task { await request() }
    }

    @ViewBuilder private func result(for area: Area) -> some View {
        if self.area == area, ai.connectionTest != .testing {
            if ai.busy { working("Contacting \(ai.provider.name)…") }
            else if !ai.message.isEmpty { Note(ai.message).textSelection(.enabled) }
        }
    }

    private func working(_ text: String) -> some View {
        HStack(spacing: DS.Space.snug) {
            ProgressView().controlSize(.small)
            Note(text)
        }
    }
}
