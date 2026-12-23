import AppKit
import ImageIO
import UniformTypeIdentifiers

/// Screenshot, scaled to fit, over a bar with the actions.
@MainActor
final class EditorView: FlippedView {
    static let margin: CGFloat = 16, barHeight: CGFloat = 46, barMargin: CGFloat = 12

    private let picture = PassthroughView()
    private(set) var canvas: CanvasView?
    private let bar = CardView()
    private let zoom = ChipView(fontSize: 11.5, padding: NSSize(width: 8, height: 3), radius: 9, dark: false)
    private let name = ChipView(fontSize: 11.5, padding: NSSize(width: 8, height: 3), radius: 9, dark: false)
    private let trash: IconButton
    private let newer: IconButton, older: IconButton
    private let position = ChipView(fontSize: 12.5, padding: NSSize(width: 10, height: 3), radius: 9, dark: false)
    private let navLine = PassthroughView()

    init(copy: @escaping () -> Void, saveAs: @escaping () -> Void, delete: @escaping () -> Void, navigate: @escaping (Int) -> Void = { _ in }) {
        let size = NSSize(width: 38, height: 38)
        trash = IconButton(.symbol("trash"), tip: Loc.s("Видалити (⌫)", "Delete (⌫)"), size: size, danger: true, action: delete)
        let round = NSSize(width: 32, height: 32)
        newer = IconButton(.symbol("chevron.left"), tip: Loc.s("Попередній (←)", "Previous (←)"), size: round, pointSize: 13) { navigate(-1) }
        older = IconButton(.symbol("chevron.right"), tip: Loc.s("Наступний (→)", "Next (→)"), size: round, pointSize: 13) { navigate(1) }
        super.init(frame: .zero)
        wantsLayer = true
        layer = Theme.background()
        picture.wantsLayer = true
        picture.layer?.contentsGravity = .resize
        picture.layer?.minificationFilter = .trilinear
        addSubview(picture)
        addSubview(bar)

        let copyButton = IconButton(.symbol("doc.on.doc"), tip: Loc.s("Копіювати (⌘C)", "Copy (⌘C)"), size: size, action: copy)
        let saveButton = IconButton(.symbol("square.and.arrow.down"), tip: Loc.s("Зберегти як… (⌘S)", "Save as… (⌘S)"), size: size, action: saveAs)
        copyButton.setFrameOrigin(NSPoint(x: 6, y: 4))
        saveButton.setFrameOrigin(NSPoint(x: 46, y: 4))
        bar.addSeparator(NSRect(x: 91, y: 12, width: 1, height: 22))
        navLine.wantsLayer = true
        navLine.layer?.backgroundColor = NSColor(white: 0, alpha: 0.1).cgColor
        [copyButton, saveButton, zoom, name, newer, position, older, navLine, trash].forEach(bar.addSubview)
        setPosition(nil)
    }

    /// Place among the gallery's screenshots; nil hides the navigation.
    func setPosition(_ place: (index: Int, count: Int)?) {
        [newer, position, older, navLine].forEach { $0.isHidden = place == nil }
        if let place {
            position.text = Loc.s("\(place.index + 1) з \(place.count)", "\(place.index + 1) of \(place.count)")
            newer.isEnabled = place.index > 0
            older.isEnabled = place.index < place.count - 1
        }
        needsLayout = true
    }

    required init?(coder: NSCoder) { fatalError("not used") }

    func show(_ canvas: CanvasView, name: String) {
        self.canvas?.removeFromSuperview()
        self.canvas = canvas
        picture.layer?.contents = canvas.renderer.image
        addSubview(canvas, positioned: .above, relativeTo: picture)
        self.name.text = name
        needsLayout = true
        layoutSubtreeIfNeeded()
    }

    /// Content size that shows the image at 100 %.
    static func ideal(_ image: CGSize) -> CGSize {
        CGSize(width: image.width + 2 * margin, height: image.height + 2 * margin + barHeight + barMargin)
    }

