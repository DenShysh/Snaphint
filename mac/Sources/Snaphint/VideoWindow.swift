import AVFoundation
import AppKit
import UniformTypeIdentifiers

/// Timeline: click or drag to jump to any moment.
final class SeekBar: NSView {
    var fraction: CGFloat = 0 { didSet { needsDisplay = true } }
    var onSeek: (CGFloat) -> Void = { _ in }
    private let knob: CGFloat = 12

    override func draw(_ dirtyRect: NSRect) {
        let track = NSRect(x: 0, y: bounds.midY - 2, width: bounds.width, height: 4)
        NSColor(white: 0, alpha: 0.12).setFill()
        NSBezierPath(roundedRect: track, xRadius: 2, yRadius: 2).fill()
        let x = knob / 2 + (bounds.width - knob) * min(max(fraction, 0), 1)
        Theme.accent.setFill()
        NSBezierPath(roundedRect: NSRect(x: 0, y: track.minY, width: x, height: 4), xRadius: 2, yRadius: 2).fill()
        NSBezierPath(ovalIn: NSRect(x: x - knob / 2, y: bounds.midY - knob / 2, width: knob, height: knob)).fill()
    }

    override func mouseDown(with event: NSEvent) { jump(event) }
    override func mouseDragged(with event: NSEvent) { jump(event) }

    private func jump(_ event: NSEvent) {
        let x = convert(event.locationInWindow, from: nil).x
        fraction = min(max((x - knob / 2) / max(1, bounds.width - knob), 0), 1)
        onSeek(fraction)
    }
}

/// The video in a loop over a bar with the timeline and the actions.
@MainActor
final class VideoView: FlippedView {
    static let margin: CGFloat = 16, barHeight: CGFloat = 72, barMargin: CGFloat = 12

    let player: AVPlayer
    private let playerLayer: AVPlayerLayer
    private let bar = CardView()
    private let seek = SeekBar()
    private let position = NSTextField(labelWithString: "0:00.0"), length = NSTextField(labelWithString: "0:00.0")
    private let info = ChipView(fontSize: 11.5, padding: NSSize(width: 8, height: 3), radius: 9, dark: false)
    private let name = ChipView(fontSize: 11.5, padding: NSSize(width: 8, height: 3), radius: 9, dark: false)
    private var play: IconButton!
    private let trash: IconButton
    private let badge = PassthroughView(frame: NSRect(x: 0, y: 0, width: 64, height: 64))
    private(set) var paused = false
    private(set) var duration = 0.0
    private var pending: Double?, seeking = false
    private var observers: [Any] = []

