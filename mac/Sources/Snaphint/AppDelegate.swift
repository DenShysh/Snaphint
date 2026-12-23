import AppKit

@MainActor
final class AppDelegate: NSObject, NSApplicationDelegate, NSMenuDelegate {
    private var statusItem: NSStatusItem?
    private var hotkey: Hotkey?
    private var capturing = false
    private let library = Library.standard
    private var editor: Editor?
    private var gallery: GalleryController?
    private var recording: RecordingSession?
    private var video: VideoController?
    private var captureItem: NSMenuItem?, fpsItem: NSMenuItem?, loginItem: NSMenuItem?, addressItem: NSMenuItem?, systemItem: NSMenuItem?
    private var hotkeyWorks = false
    private var hotkeyWindow: HotkeyWindow?
    private var quitAfterRecording = false
    /// The app to go back to when the editor closes.
    private var previousApp: NSRunningApplication?

    nonisolated override init() { super.init() }

    func applicationDidFinishLaunching(_ notification: Notification) {
        NSApp.mainMenu = MainMenu.make()

        // A newer build replaces the one already running: both would hold the same hotkey.
        if let id = Bundle.main.bundleIdentifier {
            let others = NSRunningApplication.runningApplications(withBundleIdentifier: id).filter { $0 != .current }
            others.forEach { $0.terminate() }
            let deadline = Date().addingTimeInterval(2)
            while others.contains(where: { !$0.isTerminated }), Date() < deadline {
                RunLoop.current.run(until: Date().addingTimeInterval(0.05))
            }
        }

        let hotkey = Hotkey { [weak self] in MainActor.assumeIsolated { self?.capture() } }
        self.hotkey = hotkey
        let registered = hotkey.register()
        hotkeyWorks = registered
        createStatusItem()

        guard let screen = NSScreen.main else { return }
        if registered, Hotkey.isTakenBySystem {
            SystemShortcut.remind(on: screen)
        } else if registered {
            Toast.show(Loc.s("Натисніть \(Hotkey.text), щоб зробити знімок або записати відео.", "Press \(Hotkey.text) to take a screenshot or record a video."),
                       on: screen, kind: .info, seconds: 1.5)
        } else {
            Toast.show(Loc.s("Не вдалося зайняти \(Hotkey.text). Знімок можна зробити з меню Snaphint.",
                             "Couldn't use \(Hotkey.text). Take screenshots from the Snaphint menu."),
                       on: screen, kind: .error, seconds: 5)
        }
    }

    /// Quitting during a recording saves it first.
    func applicationShouldTerminate(_ sender: NSApplication) -> NSApplication.TerminateReply {
        guard let recording else { return .terminateNow }
        quitAfterRecording = true
        recording.stop()
        return .terminateLater
    }

    func applicationWillTerminate(_ notification: Notification) { editor?.saveIfChanged() }

    // MARK: Menu bar

    private func createStatusItem() {
        let item = NSStatusBar.system.statusItem(withLength: NSStatusItem.squareLength)
        item.button?.image = MenuBarIcon.make()
        item.button?.toolTip = "Snaphint \(version)"

        statusItem = item
        rebuildMenu()
    }

    private func rebuildMenu() { statusItem?.menu = makeMenu() }

