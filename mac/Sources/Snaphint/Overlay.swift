import AppKit

struct Selection {
    let image: CGImage
    let screen: NSScreen // where the selection was finished
    let scale: CGFloat   // pixels per point of the image
    let video: Bool
    let area: CGRect // global points, origin at the top left of the main display
}

/// Borderless panel over one whole display, menu bar included.
final class OverlayPanel: NSPanel {
    init(screen: NSScreen) {
        super.init(contentRect: screen.frame, styleMask: [.borderless, .nonactivatingPanel], backing: .buffered, defer: false)
        level = .screenSaver
        collectionBehavior = [.canJoinAllSpaces, .fullScreenAuxiliary, .stationary, .ignoresCycle]
        backgroundColor = .black
        hasShadow = false
        hidesOnDeactivate = false
        isReleasedWhenClosed = false
        animationBehavior = .none
        appearance = NSAppearance(named: .aqua)
        setFrame(screen.frame, display: false)
    }

    override var canBecomeKey: Bool { true }
    override func constrainFrameRect(_ frameRect: NSRect, to screen: NSScreen?) -> NSRect { frameRect }
}

/// Shows the frozen displays and waits for the user to pick an area, on one of them or across several.
@MainActor
final class OverlayController {
    private var panels: [OverlayPanel] = []
    private var views: [OverlayView] = []
    private var continuation: CheckedContinuation<Selection?, Never>?

    /// The chosen area, or nil when cancelled.
    func run(_ shots: [DisplayShot]) async -> Selection? {
        let desk = shots.reduce(NSRect.null) { $0.union($1.screen.frame) }
        let top = NSScreen.screens[0].frame.maxY // the main display is where macOS counts from
        for shot in shots {
            let panel = OverlayPanel(screen: shot.screen)
            let view = OverlayView(frame: NSRect(origin: .zero, size: shot.screen.frame.size), image: shot.image)
            let origin = shot.screen.frame.origin
            func global(_ r: NSRect) -> NSRect { r.offsetBy(dx: origin.x, dy: origin.y) }
            view.limits = desk.offsetBy(dx: -origin.x, dy: -origin.y)
            view.measure = { Self.crop(global($0), shots).size }
            view.spans = { Self.crop(global($0), shots).spans }
            view.crop = { Self.crop(global($0), shots).image() }
            view.onChange = { [weak self, weak view] in
                guard let self, let view else { return }
                share(view, from: origin, shots)
            }
            view.onFinish = { [weak self, weak view] image, video in
                guard let self, let image, let r = view?.confirmed else { self?.finish(nil); return }
                let screen = shots[home].screen, crop = Self.crop(global(r), shots)
                let area = crop.spans ? global(r) : global(r).intersection(screen.frame)
                finish(Selection(image: image, screen: screen, scale: crop.scale, video: video,
                                 area: CGRect(x: area.minX, y: top - area.maxY, width: area.width, height: area.height)))
            }
            panel.contentView = view
            panels.append(panel)
            views.append(view)
        }
        // Active app: otherwise macOS ignores our crosshair cursor.
        NSApp.activate(ignoringOtherApps: true)
        panels.forEach { $0.orderFrontRegardless() }
        let mouse = NSEvent.mouseLocation
        let current = panels.first { $0.frame.contains(mouse) } ?? panels[0]
        current.makeKeyAndOrderFront(nil)
        current.makeFirstResponder(current.contentView)

        let result = await withCheckedContinuation { continuation = $0 }

        panels.forEach { $0.close() }
        panels = []
        views = []
        return result
    }

    /// The display with the size and the buttons.
    private var home = 0

    /// Where the drag ended, if the selection is there; otherwise the display with a part of it closest to that point.
    static func home(_ point: NSPoint, _ selection: NSRect?, _ frames: [NSRect]) -> Int {
        func far(_ f: NSRect) -> CGFloat { hypot(max(f.minX - point.x, 0, point.x - f.maxX), max(f.minY - point.y, 0, point.y - f.maxY)) }
        func share(_ f: NSRect) -> CGFloat { selection.map { let r = f.intersection($0); return r.width * r.height } ?? 0 }
        let covered = frames.indices.filter { share(frames[$0]) > 0 }
        return (covered.isEmpty ? Array(frames.indices) : covered).min {
            (far(frames[$0]), -share(frames[$0])) < (far(frames[$1]), -share(frames[$1]))
        } ?? 0
    }

