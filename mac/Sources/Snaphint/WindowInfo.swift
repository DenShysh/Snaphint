import AppKit

/// The windows a screenshot shows: the main one (file name) and the rest (search only).
struct WindowInfo: Equatable {
    var app = ""
    var title = ""
    var url = ""
    var others: [String] = []

    static func describe(_ app: String, _ title: String) -> String {
        title.isEmpty ? app : app.isEmpty ? title : app + ": " + title
    }

    /// Short app name that is safe in a file name: Google Chrome → Chrome.
    static func shortName(_ name: String) -> String {
        let known = ["Visual Studio Code": "VSCode", "zoom.us": "Zoom", "Brave Browser": "Brave", "Yandex": "Yandex"]
        if let short = known[name] { return short }
        var text = name
        for prefix in ["Google ", "Microsoft "] where text.hasPrefix(prefix) { text.removeFirst(prefix.count) }
        let letters = text.filter { $0.isLetter || $0.isNumber }
        return String((letters.prefix(1).uppercased() + letters.dropFirst()).prefix(24))
    }
}

/// Which windows are where at the moment of the capture; taken before the overlay covers them.
struct WindowSnapshot {
    struct Window {
        let id: Int
        let app: String
        let title: String
        let bounds: CGRect // global points, origin at the top left of the main display
        let own: Bool      // Snaphint's own windows hide what is behind them but aren't named
        var pid: pid_t = 0
        var browser = false
    }

    let windows: [Window] // front to back
    let active: Int?

    static func take(frontmost: NSRunningApplication?) -> WindowSnapshot {
        let list = CGWindowListCopyWindowInfo([.optionOnScreenOnly, .excludeDesktopElements], kCGNullWindowID) as? [[String: Any]] ?? []
        var names: [pid_t: String] = [:], browsers: Set<pid_t> = []
        var active: Int?
        let windows = list.compactMap { info -> Window? in
            guard info[kCGWindowLayer as String] as? Int == 0, // ordinary windows: no menu bar, Dock or overlays
                  (info[kCGWindowAlpha as String] as? Double ?? 1) > 0.05,
                  let id = info[kCGWindowNumber as String] as? Int,
                  let pid = info[kCGWindowOwnerPID as String] as? pid_t,
                  let dict = info[kCGWindowBounds as String] as? NSDictionary,
                  let bounds = CGRect(dictionaryRepresentation: dict), bounds.width > 40, bounds.height > 40 else { return nil }
            if names[pid] == nil {
                // The bundle's file name isn't translated, unlike the app name.
                let app = NSRunningApplication(processIdentifier: pid)
                if PageAddress.isBrowser(app?.bundleIdentifier) { browsers.insert(pid) }
                names[pid] = app?.bundleURL?.deletingPathExtension().lastPathComponent
                    ?? info[kCGWindowOwnerName as String] as? String ?? ""
            }
            let own = pid == ProcessInfo.processInfo.processIdentifier
            if active == nil, !own, pid == frontmost?.processIdentifier { active = id }
            return Window(id: id, app: WindowInfo.shortName(names[pid] ?? ""), title: info[kCGWindowName as String] as? String ?? "",
                          bounds: bounds, own: own, pid: pid, browser: browsers.contains(pid))
        }
        return WindowSnapshot(windows: windows, active: active)
    }

    /// The windows in the area. The main one is the active window if it shows there, otherwise the one covering most of it.
    /// - Parameter addresses: page addresses by window number.
    func resolve(_ area: CGRect, addresses: [Int: String] = [:]) -> WindowInfo? {
        let grid = 24
        var shares: [Int: Int] = [:]
        let near = windows.filter { $0.bounds.intersects(area) }
        for gy in 0..<grid {
            for gx in 0..<grid {
                let p = CGPoint(x: area.minX + (CGFloat(gx) + 0.5) * area.width / CGFloat(grid),
                                y: area.minY + (CGFloat(gy) + 0.5) * area.height / CGFloat(grid))
                if let top = near.first(where: { $0.bounds.contains(p) }), !top.own { shares[top.id, default: 0] += 1 }
            }
        }
        let inside = near.filter { shares[$0.id] != nil }.sorted { shares[$0.id]! > shares[$1.id]! }
        guard let largest = inside.first else { return nil }
        // A window that only peeks in at the edge isn't what the screenshot is of.
        let main = inside.first { $0.id == active } ?? (shares[largest.id]! >= grid * grid / 5 ? largest : nil)
        var info = WindowInfo(app: main?.app ?? "", title: main?.title ?? "", url: main.flatMap { addresses[$0.id] } ?? "")
        let mainText = WindowInfo.describe(info.app, info.title)
        for window in inside where window.id != main?.id {
            let text = WindowInfo.describe(window.app, window.title)
            if !text.isEmpty, text != mainText, !info.others.contains(text) { info.others.append(text) }
        }
        return info
    }
}