    func makeMenu() -> NSMenu {
        let menu = NSMenu()
        let capture = add(to: menu, recording == nil ? Self.captureTitle : Self.stopTitle, "camera", #selector(captureFromMenu))
        captureItem = capture
        if hotkeyWorks {
            capture.keyEquivalent = Hotkey.combo.menuKey // shown only; the global hotkey does the work
            capture.keyEquivalentModifierMask = Hotkey.combo.modifiers
        }
        let system = add(to: menu, Loc.s("Як увімкнути \(Hotkey.text)…", "How to turn on \(Hotkey.text)…"), "exclamationmark.triangle", #selector(explainShortcut))
        system.isHidden = !Hotkey.isTakenBySystem
        systemItem = system
        add(to: menu, Loc.s("Галерея", "Gallery"), "square.grid.2x2", #selector(openGallery))

        let settings = NSMenu()
        add(to: settings, Loc.s("Гаряча клавіша…", "Hotkey…"), "keyboard", #selector(changeHotkey))
        // Bilingual, so it is found in either language.
        let languages = NSMenu()
        for (tag, title) in ["Українська", "English"].enumerated() {
            let language = NSMenuItem(title: title, action: #selector(changeLanguage), keyEquivalent: "")
            language.target = self
            language.tag = tag
            language.state = (tag == 0) == Loc.isUkrainian ? .on : .off
            languages.addItem(language)
        }
        submenu(of: settings, "Мова / Language", "globe", languages)
        settings.addItem(.separator())
        loginItem = add(to: settings, Loc.s("Запускати при вході", "Start at login"), "power", #selector(toggleLogin))
        let fps = add(to: settings, Loc.s("Відео 60 кадрів/с", "Video at 60 fps"), "video", #selector(toggleFps))
        fps.state = videoFps == 60 ? .on : .off
        fpsItem = fps
        addressItem = add(to: settings, Loc.s("Адреса сторінки у знімках із браузера", "Page address in browser screenshots"), "link", #selector(toggleAddress))
        settings.addItem(.separator())
        add(to: settings, Loc.s("Про програму", "About app"), "info.circle", #selector(openAbout))
        submenu(of: menu, Loc.s("Налаштування", "Settings"), "gearshape", settings)

        menu.delegate = self
        menu.addItem(.separator())
        add(to: menu, "Snaphint \(version)", "info.circle", #selector(openAbout)) // the version is a way to the site too
        add(to: menu, Loc.s("Вихід", "Quit"), "xmark", #selector(quit))
        return menu
    }

    private func submenu(of menu: NSMenu, _ title: String, _ symbol: String, _ content: NSMenu) {
        let item = NSMenuItem(title: title, action: nil, keyEquivalent: "")
        item.image = NSImage(systemSymbolName: symbol, accessibilityDescription: nil)
        item.submenu = content
        menu.addItem(item)
    }

    @discardableResult
    private func add(to menu: NSMenu, _ title: String, _ symbol: String, _ action: Selector) -> NSMenuItem {
        let item = NSMenuItem(title: title, action: action, keyEquivalent: "")
        item.target = self
        item.image = NSImage(systemSymbolName: symbol, accessibilityDescription: nil)
        menu.addItem(item)
        return item
    }

    private static var captureTitle: String { Loc.s("Знімок або відео", "Screenshot or video") }
    private static var stopTitle: String { Loc.s("Зупинити запис", "Stop recording") }

    private var videoFps: Int { UserDefaults.standard.integer(forKey: "VideoFps") == 60 ? 60 : 30 }

    /// The setting can also be changed in System Settings, so it is read each time.
    func menuWillOpen(_ menu: NSMenu) {
        loginItem?.state = LoginItem.isOn ? .on : .off
        systemItem?.isHidden = !Hotkey.isTakenBySystem
        // A dash: turned on here, but not yet allowed in System Settings.
        addressItem?.state = PageAddress.isOn ? .on : PageAddress.wanted ? .mixed : .off
    }

    @objc private func explainShortcut() { SystemShortcut.explain() }

    @objc private func toggleAddress() { PageAddress.toggle() }

    @objc private func openAbout() {
        guard !NSWorkspace.shared.open(Self.aboutPage), let screen = NSScreen.main else { return }
        Toast.show(Loc.s("Не вдалося відкрити сторінку", "Couldn't open the page"), on: screen, kind: .error)
    }

    static var aboutPage: URL { URL(string: Loc.s("https://bazhanka.app/about/snaphint", "https://bazhanka.app/en/about/snaphint"))! }

    @objc private func changeLanguage(_ item: NSMenuItem) {
        guard (item.tag == 0) != Loc.isUkrainian else { return }
        Loc.choose(ukrainian: item.tag == 0)
        rebuildMenu()
        gallery?.close() // opens again in the new language
    }

    @objc private func changeHotkey() {
        if let hotkeyWindow { return hotkeyWindow.focus() }
        notePrevious()
        hotkey?.unregister() // so the current combination can be pressed in the window too
        let window = HotkeyWindow(Hotkey.combo)
        hotkeyWindow = window
        window.onDone = { [weak self] combo in
            guard let self, let hotkey else { return }
            hotkeyWindow = nil
            let old = Hotkey.combo, done: Bool
            if let combo {
                done = hotkey.change(to: combo)
                hotkeyWorks = done || hotkey.register()
            } else {
                done = false
                hotkeyWorks = hotkey.register()
            }
            rebuildMenu()
            activatePrevious()
            guard let combo, let screen = NSScreen.main else { return }
            if done, combo.isSystem {
                SystemShortcut.explain()
            } else if done {
                Toast.show(Loc.s("Тепер знімок робиться клавішами \(combo.text).", "Screenshots are now taken with \(combo.text)."), on: screen, kind: .info, seconds: 3)
            } else {
                Toast.show(Loc.s("\(combo.text) вже використовує macOS або інша програма. Залишаю \(old.text).",
                                 "\(combo.text) is already used by macOS or another app. Keeping \(old.text)."), on: screen, kind: .error, seconds: 5)
            }
        }
        window.show()
    }

    @objc private func toggleLogin() { LoginItem.toggle() }

    @objc private func toggleFps() {
        UserDefaults.standard.set(videoFps == 60 ? 30 : 60, forKey: "VideoFps")
        fpsItem?.state = videoFps == 60 ? .on : .off
    }

    private var version: String {
        Bundle.main.object(forInfoDictionaryKey: "CFBundleShortVersionString") as? String ?? "dev"
    }

    @objc private func captureFromMenu() {
        // Let the menu fade out first, so it isn't in the picture.
        DispatchQueue.main.asyncAfter(deadline: .now() + 0.25) { self.capture() }
    }

    @objc private func openGallery() {
        notePrevious()
        if gallery == nil {
            let gallery = GalleryController(library: library) { [weak self] url, screen in
                url.isVideo ? self?.playVideo(url, on: screen, fromGallery: true) : self?.showEditor(url, on: screen, fromGallery: true)
            }
            gallery.onClose = { [weak self] in
                self?.gallery = nil
                self?.activatePrevious()
            }
            self.gallery = gallery
        }
        let mouse = NSEvent.mouseLocation
        if let screen = NSScreen.screens.first(where: { $0.frame.contains(mouse) }) ?? NSScreen.main { gallery?.show(on: screen) }
    }

    @objc private func quit() { NSApp.terminate(nil) }

    // MARK: Capture

    private func capture() {
        // The same hotkey or menu item stops a recording.
        if let recording { return recording.stop() }
        guard !capturing else { return }
        capturing = true
        Task {
            defer { capturing = false }
            guard Permission.check() else { return }
            Toast.hide()
            do {
                let front = notePrevious()
                let windows = WindowSnapshot.take(frontmost: front)
                let addresses = PageAddress.read(windows.windows)
                let shots = try await ScreenCapture.captureAll()
                guard let selection = await OverlayController().run(shots) else {
                    if let front, front != .current { activate(front) }
                    return
                }
                if selection.video {
                    // Back to the app that is being recorded, in front of our own windows.
                    if let front, front != .current { activate(front) }
                    return try record(selection, windows: windows.resolve(selection.area, addresses: await addresses.value))
                }
                let png = try Library.png(selection.image, scale: selection.scale)
                do {
                    showEditor(try library.save(png: png, window: windows.resolve(selection.area, addresses: await addresses.value)), on: selection.screen)
                } catch {
                    Library.copy(png: png) // a full disk must not lose the screenshot
                    throw error
                }
            } catch {
                alert(Loc.s("Не вдалося зробити знімок", "Couldn't take a screenshot"), error)
            }
        }
    }

    private func alert(_ title: String, _ error: Error) {
        let alert = NSAlert()
        alert.alertStyle = .warning
        alert.messageText = title
        alert.informativeText = error.localizedDescription
        NSApp.activate(ignoringOtherApps: true)
        alert.runModal()
    }

    // MARK: Video

    private func record(_ selection: Selection, windows: WindowInfo?) throws {
        let session = try RecordingSession(screen: selection.screen, area: selection.area, fps: videoFps)
        let date = Date()
        recording = session
        captureItem?.title = Self.stopTitle
        session.onFinish = { [weak self] file, seen, error in
            guard let self else { return }
            recording = nil
            captureItem?.title = Self.captureTitle
            defer { if quitAfterRecording { NSApp.reply(toApplicationShouldTerminate: true) } }
            if let file {
                var info = windows ?? WindowInfo()
                let main = WindowInfo.describe(info.app, info.title)
                info.others += seen.filter { $0 != main && !info.others.contains($0) }
                do {
                    let url = try library.save(video: file, at: date, window: info)
                    if !quitAfterRecording {
                        notePrevious()
                        playVideo(url, on: selection.screen)
                    }
                } catch {
                    if !quitAfterRecording { alert(Loc.s("Не вдалося зберегти відео", "Couldn't save the video"), error) }
                }
            } else if let error, !quitAfterRecording {
                alert(Loc.s("Не вдалося записати відео", "Couldn't record the video"), error)
            }
        }
        session.start()
    }

    private func playVideo(_ url: URL, on screen: NSScreen, fromGallery: Bool = false) {
        Task {
            guard let pixels = await VideoController.pixels(of: url) else {
                return Toast.show(Loc.s("Не вдалося відкрити відео", "Couldn't open the video"), on: screen, kind: .error)
            }
            video?.close(fade: false)
            let controller = VideoController(url: url, pixels: pixels, library: library)
            controller.onClose = { [weak self, weak controller] in
                guard let self, video === controller else { return }
                video = nil
                activatePrevious()
            }
            if fromGallery { controller.onCopied = { [weak self] in self?.gallery?.close() } }
            video = controller
            controller.show(on: screen)
        }
    }

    @discardableResult
    private func notePrevious() -> NSRunningApplication? {
        let front = NSWorkspace.shared.frontmostApplication
        if front != .current { previousApp = front }
        return front
    }

    private func showEditor(_ url: URL, on screen: NSScreen, fromGallery: Bool = false) {
        if editor == nil {
            let editor = Editor(library: library)
            editor.onClose = { [weak self] in
                self?.editor = nil
                self?.activatePrevious()
            }
            editor.onCopied = { [weak self] fromGallery in if fromGallery { self?.gallery?.close() } }
            self.editor = editor
        }
        editor?.show(url, on: screen, fromGallery: fromGallery)
    }

    private func activatePrevious() {
        guard editor == nil, gallery == nil, video == nil, hotkeyWindow == nil, NSApp.isActive, let app = previousApp else { return }
        activate(app)
    }

    private func activate(_ app: NSRunningApplication) {
        guard !app.isTerminated else { return }
        if #available(macOS 14.0, *) { NSApp.yieldActivation(to: app) }
        app.activate(options: [])
    }
}