    /// One selection across all displays: the others show their part of it.
    private func share(_ source: OverlayView, from origin: NSPoint, _ shots: [DisplayShot]) {
        home = Self.home(NSPoint(x: source.end.x + origin.x, y: source.end.y + origin.y),
                         source.selection?.offsetBy(dx: origin.x, dy: origin.y), shots.map(\.screen.frame))
        for (index, (view, shot)) in zip(views, shots).enumerated() {
            let other = shot.screen.frame.origin
            view.mirror(source, dx: origin.x - other.x, dy: origin.y - other.y, controls: index == home)
        }
    }

    private struct Crop {
        let size: CGSize
        let scale: CGFloat
        let spans: Bool // more than one display
        let image: () -> CGImage?
    }

    /// On one display its own pixels, untouched; across displays one stitched picture as sharp as the sharpest of them.
    private static func crop(_ area: NSRect, _ shots: [DisplayShot]) -> Crop {
        let shown = shots.filter { let r = $0.screen.frame.intersection(area); return r.width > 0 && r.height > 0 }
        if shown.count == 1, let shot = shown.first {
            let frame = shot.screen.frame
            let r = OverlayView.pixels(area.intersection(frame).offsetBy(dx: -frame.minX, dy: -frame.minY), of: shot.image, in: frame.size)
            return Crop(size: r.size, scale: shot.screen.backingScaleFactor, spans: false) { shot.image.cropping(to: r) }
        }
        let scale = shown.map(\.screen.backingScaleFactor).max() ?? 1
        return Crop(size: Stitch.pixels(area, scale: scale), scale: scale, spans: true) { Stitch.image(shown.map { ($0.image, $0.screen.frame) }, area: area, scale: scale) }
    }

    private func finish(_ result: Selection?) {
        continuation?.resume(returning: result)
        continuation = nil
    }
}

/// One frozen display: drag out an area, then confirm it on the small toolbar.
/// Coordinates are AppKit's (origin at the bottom left).
final class OverlayView: NSView {
    static let minSelection: CGFloat = 3 // points; smaller drags count as a click
    static let gap: CGFloat = 8
    static let handle: CGFloat = 5 // radius of the corner handles

    /// After every change the user makes to the selection here.
    var onChange: () -> Void = {}
    /// How far the selection may reach; other displays lie outside the bounds.
    lazy var limits: NSRect = bounds
    /// Whether a selection covers several displays: a video can't.
    var spans: (NSRect) -> Bool = { _ in false }
    /// Size in pixels and picture of a selection.
    lazy var measure: (NSRect) -> CGSize = { [unowned self] in pixels($0).size }
    lazy var crop: (NSRect) -> CGImage? = { [unowned self] in image.cropping(to: pixels($0)) }
    /// The cropped picture (nil = cancelled), and whether to record a video of the area instead.
    var onFinish: (CGImage?, Bool) -> Void = { _, _ in }

    private let image: CGImage
    private let canvas = PassthroughView()
    private let veil = CAShapeLayer()
    private let border = CAShapeLayer()
    private let handles = CAShapeLayer()
    private let badge = ChipView(fontSize: 12, padding: NSSize(width: 8, height: 3), radius: 9)
    private let hint = ChipView(fontSize: 13, padding: NSSize(width: 14, height: 6), radius: 14)
    let toolbar = ToolbarView()

    private var start: NSPoint?
    private(set) var end = NSPoint.zero
    private var dragging = false, controls = true
    /// Dragging a corner of a finished selection, and how far from the exact corner it was grabbed.
    private(set) var resizing = false
    private var grab = CGVector.zero
    private(set) var selection: NSRect?
    /// Last finished selection; a plain click brings it back.
    private(set) var confirmed: NSRect?

    private static var videoTip: String {
        let limit = Int(RecordingSession.maxSeconds)
        return Loc.s("Відео до \(limit) с (R)", "Video up to \(limit) s (R)")
    }

    init(frame: NSRect, image: CGImage) {
        self.image = image
        super.init(frame: frame)
        wantsLayer = true

        canvas.frame = bounds
        canvas.wantsLayer = true
        let frozen = CALayer()
        frozen.frame = bounds
        frozen.contents = image
        frozen.contentsGravity = .resize
        frozen.magnificationFilter = .nearest
        veil.frame = bounds
        veil.fillRule = .evenOdd
        veil.fillColor = Theme.veil.cgColor
        border.frame = bounds
        border.fillColor = nil
        border.strokeColor = Theme.accent.cgColor
        border.lineWidth = 1
        handles.frame = bounds
        handles.fillColor = .white
        handles.strokeColor = Theme.accent.cgColor
        handles.lineWidth = 2
        [frozen, veil, border, handles].forEach { canvas.layer?.addSublayer($0) }
        addSubview(canvas)

        hint.text = Loc.s("Виділіть область мишкою. Esc або права кнопка: скасувати.",
                          "Drag to select an area. Esc or right click: cancel.")
        toolbar.add("camera", Loc.s("Знімок (Enter)", "Screenshot (Enter)")) { [weak self] in self?.take() }
        toolbar.add("video", Self.videoTip) { [weak self] in self?.take(video: true) }
        toolbar.add("arrow.counterclockwise", Loc.s("Виділити заново", "Select again")) { [weak self] in self?.reset() }
        toolbar.add("xmark", Loc.s("Скасувати (Esc)", "Cancel (Esc)"), danger: true) { [weak self] in self?.onFinish(nil, false) }
        [badge, toolbar, hint].forEach(addSubview)
        addTrackingArea(NSTrackingArea(rect: .zero, options: [.activeAlways, .inVisibleRect, .cursorUpdate, .mouseMoved], owner: self))
        update()
    }

