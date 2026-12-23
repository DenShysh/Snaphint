import AppKit

/// For those who choose ⇧⌘3, 4 or 5: macOS takes them for its own screenshots until the user turns that off. Snaphint only shows where.
@MainActor
enum SystemShortcut {
    private static let asked = "AskedAboutSystemShortcut"

    static var steps: String {
        Loc.s("Відкрийте «Клавіатурні скорочення…» → «Знімки екрана» і зніміть позначку біля \(Hotkey.text). Після цього її отримає Snaphint.",
              "Open Keyboard Shortcuts… → Screenshots and clear the checkbox next to \(Hotkey.text). Snaphint gets it from then on.")
    }

    static func explain() {
        UserDefaults.standard.set(true, forKey: asked)
        let alert = NSAlert()
        alert.messageText = Loc.s("\(Hotkey.text) зараз робить знімок macOS", "\(Hotkey.text) takes a macOS screenshot now")
        alert.informativeText = steps + "\n\n" + Loc.s("Або виберіть іншу комбінацію: меню Snaphint → «Налаштування» → «Гаряча клавіша…».",
                                                       "Or pick another combination: Snaphint menu → Settings → Hotkey….")
        alert.addButton(withTitle: Loc.s("Відкрити параметри клавіатури", "Open Keyboard Settings"))
        alert.addButton(withTitle: Loc.s("Пізніше", "Later"))
        NSApp.activate(ignoringOtherApps: true)
        guard alert.runModal() == .alertFirstButtonReturn,
              let url = URL(string: "x-apple.systempreferences:com.apple.Keyboard-Settings.extension") else { return }
        NSWorkspace.shared.open(url)
    }

    /// The full explanation once, then only a short reminder.
    static func remind(on screen: NSScreen) {
        guard UserDefaults.standard.bool(forKey: asked) else { return explain() }
        Toast.show(Loc.s("\(Hotkey.text) поки робить знімок macOS. Як це змінити, показано в меню Snaphint.",
                         "\(Hotkey.text) still takes a macOS screenshot. The Snaphint menu shows how to change that."), on: screen, kind: .info, seconds: 4)
    }
}
