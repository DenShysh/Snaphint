import AppKit

/// macOS Screen Recording permission.
@MainActor
enum Permission {
    private static let askedKey = "AskedForScreenRecording"

    /// True when the screen can be captured; otherwise shows what to do and returns false.
    static func check() -> Bool {
        if CGPreflightScreenCaptureAccess() { return true }

        // The first time macOS shows its own prompt; after that it stays silent and we explain.
        if !UserDefaults.standard.bool(forKey: askedKey) {
            UserDefaults.standard.set(true, forKey: askedKey)
            return CGRequestScreenCaptureAccess()
        }

        let alert = NSAlert()
        alert.messageText = Loc.s("Snaphint потрібен дозвіл на запис екрана", "Snaphint needs the Screen Recording permission")
        alert.informativeText = Loc.s(
            "Відкрийте «Системні параметри» → «Приватність і безпека» → «Запис екрана та системного аудіо», увімкніть Snaphint, а потім перезапустіть його.",
            "Open System Settings → Privacy & Security → Screen & System Audio Recording, turn on Snaphint, then restart it.")
        alert.addButton(withTitle: Loc.s("Відкрити параметри", "Open Settings"))
        alert.addButton(withTitle: Loc.s("Перезапустити Snaphint", "Restart Snaphint"))
        alert.addButton(withTitle: Loc.s("Скасувати", "Cancel"))
        NSApp.activate(ignoringOtherApps: true)
        switch alert.runModal() {
        case .alertFirstButtonReturn:
            CGRequestScreenCaptureAccess() // makes sure Snaphint is in the list
            NSWorkspace.shared.open(URL(string: "x-apple.systempreferences:com.apple.preference.security?Privacy_ScreenCapture")!)
        case .alertSecondButtonReturn:
            restart()
        default:
            break
        }
        return false
    }

    private static func restart() {
        let config = NSWorkspace.OpenConfiguration()
        config.createsNewApplicationInstance = true
        // The new instance closes this one (see AppDelegate).
        NSWorkspace.shared.openApplication(at: Bundle.main.bundleURL, configuration: config)
    }
}