    required init?(coder: NSCoder) { fatalError("not used") }

    override var acceptsFirstResponder: Bool { true }
    override func acceptsFirstMouse(for event: NSEvent?) -> Bool { true }

    // MARK: Mouse and keys

    override func cursorUpdate(with event: NSEvent) { setCursor(event) }
    override func mouseMoved(with event: NSEvent) { setCursor(event) }

    private func setCursor(_ event: NSEvent) {
        let point = convert(event.locationInWindow, from: nil)
        if !toolbar.isHidden, toolbar.frame.contains(point) { return NSCursor.arrow.set() }
        guard let corner = corner(at: point), let r = confirmed else { return NSCursor.crosshair.set() }
        Self.resizeCursor(left: corner.x == r.minX, bottom: corner.y == r.minY).set()
    }

    private static func resizeCursor(left: Bool, bottom: Bool) -> NSCursor {
        guard #available(macOS 15, *) else { return .crosshair }
        return .frameResize(position: bottom ? (left ? .bottomLeft : .bottomRight) : (left ? .topLeft : .topRight), directions: .all)
    }

    override func mouseDown(with event: NSEvent) {
        window?.makeKey()
        window?.makeFirstResponder(self)
        let point = convert(event.locationInWindow, from: nil)
        if event.clickCount == 2, let confirmed, confirmed.contains(point) { return take() }
        beginDrag(at: point)
    }

    override func mouseDragged(with event: NSEvent) {
        drag(to: convert(event.locationInWindow, from: nil))
        if resizing, let start { Self.resizeCursor(left: end.x < start.x, bottom: end.y < start.y).set() }
    }
    override func mouseUp(with event: NSEvent) { endDrag() }
    override func rightMouseUp(with event: NSEvent) { onFinish(nil, false) }

    override func keyDown(with event: NSEvent) {
        switch event.keyCode {
        case 53: onFinish(nil, false) // Esc
        case 36, 76: take()    // Return, keypad Enter
        case 15: take(video: true) // R
        default: break         // no beep
        }
    }

    // MARK: Selection

    private static func corners(_ r: NSRect) -> [NSPoint] {
        [NSPoint(x: r.minX, y: r.minY), NSPoint(x: r.maxX, y: r.minY), NSPoint(x: r.minX, y: r.maxY), NSPoint(x: r.maxX, y: r.maxY)]
    }

    /// The corner of the finished selection under the mouse. In a small selection the handles leave room between them.
    private func corner(at point: NSPoint) -> NSPoint? {
        guard let r = confirmed else { return nil }
        func far(_ p: NSPoint) -> CGFloat { hypot(p.x - point.x, p.y - point.y) }
        let reach = max(Self.handle, min(12, min(r.width, r.height) / 3))
        return Self.corners(r).filter { far($0) <= reach }.min { far($0) < far($1) }
    }

    func beginDrag(at point: NSPoint) {
        if let corner = corner(at: point), let r = confirmed {
            // The opposite corner stays where it is.
            start = NSPoint(x: corner.x == r.minX ? r.maxX : r.minX, y: corner.y == r.minY ? r.maxY : r.minY)
            end = corner
            grab = CGVector(dx: corner.x - point.x, dy: corner.y - point.y)
            resizing = true
            selection = r
            return changed()
        }
        grab = .zero
        start = point
        end = point
        selection = NSRect(origin: point, size: .zero)
        changed()
    }

    func drag(to point: NSPoint) {
        guard let start else { return }
        let p = NSPoint(x: min(max(point.x + grab.dx, limits.minX), limits.maxX), y: min(max(point.y + grab.dy, limits.minY), limits.maxY))
        end = p
        selection = NSRect(x: min(start.x, p.x), y: min(start.y, p.y), width: abs(p.x - start.x), height: abs(p.y - start.y))
        changed()
    }