    override func layout() {
        super.layout()
        let m = Self.barMargin
        bar.frame = NSRect(x: m, y: bounds.height - m - Self.barHeight, width: bounds.width - 2 * m, height: Self.barHeight)
        trash.setFrameOrigin(NSPoint(x: bar.bounds.width - 44, y: 4))

        var right = trash.frame.minX
        if !position.isHidden {
            navLine.frame = NSRect(x: right - 7, y: 12, width: 1, height: 22)
            older.setFrameOrigin(NSPoint(x: right - 48, y: 7))
            position.setFrameOrigin(NSPoint(x: older.frame.minX - 6 - position.frame.width, y: (Self.barHeight - position.frame.height) / 2))
            newer.setFrameOrigin(NSPoint(x: position.frame.minX - 38, y: 7))
            right = newer.frame.minX
        }

        guard let canvas else { return }
        let size = canvas.renderer.size
        let room = CGSize(width: max(50, bounds.width - 2 * Self.margin), height: max(50, bar.frame.minY - 2 * Self.margin))
        let fit = min(1, room.width / size.width, room.height / size.height)
        let shown = CGSize(width: size.width * fit, height: size.height * fit)
        // Whole pixels, so an image at 100 % stays sharp.
        let scale = window?.backingScaleFactor ?? 2
        let x = (((bounds.width - shown.width) / 2) * scale).rounded() / scale
        let y = ((Self.margin + (room.height - shown.height) / 2) * scale).rounded() / scale
        CATransaction.begin()
        CATransaction.setDisableActions(true)
        picture.frame = CGRect(origin: CGPoint(x: x, y: y), size: shown)
        canvas.place(picture.frame)
        CATransaction.commit()

        let image = canvas.renderer.image
        zoom.text = "\(image.width) × \(image.height) px" + (fit < 0.999 ? " · \(Int((fit * 100).rounded()))%" : "")
        zoom.setFrameOrigin(NSPoint(x: 100, y: (Self.barHeight - zoom.frame.height) / 2))
        name.maxWidth = right - zoom.frame.maxX - 16
        name.setFrameOrigin(NSPoint(x: zoom.frame.maxX + 6, y: (Self.barHeight - name.frame.height) / 2))
    }
}

/// The editor: one window, reused by the next capture. Marks are written into the PNG
/// when the user copies, takes another screenshot or closes the window.
@MainActor
final class Editor: NSObject, NSWindowDelegate {
    private let library: Library
    private let choice = ToolChoice.shared
    private let window: NSWindow
    private(set) var view: EditorView!
    private var palette: Palette!
    private var url: URL?
    private var closing = false
    var onClose: () -> Void = {}
    /// After a copy; the argument says whether the screenshot was opened from the gallery.
    var onCopied: (Bool) -> Void = { _ in }
    private var fromGallery = false

    private var canvas: CanvasView? { view.canvas }

    init(library: Library) {
        self.library = library
        window = EditorWindow(contentRect: NSRect(x: 0, y: 0, width: 900, height: 650),
                              styleMask: [.titled, .closable, .miniaturizable, .resizable], backing: .buffered, defer: false)
        super.init()
        view = EditorView(copy: { [weak self] in self?.copy() }, saveAs: { [weak self] in self?.saveAs() }, delete: { [weak self] in self?.delete() },
                          navigate: { [weak self] in self?.navigate($0) })
        palette = Palette(choice: choice, undo: { [weak self] in self?.canvas?.undo(nil) }, redo: { [weak self] in self?.canvas?.redo(nil) })
        choice.onChange = [{ [weak self] in
            self?.palette.update()
            self?.canvas?.choiceChanged()
        }]
        (window as? EditorWindow)?.editor = self
        window.contentView = view
        window.contentMinSize = NSSize(width: 560, height: 392)
        window.delegate = self
        window.isReleasedWhenClosed = false
        window.animationBehavior = .none
        window.appearance = NSAppearance(named: .aqua)
        window.collectionBehavior = [.moveToActiveSpace, .fullScreenAuxiliary] // also over full-screen apps
    }

    /// Opens the window with this file, or shows it in the window that is already open.
    /// From the gallery it also shows the navigation.
    func show(_ url: URL, on screen: NSScreen, fromGallery: Bool = false) {
        guard open(url) else { return }
        self.fromGallery = fromGallery
        updatePosition()
        if !window.isVisible {
            sizeToImage(on: screen)
            window.alphaValue = 0
            palette.panel.alphaValue = 0
        }
        NSApp.activate(ignoringOtherApps: true)
        if window.isMiniaturized { window.deminiaturize(nil) }
        window.makeKeyAndOrderFront(nil)
        if palette.panel.parent == nil { window.addChildWindow(palette.panel, ordered: .above) }
        positionPalette()
        fade(to: 1)
    }

