import AppKit

/// One video recording: a red dashed frame around the area, a countdown in big digits and a small panel
/// with the timer and Stop. None of them get into the video; the yellow click mark and the scroll mark do.
@MainActor
final class RecordingSession {
    static let maxSeconds = 8.0
    private static let countdown = 3.0, band: CGFloat = 4

    private let recorder: VideoRecorder
    private let front: NSRunningApplication?
    private let frame: NSPanel, controls: NSPanel, click: NSPanel, scroll: NSPanel
    private let scrollMark: ScrollMarkView
    private var meter = ScrollMeter()
    private var monitors: [Any] = []
    private let digits = NSTextField(labelWithString: "")
    private let time = NSTextField(labelWithString: "")
    private let dot = PassthroughView(frame: NSRect(x: 12, y: 14, width: 10, height: 10))
    private var timer: Timer?
    private var zero = Date()
    private var recording = false, finishing = false
    private var lastPress = Date.distantPast
    private var ticks = 0
    private var seen: [String] = []

    /// Called once: a file in the temporary folder with the windows that were active, or an error, or neither when cancelled.
    var onFinish: (URL?, [String], Error?) -> Void = { _, _, _ in }

    init(screen: NSScreen, area: CGRect, fps: Int) throws {
        front = NSWorkspace.shared.frontmostApplication
        let origin = CGDisplayBounds(screen.displayID).origin
        recorder = try VideoRecorder(display: screen.displayID, area: area.offsetBy(dx: -origin.x, dy: -origin.y),
                                     scale: screen.backingScaleFactor, fps: fps, maxSeconds: Self.maxSeconds)
        let local = area.offsetBy(dx: -origin.x, dy: -origin.y)
        let rect = NSRect(x: screen.frame.minX + local.minX, y: screen.frame.maxY - local.maxY, width: local.width, height: local.height)

        let outer = rect.insetBy(dx: -Self.band, dy: -Self.band)
        frame = Self.panel(outer, clickThrough: true)
        let border = CAShapeLayer()
        border.path = CGPath(rect: NSRect(origin: .zero, size: outer.size).insetBy(dx: 1.5, dy: 1.5), transform: nil)
        border.fillColor = nil
        border.strokeColor = Theme.danger.cgColor
        border.lineWidth = 2
        border.lineDashPattern = [8, 6]
        let frameView = NSView(frame: NSRect(origin: .zero, size: outer.size))
        frameView.wantsLayer = true
        frameView.layer?.addSublayer(border)
        let size = min(300, rect.height * 0.6, rect.width * 0.8)
        digits.font = .monospacedDigitSystemFont(ofSize: max(12, size * 0.8), weight: .bold)
        digits.textColor = .white
        digits.alignment = .center
        digits.wantsLayer = true
        let glow = NSShadow()
        glow.shadowBlurRadius = 14
        glow.shadowColor = .black
        digits.shadow = glow
        frameView.addSubview(digits)
        frame.contentView = frameView

        // Shown under the mouse while a button is down; this one is recorded.
        click = Self.panel(NSRect(x: 0, y: 0, width: 36, height: 36), clickThrough: true)
        let disc = NSView(frame: NSRect(x: 0, y: 0, width: 36, height: 36))
        disc.wantsLayer = true
        disc.layer?.cornerRadius = 18
        disc.layer?.backgroundColor = NSColor(srgbRed: 1, green: 0xD0 / 255, blue: 0x20 / 255, alpha: 0.45).cgColor
        click.contentView = disc
        click.alphaValue = 0

        // Over the whole area, recorded too.
        scroll = Self.panel(rect, clickThrough: true)
        scrollMark = ScrollMarkView(frame: NSRect(origin: .zero, size: rect.size))
        scroll.contentView = scrollMark

        let stopButton = StopButton(title: Loc.s("Стоп", "Stop"), target: nil, action: nil)
        stopButton.bezelStyle = .rounded
        stopButton.image = NSImage(systemSymbolName: "stop.fill", accessibilityDescription: nil)
        stopButton.contentTintColor = Theme.danger
        stopButton.imagePosition = .imageLeading
        stopButton.sizeToFit()
        time.font = .monospacedDigitSystemFont(ofSize: 14, weight: .regular)
        time.textColor = Theme.textPrimary
        time.stringValue = "0:00 / 0:08"
        time.sizeToFit()
        let width = 30 + time.frame.width + 14 + stopButton.frame.width + 8
        let card = CardView(radius: 14)
        card.frame = NSRect(x: 8, y: 8, width: width, height: 38)
        time.setFrameOrigin(NSPoint(x: 30, y: (38 - time.frame.height) / 2))
        time.frame.size.width += 6
        stopButton.setFrameOrigin(NSPoint(x: width - stopButton.frame.width - 6, y: (38 - stopButton.frame.height) / 2))
        dot.wantsLayer = true
        dot.layer?.cornerRadius = 5
        dot.layer?.backgroundColor = NSColor.gray.cgColor
        [dot, time, stopButton].forEach(card.addSubview)
        let holder = NSView(frame: NSRect(x: 0, y: 0, width: width + 16, height: 54))
        holder.addSubview(card)

        // Under the area, right-aligned; above it if there is no room; inside as a last resort.
        let limits = screen.visibleFrame
        var y = outer.minY - holder.frame.height + 4
        if y < limits.minY { y = outer.maxY - 4 }
        if y + holder.frame.height > limits.maxY { y = max(rect.minY, limits.minY) }
        let x = max(limits.minX, min(rect.maxX - holder.frame.width + 8, limits.maxX - holder.frame.width))
        controls = Self.panel(NSRect(origin: NSPoint(x: x, y: y), size: holder.frame.size), clickThrough: false)
        controls.contentView = holder
        stopButton.onPress = { [weak self] in self?.stop() }
    }

