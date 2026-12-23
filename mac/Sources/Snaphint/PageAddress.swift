import AppKit
import ApplicationServices

/// The page address of a browser window, read through Accessibility. Off until turned on in the menu.
enum PageAddress {
    private static let setting = "PageAddress"
    static var wanted: Bool {
        get { UserDefaults.standard.bool(forKey: setting) }
        set { UserDefaults.standard.set(newValue, forKey: setting) }
    }
    static var isOn: Bool { wanted && AXIsProcessTrusted() }

    private static let browsers = ["com.apple.Safari", "com.google.Chrome", "org.chromium.Chromium", "com.brave.Browser", "company.thebrowser.",
                                   "com.operasoftware.Opera", "com.microsoft.edgemac", "org.mozilla.", "com.vivaldi.Vivaldi", "com.duckduckgo.macos.browser",
                                   "ru.yandex.desktop.yandex-browser", "app.zen-browser.zen"]

    static func isBrowser(_ bundleID: String?) -> Bool { bundleID.map { id in browsers.contains { id.hasPrefix($0) } } ?? false }

    @MainActor
    static func toggle() {
        if isOn { return wanted = false }
        let alert = NSAlert()
        alert.messageText = Loc.s("Додавати адресу сторінки до знімків із браузера?", "Add the page address to browser screenshots?")
        alert.informativeText = Loc.s(
            "Для цього macOS попросить дозвіл «Доступність». Увімкніть Snaphint у списку. Він читає лише адресу сторінки у вікні браузера, яке ви знімаєте, і зберігає її разом зі знімком на цьому Mac.",
            "macOS will ask for the Accessibility permission: turn on Snaphint in the list. It only reads the page address of the browser window you capture and keeps it with the screenshot on this Mac.")
        alert.addButton(withTitle: Loc.s("Продовжити", "Continue"))
        alert.addButton(withTitle: Loc.s("Скасувати", "Cancel"))
        if !AXIsProcessTrusted() {
            NSApp.activate(ignoringOtherApps: true)
            guard alert.runModal() == .alertFirstButtonReturn else { return wanted = false }
            _ = AXIsProcessTrustedWithOptions([kAXTrustedCheckOptionPrompt.takeUnretainedValue() as String: true] as CFDictionary)
        }
        wanted = true
    }

    /// Addresses of the front browser windows, by window number. Runs while the user selects an area, so it never delays the capture.
    static func read(_ windows: [WindowSnapshot.Window]) -> Task<[Int: String], Never> {
        guard isOn else { return Task { [:] } }
        let candidates = windows.filter { $0.browser }.prefix(4)
        return Task.detached(priority: .userInitiated) {
            let deadline = Date().addingTimeInterval(1.5)
            var result: [Int: String] = [:]
            for window in candidates where Date() < deadline { result[window.id] = read(window, until: deadline) }
            return result
        }
    }

    private static func read(_ window: WindowSnapshot.Window, until deadline: Date) -> String? {
        let app = AXUIElementCreateApplication(window.pid)
        AXUIElementSetMessagingTimeout(app, 0.3)
        let all = value(app, kAXWindowsAttribute) as? [AXUIElement] ?? []
        // The same place on screen; two windows exactly on top of each other differ by title.
        let same = all.filter { frame($0).map { abs($0.minX - window.bounds.minX) < 2 && abs($0.minY - window.bounds.minY) < 2 && abs($0.width - window.bounds.width) < 2 && abs($0.height - window.bounds.height) < 2 } ?? false }
        guard let root = same.first(where: { value($0, kAXTitleAttribute) as? String == window.title }) ?? same.first else { return nil }

        // Through the browser's frame, never into the page itself. The page knows its full address;
        // the address bar is the second choice (Safari shows only the site there).
        var queue = [root], next = 0, typed: String?
        while next < queue.count, next < 800, Date() < deadline {
            let element = queue[next]
            next += 1
            let role = value(element, kAXRoleAttribute) as? String
            if role == "AXWebArea" {
                if let url = value(element, "AXURL") as? URL, ["http", "https"].contains(url.scheme?.lowercased()) { return url.absoluteString }
                continue
            }
            if role == kAXTextFieldRole || role == kAXComboBoxRole {
                if typed == nil { typed = normalize(value(element, kAXValueAttribute) as? String) }
                continue
            }
            queue += value(element, kAXChildrenAttribute) as? [AXUIElement] ?? []
        }
        return typed
    }

    private static func value(_ element: AXUIElement, _ name: String) -> AnyObject? {
        var result: CFTypeRef?
        return AXUIElementCopyAttributeValue(element, name as CFString, &result) == .success ? result : nil
    }

    private static func frame(_ element: AXUIElement) -> CGRect? {
        guard let p = value(element, kAXPositionAttribute), let s = value(element, kAXSizeAttribute),
              CFGetTypeID(p) == AXValueGetTypeID(), CFGetTypeID(s) == AXValueGetTypeID() else { return nil }
        var origin = CGPoint.zero, size = CGSize.zero
        AXValueGetValue(p as! AXValue, .cgPoint, &origin)
        AXValueGetValue(s as! AXValue, .cgSize, &size)
        return CGRect(origin: origin, size: size)
    }

    /// Browsers hide "https://" in the address bar: put it back. Text that isn't an address (a search, an empty tab) gives nil.
    static func normalize(_ text: String?) -> String? {
        let text = (text ?? "").trimmingCharacters(in: .whitespacesAndNewlines)
        if text.isEmpty || text.contains(where: \.isWhitespace) { return nil }
        if text.contains("://") { return text.lowercased().hasPrefix("http") ? text : nil }
        if text.lowercased().hasPrefix("localhost") { return "http://" + text }
        return text.contains(".") ? "https://" + text : nil
    }

    /// For the gallery: without https://, www. and a slash at the end.
    static func short(_ url: String) -> String {
        var text = url
        for prefix in ["https://", "http://", "www."] where text.lowercased().hasPrefix(prefix) { text.removeFirst(prefix.count) }
        while text.hasSuffix("/") { text.removeLast() }
        return text
    }
}