    func endDrag() {
        guard start != nil else { return }
        start = nil
        resizing = false
        if let s = selection, s.width >= Self.minSelection, s.height >= Self.minSelection { confirmed = s }
        selection = confirmed
        changed()
    }

    func reset() {
        start = nil
        resizing = false
        selection = nil
        confirmed = nil
        changed()
    }

    private func changed() {
        dragging = start != nil
        update()
        onChange()
    }

    /// Shows the selection made on another display (or this one), moved into this view's coordinates.
    func mirror(_ source: OverlayView, dx: CGFloat, dy: CGFloat, controls: Bool) {
        if source !== self {
            start = nil
            selection = source.selection?.offsetBy(dx: dx, dy: dy)
            confirmed = source.confirmed?.offsetBy(dx: dx, dy: dy)
            dragging = source.dragging
            resizing = source.resizing
        }
        self.controls = controls
        update()
    }

    func take(video: Bool = false) {
        guard !dragging, let confirmed, !(video && spans(confirmed)), let picture = crop(confirmed) else { return }
        onFinish(picture, video)
    }

    /// A rectangle in view points to image pixels (origin at the top left).
    func pixels(_ r: NSRect) -> CGRect { Self.pixels(r, of: image, in: bounds.size) }

    static func pixels(_ r: NSRect, of image: CGImage, in bounds: CGSize) -> CGRect {
        let sx = CGFloat(image.width) / bounds.width, sy = CGFloat(image.height) / bounds.height
        let left = min((r.minX * sx).rounded(), CGFloat(image.width - 1))
        let top = min(((bounds.height - r.maxY) * sy).rounded(), CGFloat(image.height - 1))
        let right = max((r.maxX * sx).rounded(), left + 1)
        let bottom = max(((bounds.height - r.minY) * sy).rounded(), top + 1)
        return CGRect(x: left, y: top, width: right - left, height: bottom - top)
    }

    private func update() {
        CATransaction.begin()
        CATransaction.setDisableActions(true)
        defer { CATransaction.commit() }

        let visible = selection.flatMap { $0.width >= 1 && $0.height >= 1 ? $0 : nil }
        let path = CGMutablePath()
        path.addRect(bounds)
        if let visible { path.addRect(visible) }
        veil.path = path
        border.path = visible.map { CGPath(rect: $0.insetBy(dx: -0.5, dy: -0.5), transform: nil) }

        let dots = CGMutablePath(), radius = Self.handle
        if let visible, resizing || !dragging {
            for p in Self.corners(visible) { dots.addEllipse(in: NSRect(x: p.x - radius, y: p.y - radius, width: radius * 2, height: radius * 2)) }
        }
        handles.path = dots

        hint.isHidden = selection != nil
        hint.setFrameOrigin(NSPoint(x: ((bounds.width - hint.frame.width) / 2).rounded(), y: bounds.height - 48 - hint.frame.height))

        // Size and buttons are shown once, on the display where the mouse is, next to the part that is there.
        let part = visible.map { $0.intersection(bounds) }.flatMap { $0.isEmpty ? nil : $0 }
        badge.isHidden = part == nil || !controls
        if let whole = visible, let visible = part {
            let px = measure(whole)
            badge.text = "\(Int(px.width)) × \(Int(px.height))"
            let above = visible.maxY + 4
            let y = above + badge.frame.height > bounds.height ? visible.maxY - 4 - badge.frame.height : above
            badge.setFrameOrigin(NSPoint(x: min(visible.minX, bounds.width - badge.frame.width), y: y))
        }

        let area = confirmed.map { $0.intersection(bounds) }.flatMap { $0.isEmpty ? nil : $0 }
        toolbar.isHidden = dragging || area == nil || !controls
        if let confirmed {
            let one = !spans(confirmed), button = toolbar.buttons[1]
            button.isEnabled = one
            button.toolTip = one ? Self.videoTip : Loc.s("Відео записується лише в межах одного монітора", "Video works within one monitor only")
        }
        if let area {
            // Under the selection; above it if there is no room; inside its bottom edge as a last resort.
            let size = toolbar.frame.size
            var y = area.minY - Self.gap - size.height
            if y < 0 {
                y = area.maxY + Self.gap
                // Leave room for the size badge above the selection.
                if !badge.isHidden { y = max(y, badge.frame.maxY + 4) }
                if y + size.height > bounds.height { y = area.minY + Self.gap }
            }
            toolbar.setFrameOrigin(NSPoint(x: max(0, min(area.minX, bounds.width - size.width)), y: y))
        }
    }
}