    private static func panel(_ rect: NSRect, clickThrough: Bool) -> NSPanel {
        let panel = OverlayFreePanel(contentRect: rect, styleMask: [.borderless, .nonactivatingPanel], backing: .buffered, defer: false)
        panel.level = .screenSaver
        panel.collectionBehavior = [.canJoinAllSpaces, .fullScreenAuxiliary, .stationary, .ignoresCycle]
        panel.isOpaque = false
        panel.backgroundColor = .clear
        panel.hasShadow = false
        panel.ignoresMouseEvents = clickThrough
        panel.hidesOnDeactivate = false
        panel.isReleasedWhenClosed = false
        panel.animationBehavior = .none
        panel.appearance = NSAppearance(named: .aqua)
        return panel
    }

    func start() {
        zero = Date().addingTimeInterval(Self.countdown)
        [scroll, frame, click, controls].forEach { $0.orderFrontRegardless() }
        // Scrolling, unlike typing, can be seen in other apps without a permission.
        let note = { [weak self] (event: NSEvent) in
            let unit = event.hasPreciseScrollingDeltas ? 1 : ScrollMeter.line
            let dx = event.scrollingDeltaX * unit, dy = event.scrollingDeltaY * unit, time = event.timestamp
            MainActor.assumeIsolated {
                guard let self, self.scroll.frame.contains(NSEvent.mouseLocation) else { return }
                self.meter.add(dx: dx, dy: dy, at: time)
            }
        }
        monitors = [NSEvent.addGlobalMonitorForEvents(matching: .scrollWheel, handler: note),
                    NSEvent.addLocalMonitorForEvents(matching: .scrollWheel) { note($0); return $0 }].compactMap { $0 }
        let timer = Timer(timeInterval: 1 / 60, repeats: true) { [weak self] _ in MainActor.assumeIsolated { self?.tick() } }
        RunLoop.main.add(timer, forMode: .common)
        self.timer = timer
        tick()
        let hidden: Set<Int> = [frame.windowNumber, controls.windowNumber]
        Task {
            do { try await recorder.prepare(hiding: hidden) } catch { await fail(error) }
        }
    }

    /// Stops and saves; during the countdown it cancels without a file.
    func stop() {
        guard !finishing else { return }
        finishing = true
        time.stringValue = Loc.s("Зберігаю…", "Saving…")
        Task {
            guard recording else {
                await recorder.cancel()
                return end(nil, nil)
            }
            do { end(try await recorder.finish(), nil) } catch { end(nil, error) }
        }
    }

    private func fail(_ error: Error) async {
        guard !finishing else { return }
        finishing = true
        await recorder.cancel()
        end(nil, error)
    }

    private func end(_ url: URL?, _ error: Error?) {
        timer?.invalidate()
        monitors.forEach(NSEvent.removeMonitor)
        monitors = []
        [scroll, frame, click, controls].forEach { $0.close() }
        onFinish(url, seen, error)
        onFinish = { _, _, _ in }
    }

    private func tick() {
        guard !finishing else { return }
        showClick()
        scrollMark.show(meter, at: ProcessInfo.processInfo.systemUptime) // the clock of the events
        if !recording {
            let left = zero.timeIntervalSinceNow
            if left > 0 {
                let text = String(Int(left.rounded(.up)))
                if digits.stringValue != text {
                    digits.stringValue = text
                    digits.sizeToFit()
                    let box = frame.frame.size
                    digits.setFrameOrigin(NSPoint(x: (box.width - digits.frame.width) / 2, y: (box.height - digits.frame.height) / 2))
                }
                return
            }
            recording = true
            digits.isHidden = true
            dot.layer?.backgroundColor = Theme.danger.cgColor
            recorder.begin()
        }
        ticks += 1
        if ticks % 24 == 1 { noteActiveWindow() }
        do {
            let seconds = try recorder.progress()
            let text = String(format: "0:%02d / 0:%02d", Int(seconds), Int(Self.maxSeconds))
            if time.stringValue != text { time.stringValue = text }
            dot.alphaValue = seconds.truncatingRemainder(dividingBy: 1) < 0.6 ? 1 : 0.3
            if seconds >= Self.maxSeconds { stop() }
        } catch {
            Task { await fail(error) }
        }
    }

    /// Yellow disc while a button is down, and briefly after, so a quick click is seen too.
    private func showClick() {
        let mouse = NSEvent.mouseLocation
        if NSEvent.pressedMouseButtons & 3 != 0, !controls.frame.contains(mouse) { lastPress = Date() }
        let on = Date().timeIntervalSince(lastPress) < 0.25
        if on { click.setFrameOrigin(NSPoint(x: mouse.x - 18, y: mouse.y - 18)) }
        if (click.alphaValue > 0) != on { click.alphaValue = on ? 1 : 0 }
    }

    /// For the gallery search: windows that were active during the recording.
    private func noteActiveWindow() {
        let windows = WindowSnapshot.take(frontmost: NSWorkspace.shared.frontmostApplication)
        guard let active = windows.windows.first(where: { $0.id == windows.active }) else { return }
        let text = WindowInfo.describe(active.app, active.title)
        if !text.isEmpty, !seen.contains(text) { seen.append(text) }
    }
}

/// May also stand partly outside the screen.
private final class OverlayFreePanel: NSPanel {
    override func constrainFrameRect(_ frameRect: NSRect, to screen: NSScreen?) -> NSRect { frameRect }
}

/// Works with the first click, without taking focus from the recorded app.
private final class StopButton: NSButton {
    var onPress: () -> Void = {} { didSet { target = self; action = #selector(press) } }
    @objc private func press() { onPress() }
    override func acceptsFirstMouse(for event: NSEvent?) -> Bool { true }
}