    private func open(_ url: URL) -> Bool {
        guard saveIfChanged() else { return false }
        guard let source = CGImageSourceCreateWithURL(url as CFURL, [kCGImageSourceShouldCache: false] as CFDictionary),
              let image = CGImageSourceCreateImageAtIndex(source, 0, [kCGImageSourceShouldCacheImmediately: true] as CFDictionary) else {
            alert(Loc.s("Не вдалося відкрити знімок", "Couldn't open the screenshot"), url.lastPathComponent)
            return false
        }
        let info = CGImageSourceCopyPropertiesAtIndex(source, 0, nil) as? [CFString: Any]
        let dpi = info?[kCGImagePropertyDPIWidth] as? Double ?? 72
        let canvas = CanvasView(renderer: MarkRenderer(image: image, scale: max(1, (dpi / 72).rounded())), choice: choice)
        canvas.onHistory = { [weak self] in self?.updateHistory() }
        canvas.onKey = { [weak self] in self?.key($0) ?? false }
        self.url = url
        view.show(canvas, name: url.lastPathComponent)
        window.title = "Snaphint · " + url.deletingPathExtension().lastPathComponent
        window.makeFirstResponder(canvas)
        updateHistory()
        return true
    }

    private func files() -> [URL] { library.list(oldestFirst: GalleryController.oldestFirst) }

    /// Compared by name: all files are in one folder, but its path may be spelled differently.
    private func index(in files: [URL]) -> Int? { files.firstIndex { $0.lastPathComponent == url?.lastPathComponent } }

    private func updatePosition() {
        let files = fromGallery ? files() : []
        view.setPosition(index(in: files).map { ($0, files.count) })
    }

    private func navigate(_ step: Int) {
        guard fromGallery, !closing else { return }
        let files = files(), target = (index(in: files) ?? 0) + step
        if files.indices.contains(target), open(files[target]) { updatePosition() }
    }

    private func updateHistory() { palette.setHistory(undo: canvas?.canUndo ?? false, redo: canvas?.canRedo ?? false) }

    /// Image at 100 %, at most 90 % of the screen; centred together with the palette on its left.
    private func sizeToImage(on screen: NSScreen) {
        guard let canvas else { return }
        let area = screen.visibleFrame
        let ideal = window.frameRect(forContentRect: NSRect(origin: .zero, size: EditorView.ideal(canvas.renderer.size))).size
        let least = window.frameRect(forContentRect: NSRect(origin: .zero, size: window.contentMinSize)).size
        let w = max(least.width, min(ideal.width, area.width * 0.9)), h = max(least.height, min(ideal.height, area.height * 0.9))
        let x = min(area.midX - w / 2 + Palette.width / 2, area.maxX - w)
        window.setFrame(NSRect(x: x.rounded(), y: (area.midY - h / 2).rounded(), width: w.rounded(), height: h.rounded()), display: false)
        view.layoutSubtreeIfNeeded()
    }

    private func positionPalette() {
        guard let screen = window.screen ?? NSScreen.main else { return }
        palette.position(beside: window.frame, on: screen.visibleFrame)
    }

    private func fade(to alpha: CGFloat, done: @escaping @MainActor () -> Void = {}) { Fade.run([window, palette.panel], to: alpha, done: done) }

    // MARK: Actions

    /// Writes the marks into the file if anything changed.
    @discardableResult
    func saveIfChanged() -> Bool {
        guard let canvas, let url else { return true }
        canvas.commitText()
        guard canvas.changed else { return true }
        do {
            try library.update(url, png: png(canvas))
            canvas.markSaved()
            return true
        } catch {
            alert(Loc.s("Не вдалося зберегти зміни", "Couldn't save changes"), error.localizedDescription)
            return false
        }
    }

    private func png(_ canvas: CanvasView) throws -> Data {
        guard let image = canvas.renderer.render(canvas.marks) else { throw CocoaError(.fileWriteUnknown) }
        return try Library.png(image, scale: canvas.renderer.scale)
    }

    func copy() {
        guard !closing, let canvas, let screen = window.screen ?? NSScreen.main else { return }
        guard saveIfChanged() else { return }
        do {
            Library.copy(png: try png(canvas))
        } catch {
            return alert(Loc.s("Не вдалося скопіювати", "Couldn't copy"), error.localizedDescription)
        }
        close()
        onCopied(fromGallery)
        Toast.show(Loc.s("Знімок скопійовано", "Screenshot copied"), on: screen)
    }

