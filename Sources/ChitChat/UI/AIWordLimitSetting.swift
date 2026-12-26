import SwiftUI

/// One shared preference shown beside both AI features.
struct AIWordLimitSetting: View {
    @State private var settings = Settings.shared

    var body: some View {
        SettingRow(title: "Minimum words for AI",
                   detail: "Shorter dictations skip Apple Intelligence and AI enhancement. Set 0 for no minimum.") {
            TextField("Minimum words for AI", value: $settings.minimumAIWordCount, format: .number.grouping(.never))
                .textFieldStyle(.roundedBorder)
                .frame(width: DS.Preferences.wordCountFieldWidth)
        }
    }
}
