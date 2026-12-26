import AppKit
import SwiftUI

enum PreferencesSection: String, CaseIterable, Identifiable {
    case recording, speech, cleanup, enhancement, access
    var id: String { rawValue }
    var detail: String {
        switch self {
        case .recording: "Choose how you start and stop dictation."
        case .speech: "Choose the engine that turns your voice into text."
        case .cleanup: "Tidy your transcript before it is inserted."
        case .enhancement: "Polish your words with OpenAI or Claude."
        case .access: "Check permissions and find your local data."
        }
    }
}

struct SettingsPage: View {
    @Bindable var controller: DictationController
    var openSetup: () -> Void = {}
    @State private var settings = Settings.shared
    @State private var status = SettingsStatus.shared
    let section: PreferencesSection

    var body: some View {
        ScrollView {
            VStack(alignment: .leading, spacing: DS.Space.wide) { page }
                .frame(maxWidth: DS.Layout.settingsContentWidth, alignment: .leading)
                .frame(maxWidth: .infinity, alignment: .leading)
                .padding([.horizontal, .bottom], DS.Space.panel)
        }
        .onAppear { status.refresh() }
        .onReceive(NotificationCenter.default.publisher(for: NSApplication.didBecomeActiveNotification)) { _ in status.refresh() }
    }

    @ViewBuilder private var page: some View {
        switch section {
        case .recording: recording
        case .speech: SpeechSettingsView()
        case .cleanup: cleanup
        case .enhancement: AISettingsView()
        case .access: access
        }
    }

    @ViewBuilder private var recording: some View {
        SettingsCard(title: "Recording shortcut") {
            ShortcutRecorder(controller: controller)
            Divider()
            SettingRow(title: "Quick tap", detail: "Start recording, then tap again to stop.") {}
            SettingRow(title: "Hold and release", detail: "Hold for at least 0.35 seconds and release to finish.") {}
            if controller.state.isActive { Note("Finish recording before changing your shortcut.") }
        }
        SettingsCard(title: "On-screen indicators") {
            position("Listening indicator", detail: "The voice bars shown while recording and processing.",
                     value: $settings.listeningIndicatorPosition)
            position("Correction popup", detail: "The suggestion shown after you correct a word.",
                     value: $settings.correctionPopupPosition)
        }
        SettingsCard(title: "Sound") {
            SettingToggle(title: "Recording sounds", detail: "Play a sound when listening starts and when your text is sent.",
                          isOn: $settings.soundEnabled)
            SettingToggle(title: "Mute audio while listening",
                          detail: "Other apps keep playing silently. Your previous volume returns when you stop.",
                          isOn: $settings.muteAudioWhileListening)
            if let status = AudioOutputMuteController.shared.status { Note(status) }
        }
        SettingsCard(title: "Learn from edits",
                     detail: "Correct a word after dictating and Chit-Chat offers to remember it.") {
            SettingRow(title: "Watch for edits (seconds)",
                       detail: "15 to 600. The timer restarts when you edit, and ends when you switch fields or record again.") {
                TextField("Watch for edits in seconds", value: $settings.editWatchSeconds, format: .number.grouping(.never))
                    .textFieldStyle(.roundedBorder)
                    .frame(width: DS.Preferences.watchSecondsFieldWidth)
            }
        }
    }

    @ViewBuilder private var cleanup: some View {
        SettingsCard(title: "Transcript cleanup", detail: "Runs on this Mac before AI enhancement. Your dictionary is always applied last.") {
            SettingToggle(title: "Clean up text", detail: "Remove fillers and tidy spacing and punctuation.",
                          isOn: $settings.cleanupEnabled)
            SettingToggle(title: "Smart cleanup",
                          detail: "Use Apple Intelligence for punctuation, spoken lists and mid-sentence corrections.",
                          isOn: $settings.smartCleanup)
            if !settings.cleanupEnabled, settings.smartCleanup {
                StatusLabel(text: "Turn on Clean up text to use smart cleanup.", kind: .attention)
            }
            Divider()
            AIWordLimitSetting()
        }
        SettingsCard(title: "Apple Intelligence") {
            StatusLabel(text: status.aiMessage, kind: status.aiReady ? .good : .attention)
            if !status.aiReady {
                HStack {
                    Button("Open Apple Intelligence settings") { SettingsStatus.openAppleIntelligence() }
                    Button("Check again") { status.refresh() }
                }
            }
        }
    }

    @ViewBuilder private var access: some View {
        SettingsCard(title: "Permissions") {
            permission("Accessibility", granted: status.accessibility,
                       detail: "For the global shortcut, text insertion and learning from edits.", action: Permissions.openAccessibilitySettings)
            permission("Microphone", granted: status.microphone,
                       detail: "For recording your voice.", action: Permissions.openMicrophoneSettings)
            Divider()
            SettingRow(title: "Check my setup", detail: "Test your shortcut, microphone and text insertion safely.") {
                Button("Check my setup…", action: openSetup)
            }
        }
        SettingsCard(title: "Your data", detail: "History and your dictionary are stored on this Mac.") {
            HStack {
                Button("Show data folder") {
                    NSWorkspace.shared.open(DictionaryStore.fileURL.deletingLastPathComponent())
                }
                Button("Show dictionary file") {
                    NSWorkspace.shared.activateFileViewerSelecting([DictionaryStore.fileURL])
                }
            }
        }
        SettingsCard(title: "Updates") { ReleaseUpdateView() }
    }

    private func position(_ title: String, detail: String, value: Binding<OverlayPosition>) -> some View {
        SettingRow(title: title, detail: detail) {
            Picker(title, selection: value) {
                ForEach(OverlayPosition.allCases, id: \.self) { Text($0.label).tag($0) }
            }
            .pickerStyle(.segmented)
            .fixedSize()
        }
    }

    private func permission(_ title: String, granted: Bool, detail: String, action: @escaping () -> Void) -> some View {
        SettingRow(title: title, detail: detail) {
            HStack(spacing: DS.Space.base) {
                StatusLabel(text: granted ? "Allowed" : "Not allowed", kind: granted ? .good : .problem)
                Button("Open settings", action: action).accessibilityLabel("Open \(title) settings")
            }
        }
    }
}
