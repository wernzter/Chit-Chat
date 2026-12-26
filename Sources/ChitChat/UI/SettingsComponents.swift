import SwiftUI

/// Building blocks shared by every settings page.
struct SettingsCard<Content: View>: View {
    var title: String?
    var detail: String?
    @ViewBuilder let content: Content

    var body: some View {
        VStack(alignment: .leading, spacing: DS.Space.roomy) {
            if let title {
                VStack(alignment: .leading, spacing: DS.Space.tight) {
                    Text(title).font(DS.Font.title).accessibilityAddTraits(.isHeader)
                    if let detail { Note(detail) }
                }
            }
            content
        }
        .padding(DS.Space.wide)
        .frame(maxWidth: .infinity, alignment: .leading)
        .background(DS.Color.cap, in: RoundedRectangle(cornerRadius: DS.Radius.window))
        .overlay(RoundedRectangle(cornerRadius: DS.Radius.window)
            .strokeBorder(DS.Color.seam, lineWidth: DS.Border.hairline))
    }
}

/// A label with its explanation on the left and one control on the right.
struct SettingRow<Control: View>: View {
    let title: String
    var detail: String?
    @ViewBuilder let control: Control

    var body: some View {
        HStack(alignment: .center, spacing: DS.Space.wide) {
            VStack(alignment: .leading, spacing: DS.Space.hair) {
                Text(title).font(DS.Font.bodyEmphasis)
                if let detail { Note(detail) }
            }
            .frame(maxWidth: .infinity, alignment: .leading)
            control.labelsHidden().fixedSize()
        }
    }
}

struct SettingToggle: View {
    let title: String
    var detail: String?
    @Binding var isOn: Bool

    var body: some View {
        SettingRow(title: title, detail: detail) {
            Toggle(title, isOn: $isOn).toggleStyle(.switch).accessibilityHint(detail ?? "")
        }
    }
}

struct Note: View {
    let text: String
    init(_ text: String) { self.text = text }

    var body: some View {
        Text(text).font(DS.Font.label).foregroundStyle(DS.Color.inkSecondary)
            .fixedSize(horizontal: false, vertical: true)
    }
}

struct StatusLabel: View {
    enum Kind { case good, attention, problem }
    let text: String
    let kind: Kind

    var body: some View {
        Label {
            Text(text).fixedSize(horizontal: false, vertical: true)
        } icon: {
            Image(systemName: icon).foregroundStyle(color)
        }
        .font(DS.Font.label)
    }

    private var icon: String {
        switch kind {
        case .good: "checkmark.circle.fill"
        case .attention: "info.circle.fill"
        case .problem: "exclamationmark.circle.fill"
        }
    }
    private var color: Color {
        switch kind {
        case .good: DS.Color.success
        case .attention: DS.Color.accent
        case .problem: DS.Color.record
        }
    }
}

struct Tag: View {
    let text: String
    init(_ text: String) { self.text = text }

    var body: some View {
        Text(text).font(DS.Font.caption).foregroundStyle(DS.Color.inkSecondary)
            .padding(.horizontal, DS.Space.snug)
            .padding(.vertical, DS.Space.hair)
            .background(DS.Color.panel, in: Capsule())
            .overlay(Capsule().strokeBorder(DS.Color.seam, lineWidth: DS.Border.hairline))
    }
}

/// The outline shared by every pick-one option.
struct ChoiceOutline: ViewModifier {
    let selected: Bool

    func body(content: Content) -> some View {
        content
            .padding(DS.Space.roomy)
            .frame(maxWidth: .infinity, alignment: .leading)
            .background(selected ? DS.Color.accentSoft : DS.Color.panel, in: RoundedRectangle(cornerRadius: DS.Radius.panel))
            .overlay(RoundedRectangle(cornerRadius: DS.Radius.panel)
                .strokeBorder(selected ? DS.Color.accent : DS.Color.seam, lineWidth: DS.Border.hairline))
    }
}
