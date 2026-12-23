import AppKit
import ServiceManagement

/// Start at login. macOS keeps the setting itself (System Settings → General → Login Items).
@MainActor
enum LoginItem {
    static var isOn: Bool { SMAppService.mainApp.status == .enabled }

    /// A copy in a disk image, or one that macOS runs from a temporary place, is gone after a restart.
    static func isTemporary(_ path: String) -> Bool { path.hasPrefix("/Volumes/") || path.contains("/AppTranslocation/") }

    static func toggle() {
        do {
            if isOn { return try SMAppService.mainApp.unregister() }
            if isTemporary(Bundle.main.bundlePath) {
                return say(Loc.s("Спершу перенесіть Snaphint у «Програми»", "Move Snaphint to Applications first"),
                           Loc.s("Перетягніть Snaphint у теку «Програми», запустіть його звідти й увімкніть автозапуск ще раз.",
                                 "Drag Snaphint to the Applications folder, open it from there and turn this on again."))
            }
            try SMAppService.mainApp.register()
        } catch {
            // Turned off by the user in System Settings: only they can allow it again, handled below.
            if SMAppService.mainApp.status != .requiresApproval {
                return say(Loc.s("Не вдалося змінити автозапуск", "Couldn't change start at login"), error.localizedDescription)
            }
        }
        if SMAppService.mainApp.status == .requiresApproval { SMAppService.openSystemSettingsLoginItems() }
    }

    private static func say(_ title: String, _ text: String) {
        let alert = NSAlert()
        alert.messageText = title
        alert.informativeText = text
        NSApp.activate(ignoringOtherApps: true)
        alert.runModal()
    }
}