    init(url: URL, pixels: CGSize, copy: @escaping () -> Void, saveAs: @escaping () -> Void, delete: @escaping () -> Void) {
        let item = AVPlayerItem(url: url)
        player = AVPlayer(playerItem: item)
        player.isMuted = true
        player.actionAtItemEnd = .none
        playerLayer = AVPlayerLayer(player: player)
        let size = NSSize(width: 38, height: 38)
        trash = IconButton(.symbol("trash"), tip: Loc.s("Видалити (⌫)", "Delete (⌫)"), size: size, danger: true, action: delete)
        super.init(frame: .zero)
        wantsLayer = true
        layer = Theme.background()
        playerLayer.videoGravity = .resizeAspect
        layer?.addSublayer(playerLayer)

        badge.wantsLayer = true
        badge.layer?.cornerRadius = 32
        badge.layer?.backgroundColor = NSColor(white: 0.11, alpha: 0.55).cgColor
        let triangle = NSImageView(frame: NSRect(x: 2, y: 0, width: 64, height: 64))
        triangle.image = NSImage(systemSymbolName: "play.fill", accessibilityDescription: nil)?.withSymbolConfiguration(.init(pointSize: 24, weight: .regular))
        triangle.contentTintColor = .white
        badge.addSubview(triangle)
        badge.isHidden = true
        addSubview(badge)
        addSubview(bar)

        play = IconButton(.symbol("pause.fill"), tip: Loc.s("Пауза / відтворити (пробіл). Стрілки ← →: на 1 с назад / вперед", "Pause / play (Space). Arrows ← →: 1 s back / forward"),
                          size: size) { [weak self] in self?.togglePause() }
        let copyButton = IconButton(.symbol("doc.on.doc"), tip: Loc.s("Копіювати файл (⌘C)", "Copy file (⌘C)"), size: size, action: copy)
        let saveButton = IconButton(.symbol("square.and.arrow.down"), tip: Loc.s("Зберегти як… (⌘S)", "Save as… (⌘S)"), size: size, action: saveAs)
        for (button, x) in [(play!, 6), (copyButton, 54), (saveButton, 94)] { button.setFrameOrigin(NSPoint(x: x, y: 30)) }
        bar.addSeparator(NSRect(x: 49, y: 38, width: 1, height: 22))
        bar.addSeparator(NSRect(x: 139, y: 38, width: 1, height: 22))
        for label in [position, length] {
            label.font = .monospacedDigitSystemFont(ofSize: 11.5, weight: .regular)
            label.textColor = Theme.textSecondary
        }
        length.alignment = .right
        info.text = "\(Int(pixels.width)) × \(Int(pixels.height)) px"
        name.text = url.lastPathComponent
        [position, seek, length, play, copyButton, saveButton, info, name, trash].forEach(bar.addSubview)

        seek.onSeek = { [weak self] fraction in
            guard let self, duration > 0 else { return }
            if !paused { togglePause() }
            go(to: Double(fraction) * duration)
        }
        observers.append(NotificationCenter.default.addObserver(forName: AVPlayerItem.didPlayToEndTimeNotification, object: item, queue: .main) { [weak self] _ in
            MainActor.assumeIsolated { self?.loop() }
        })
        observers.append(player.addPeriodicTimeObserver(forInterval: CMTime(value: 1, timescale: 25), queue: .main) { [weak self] time in
            MainActor.assumeIsolated { self?.show(time.seconds) }
        })
        Task { [weak self] in
            guard let length = try? await item.asset.load(.duration).seconds else { return }
            self?.duration = length
            self?.length.stringValue = Self.format(length)
        }
    }

    required init?(coder: NSCoder) { fatalError("not used") }

    func stop() {
        player.pause()
        if observers.count == 2 {
            NotificationCenter.default.removeObserver(observers[0])
            player.removeTimeObserver(observers[1])
        }
        observers = []
        player.replaceCurrentItem(with: nil)
    }

    static func ideal(_ video: CGSize) -> CGSize {
        CGSize(width: video.width + 2 * margin, height: video.height + 2 * margin + barHeight + barMargin)
    }

    static func format(_ seconds: Double) -> String {
        let tenths = Int(max(0, seconds) * 10 + 0.001)
        return "\(tenths / 600):" + String(format: "%02d.%d", tenths / 10 % 60, tenths % 10)
    }

    private func loop() {
        guard !paused else { return }
        player.seek(to: .zero, toleranceBefore: .zero, toleranceAfter: .zero)
        player.play()
    }

    private func show(_ seconds: Double) {
        guard duration > 0, !seeking, pending == nil else { return }
        seek.fraction = seconds / duration
        position.stringValue = Self.format(min(seconds, duration))
    }

    func togglePause() {
        paused.toggle()
        paused ? player.pause() : player.play()
        badge.isHidden = !paused
        play.set(.symbol(paused ? "play.fill" : "pause.fill")) // shows what a click will do
    }

    func step(_ seconds: Double) { go(to: player.currentTime().seconds + seconds) }

    /// While one jump is on its way, only the newest of the next ones is kept.
    private func go(to seconds: Double) {
        guard duration > 0 else { return }
        let target = min(max(seconds, 0), duration)
        seek.fraction = target / duration
        position.stringValue = Self.format(target)
        pending = target
        runSeek()
    }

    private func runSeek() {
        guard !seeking, let target = pending else { return }
        pending = nil
        seeking = true
        // Slightly before the end, where there is still a picture.
        let time = CMTime(seconds: min(target, max(0, duration - 0.02)), preferredTimescale: 600)
        player.seek(to: time, toleranceBefore: .zero, toleranceAfter: .zero) { [weak self] _ in
            DispatchQueue.main.async {
                MainActor.assumeIsolated {
                    self?.seeking = false
                    self?.runSeek()
                }
            }
        }
    }