    func saveAs() {
        guard !closing, let canvas, let url else { return }
        canvas.commitText()
        let panel = NSSavePanel()
        panel.allowedContentTypes = [.png]
        panel.nameFieldStringValue = url.lastPathComponent
        panel.directoryURL = FileManager.default.urls(for: .desktopDirectory, in: .userDomainMask).first
        panel.beginSheetModal(for: window) { [weak self] response in
            MainActor.assumeIsolated {
                guard let self, response == .OK, let target = panel.url else { return }
                do {
                    try self.png(canvas).write(to: target, options: .atomic)
                    if let screen = self.window.screen { Toast.show(Loc.s("Збережено", "Saved"), on: screen) }
                } catch {
                    self.alert(Loc.s("Не вдалося зберегти", "Couldn't save"), error.localizedDescription)
                }
            }
        }
    }

    /// Straight to the Trash without a question; then shows the next screenshot, as on Windows.
    func delete() {
        guard !closing, let url else { return }
        let index = index(in: files()) ?? 0
        do {
            try library.trash(url)
        } catch {
            return alert(Loc.s("Не вдалося видалити", "Couldn't delete"), error.localizedDescription)
        }
        self.url = nil // nothing left to save
        if let screen = window.screen { Toast.show(Loc.s("Переміщено в Смітник", "Moved to Trash"), on: screen) }
        let files = files()
        if files.isEmpty || !open(files[min(index, files.count - 1)]) { return close() }
        updatePosition()
    }

    private func key(_ event: NSEvent) -> Bool {
        guard event.modifierFlags.intersection([.command, .control, .option, .shift]).isEmpty else { return false }
        switch event.keyCode { // physical keys, so they work in the Ukrainian layout too
        case 15: choice.tool = .rectangle // R
        case 0: choice.tool = .arrow      // A
        case 17: choice.tool = .text      // T
        case 11: choice.tool = .blur      // B
        case 123: navigate(-1) // ←
        case 124: navigate(1)  // →
        case 51, 117: if !event.isARepeat { delete() } // Backspace, Delete
        default: return false
        }
        return true
    }

    private func alert(_ title: String, _ text: String) {
        let alert = NSAlert()
        alert.alertStyle = .warning
        alert.messageText = title
        alert.informativeText = text
        NSApp.activate(ignoringOtherApps: true)
        alert.runModal()
    }

    // MARK: Window

    func close() {
        guard !closing else { return }
        closing = true
        fade(to: 0) { [self] in
            window.removeChildWindow(palette.panel)
            palette.panel.close()
            window.close()
            onClose()
        }
    }

    func windowShouldClose(_ sender: NSWindow) -> Bool {
        if saveIfChanged() { close() }
        return false
    }

    func windowDidResize(_ notification: Notification) { positionPalette() }
    func windowDidMove(_ notification: Notification) { positionPalette() }
    func windowDidChangeBackingProperties(_ notification: Notification) { view.needsLayout = true }
}

/// Receives the menu shortcuts that the text field doesn't take.
final class EditorWindow: NSWindow {
    weak var editor: Editor?
    @objc func copy(_ sender: Any?) { editor?.copy() }
    @objc func saveDocumentAs(_ sender: Any?) { editor?.saveAs() }
}

/// Never visible (Snaphint has no Dock icon), but it is what makes ⌘C, ⌘V, ⌘Z… work.
@MainActor
enum MainMenu {
    static func make() -> NSMenu {
        let main = NSMenu(), edit = NSMenu(title: "Edit")
        let items: [(String, String, String, NSEvent.ModifierFlags)] = [
            ("Undo", "undo:", "z", .command), ("Redo", "redo:", "z", [.command, .shift]), ("Redo ", "redo:", "y", .command),
            ("Cut", "cut:", "x", .command), ("Copy", "copy:", "c", .command), ("Paste", "paste:", "v", .command),
            ("Select All", "selectAll:", "a", .command), ("Save As", "saveDocumentAs:", "s", .command),
            ("Find", "findInGallery:", "f", .command),
            ("Close", "performClose:", "w", .command), ("Minimize", "performMiniaturize:", "m", .command),
            ("Quit", "terminate:", "q", .command),
        ]
        for (title, action, key, modifiers) in items {
            edit.addItem(withTitle: title, action: Selector((action)), keyEquivalent: key).keyEquivalentModifierMask = modifiers
        }
        main.addItem(withTitle: "Edit", action: nil, keyEquivalent: "").submenu = edit
        return main
    }
}