    override func mouseUp(with event: NSEvent) {
        if convert(event.locationInWindow, from: nil).y < bar.frame.minY { togglePause() }
    }

    override func layout() {
        super.layout()
        let m = Self.barMargin
        bar.frame = NSRect(x: m, y: bounds.height - m - Self.barHeight, width: bounds.width - 2 * m, height: Self.barHeight)
        CATransaction.begin()
        CATransaction.setDisableActions(true)
        playerLayer.frame = CGRect(x: Self.margin, y: Self.margin, width: max(1, bounds.width - 2 * Self.margin), height: max(1, bar.frame.minY - 2 * Self.margin))
        CATransaction.commit()
        badge.setFrameOrigin(NSPoint(x: playerLayer.frame.midX - 32, y: playerLayer.frame.midY - 32))
        position.frame = NSRect(x: 12, y: 9, width: 44, height: 16)
        length.frame = NSRect(x: bar.bounds.width - 56, y: 9, width: 44, height: 16)
        seek.frame = NSRect(x: 60, y: 8, width: bar.bounds.width - 120, height: 18)
        trash.setFrameOrigin(NSPoint(x: bar.bounds.width - 44, y: 30))
        info.setFrameOrigin(NSPoint(x: 148, y: 49 - info.frame.height / 2))
        name.maxWidth = trash.frame.minX - info.frame.maxX - 16
        name.setFrameOrigin(NSPoint(x: info.frame.maxX + 6, y: 49 - name.frame.height / 2))
    }
}

/// Opens after a recording and from the gallery.
@MainActor
final class VideoController: NSObject, NSWindowDelegate {
    private let url: URL
    private let library: Library
    private let window: VideoPlayerWindow
    private let view: VideoView
    private let pixels: CGSize
    private var closing = false
    var onClose: () -> Void = {}
    var onCopied: () -> Void = {}

    init(url: URL, pixels: CGSize, library: Library) {
        self.url = url
        self.library = library
        self.pixels = pixels
        window = VideoPlayerWindow(contentRect: NSRect(x: 0, y: 0, width: 900, height: 650),
                                   styleMask: [.titled, .closable, .miniaturizable, .resizable], backing: .buffered, defer: false)
        var actions: [() -> Void] = []
        view = VideoView(url: url, pixels: pixels, copy: { actions[0]() }, saveAs: { actions[1]() }, delete: { actions[2]() })
        super.init()
        actions = [{ [weak self] in self?.copy() }, { [weak self] in self?.saveAs() }, { [weak self] in self?.delete() }]
        window.title = "Snaphint · " + url.deletingPathExtension().lastPathComponent
        window.contentView = view
        window.contentMinSize = NSSize(width: 460, height: 300)
        window.delegate = self
        window.isReleasedWhenClosed = false
        window.animationBehavior = .none
        window.appearance = NSAppearance(named: .aqua)
        window.collectionBehavior = [.moveToActiveSpace, .fullScreenAuxiliary]
        window.onCopy = { [weak self] in self?.copy() }
        window.onSave = { [weak self] in self?.saveAs() }
        window.onKey = { [weak self] in self?.key($0) ?? false }
    }

    /// Size of the picture in a video file, in pixels.
    static func pixels(of url: URL) async -> CGSize? {
        guard let track = try? await AVURLAsset(url: url).loadTracks(withMediaType: .video).first else { return nil }
        return try? await track.load(.naturalSize)
    }

    /// Video at 100 % if it fits in 90 % of the screen, centred.
    func show(on screen: NSScreen) {
        let area = screen.visibleFrame, scale = screen.backingScaleFactor
        let ideal = window.frameRect(forContentRect: NSRect(origin: .zero, size: VideoView.ideal(CGSize(width: pixels.width / scale, height: pixels.height / scale)))).size
        let least = window.frameRect(forContentRect: NSRect(origin: .zero, size: window.contentMinSize)).size
        let fit = min(1, area.width * 0.9 / ideal.width, area.height * 0.9 / ideal.height)
        let w = max(least.width, ideal.width * fit).rounded(), h = max(least.height, ideal.height * fit).rounded()
        window.setFrame(NSRect(x: (area.midX - w / 2).rounded(), y: (area.midY - h / 2).rounded(), width: w, height: h), display: false)
        window.alphaValue = 0
        NSApp.activate(ignoringOtherApps: true)
        window.makeKeyAndOrderFront(nil)
        Fade.run([window], to: 1)
        view.player.play()
    }

    func close(fade: Bool = true) {
        guard !closing else { return }
        closing = true
        let done = { [self] in
            view.stop()
            window.close()
            onClose()
        }
        fade ? Fade.run([window], to: 0, done: done) : done()
    }

    func windowShouldClose(_ sender: NSWindow) -> Bool {
        close()
        return false
    }

    private func key(_ event: NSEvent) -> Bool {
        guard event.modifierFlags.intersection([.command, .control, .option]).isEmpty else { return false }
        switch event.keyCode {
        case 49: if !event.isARepeat { view.togglePause() } // Space
        case 123: view.step(-1)
        case 124: view.step(1)
        case 51, 117: if !event.isARepeat { delete() }
        case 53: close()
        default: return false
        }
        return true
    }

    private func copy() {
        guard !closing, let screen = window.screen ?? NSScreen.main else { return }
        Library.copy(file: url)
        close()
        onCopied()
        Toast.show(Loc.s("Відео скопійовано: вставте його через ⌘V", "Video copied: paste it with ⌘V"), on: screen)
    }

    private func saveAs() {
        guard !closing else { return }
        let panel = NSSavePanel()
        panel.allowedContentTypes = [.mpeg4Movie]
        panel.nameFieldStringValue = url.lastPathComponent
        panel.directoryURL = FileManager.default.urls(for: .desktopDirectory, in: .userDomainMask).first
        panel.beginSheetModal(for: window) { [weak self] response in
            MainActor.assumeIsolated {
                guard let self, response == .OK, let target = panel.url, let screen = self.window.screen ?? NSScreen.main else { return }
                do {
                    // The panel has already asked about replacing. Saving over itself changes nothing.
                    if target.standardizedFileURL != self.url.standardizedFileURL {
                        try Data(contentsOf: self.url, options: .mappedIfSafe).write(to: target, options: .atomic)
                    }
                    Toast.show(Loc.s("Збережено", "Saved"), on: screen)
                } catch {
                    Toast.show(Loc.s("Не вдалося зберегти: ", "Couldn't save: ") + error.localizedDescription, on: screen, kind: .error, seconds: 4)
                }
            }
        }
    }

    private func delete() {
        guard !closing, let screen = window.screen ?? NSScreen.main else { return }
        do {
            try library.trash(url)
            close()
            Toast.show(Loc.s("Переміщено в Смітник", "Moved to Trash"), on: screen)
        } catch {
            Toast.show(Loc.s("Не вдалося видалити", "Couldn't delete"), on: screen, kind: .error)
        }
    }
}

final class VideoPlayerWindow: NSWindow {
    var onCopy: () -> Void = {}, onSave: () -> Void = {}
    var onKey: (NSEvent) -> Bool = { _ in false }
    @objc func copy(_ sender: Any?) { onCopy() }
    @objc func saveDocumentAs(_ sender: Any?) { onSave() }
    override func keyDown(with event: NSEvent) { if !onKey(event) { super.keyDown(with: event) } }
}

/// Windows open like on Windows and close faster, so the previous app gets the keyboard back sooner.
@MainActor
enum Fade {
    static func run(_ windows: [NSWindow], to alpha: CGFloat, done: @escaping @MainActor () -> Void = {}) {
        NSAnimationContext.runAnimationGroup({ context in
            context.duration = alpha > 0 ? 0.5 : 0.2
            context.timingFunction = alpha > 0 ? CAMediaTimingFunction(controlPoints: 0.215, 0.61, 0.355, 1) : CAMediaTimingFunction(name: .easeIn)
            windows.forEach { $0.animator().alphaValue = alpha }
        }, completionHandler: { MainActor.assumeIsolated { done() } })
    }
}
