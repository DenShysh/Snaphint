import AppKit

enum Tool { case rectangle, arrow, text, blur }

/// Chosen tool and its options, remembered until Snaphint quits.
@MainActor
final class ToolChoice {
    static let shared = ToolChoice()
    var tool = Tool.rectangle { didSet { changed() } }
    var color = Theme.danger { didSet { changed() } }
    var oval = false { didSet { changed() } }
    var line = false { didSet { changed() } }
    var brush = false { didSet { changed() } }
    var textSize: CGFloat = 16 { didSet { changed() } }
    var onChange: [() -> Void] = []
    private func changed() { onChange.forEach { $0() } }
}

/// The marks over the screenshot, and all the drawing with the mouse. Its bounds are image points
/// (see Mark) however much the view itself is scaled down.
@MainActor
final class CanvasView: NSView, NSTextViewDelegate {
    private static let minDrag: CGFloat = 3, minArrow: CGFloat = 6, clickSlop: CGFloat = 6

    private enum Drag {
        case shape(from: CGPoint)
        case brush([CGPoint])
        case move(index: Int, from: CGPoint, offset: CGVector, before: [Mark], moved: Bool)
    }

    let renderer: MarkRenderer
    private let choice: ToolChoice
    private var lastColor: NSColor, lastSize: CGFloat
    private(set) var marks: [Mark] = [] { didSet { needsDisplay = true } }
    private(set) var changed = false
    var onHistory: () -> Void = {}
    var onKey: (NSEvent) -> Bool = { _ in false }

    private var undoStack: [[Mark]] = [], redoStack: [[Mark]] = []
    private var preview: Mark? { didSet { needsDisplay = true } }
    private var drag: Drag?
    private var brushAt: CGPoint? { didSet { needsDisplay = true } }

    private(set) var field: BubbleTextView?
    private var editIndex: Int?
    private var editIsNew = false
    private var editBefore: [Mark] = []

    var canUndo: Bool { !undoStack.isEmpty }
    var canRedo: Bool { !redoStack.isEmpty }

    init(renderer: MarkRenderer, choice: ToolChoice) {
        self.renderer = renderer
        self.choice = choice
        (lastColor, lastSize) = (choice.color, choice.textSize)
        super.init(frame: CGRect(origin: .zero, size: renderer.size))
        wantsLayer = true
        addTrackingArea(NSTrackingArea(rect: .zero, options: [.activeInKeyWindow, .inVisibleRect, .mouseMoved, .mouseEnteredAndExited], owner: self))
    }

    required init?(coder: NSCoder) { fatalError("not used") }

    override var isFlipped: Bool { true }
    override var acceptsFirstResponder: Bool { true }
    override func resetCursorRects() { addCursorRect(bounds, cursor: .crosshair) }

    /// Shows the canvas at this frame, scaled to fit it.
    func place(_ frame: CGRect) {
        self.frame = frame
        setBoundsSize(renderer.size)
        needsDisplay = true
    }

    override func draw(_ dirtyRect: NSRect) {
        guard let c = NSGraphicsContext.current?.cgContext else { return }
        renderer.draw(marks + (preview.map { [$0] } ?? []), in: c, editing: editIndex)
        if let p = brushAt {
            // Dark and light ring together, so the brush shows on any background.
            let r = Mark.brushDiameter / 2
            c.setLineWidth(1)
            c.setStrokeColor(CGColor(gray: 0, alpha: 0.7))
            c.strokeEllipse(in: CGRect(x: p.x - r, y: p.y - r, width: 2 * r, height: 2 * r))
            c.setStrokeColor(CGColor(gray: 1, alpha: 0.9))
            c.strokeEllipse(in: CGRect(x: p.x - r + 1, y: p.y - r + 1, width: 2 * r - 2, height: 2 * r - 2))
        }
    }

    // MARK: Mouse

    private func point(_ event: NSEvent) -> CGPoint { clamp(convert(event.locationInWindow, from: nil)) }

    private func clamp(_ p: CGPoint) -> CGPoint {
        CGPoint(x: min(max(p.x, 0), renderer.size.width), y: min(max(p.y, 0), renderer.size.height))
    }

    private var brushActive: Bool { choice.tool == .blur && choice.brush }

    override func mouseDown(with event: NSEvent) { press(point(event), clicks: event.clickCount) }
    override func mouseDragged(with event: NSEvent) { move(point(event), shift: event.modifierFlags.contains(.shift)) }
    override func mouseUp(with event: NSEvent) { release(point(event), shift: event.modifierFlags.contains(.shift)) }
    override func mouseMoved(with event: NSEvent) { brushAt = brushActive ? point(event) : nil }
    override func mouseExited(with event: NSEvent) { if drag == nil { brushAt = nil } }

    /// Top-most bubble whose body contains the point.
    private func bubble(at p: CGPoint) -> (Int, Bubble)? {
        for (i, mark) in marks.enumerated().reversed() {
            if case .text(let b) = mark, b.body.contains(p) { return (i, b) }
        }
        return nil
    }

    func press(_ p: CGPoint, clicks: Int = 1) {
        // A click outside the bubble being typed into only finishes the typing.
        if editIndex != nil { return commitText() }
        window?.makeFirstResponder(self)
        let hit = bubble(at: p)
        if clicks == 2, let hit {
            cancelDrag()
            return beginText(hit.0, isNew: false, before: marks)
        }
        if choice.tool == .text, let (index, b) = hit {
            // Drags the body; the tail keeps pointing where it did.
            drag = .move(index: index, from: p, offset: CGVector(dx: p.x - b.position.x, dy: p.y - b.position.y), before: marks, moved: false)
        } else if brushActive {
            drag = .brush([p])
            preview = .brush([p])
        } else {
            drag = .shape(from: p)
        }
    }

    func move(_ p: CGPoint, shift: Bool = false) {
        if brushActive { brushAt = p }
        switch drag {
        case .shape(let from):
            preview = shape(from, p, shift: shift)
        case .brush(var points):
            guard let last = points.last, hypot(p.x - last.x, p.y - last.y) >= 1 else { return }
            points.append(p)
            drag = .brush(points)
            preview = .brush(points)
        case .move(let index, let from, let offset, let before, let moved):
            guard moved || hypot(p.x - from.x, p.y - from.y) >= Self.minDrag, case .text(var b) = marks[index] else { return }
            b.position = CGPoint(x: p.x - offset.dx, y: p.y - offset.dy)
            marks[index] = .text(b)
            drag = .move(index: index, from: from, offset: offset, before: before, moved: true)
        case nil: break
        }
    }

    func release(_ p: CGPoint, shift: Bool = false) {
        let finished = drag
        drag = nil
        preview = nil
        switch finished {
        case .shape(let from) where choice.tool == .text:
            placeBubble(tip: from, release: p)
        case .shape(let from):
            if let mark = shape(from, p, shift: shift) { add(mark) }
        case .brush(let points):
            add(.brush(points + (points.last == p ? [] : [p])))
        case .move(_, _, _, let before, let moved):
            if moved { record(before) }
        case nil: break
        }
    }

    private func cancelDrag() {
        if case .move(_, _, _, let before, _) = drag { marks = before }
        drag = nil
        preview = nil
    }

    /// The mark for a drag, or nil when the drag is too small.
    private func shape(_ a: CGPoint, _ end: CGPoint, shift: Bool) -> Mark? {
        var b = end
        let d = CGVector(dx: b.x - a.x, dy: b.y - a.y), length = hypot(d.dx, d.dy)
        switch choice.tool {
        case .arrow:
            guard length >= Self.minArrow else { return nil }
            if shift {
                let angle = (atan2(d.dy, d.dx) / (.pi / 4)).rounded() * (.pi / 4)
                b = CGPoint(x: a.x + cos(angle) * length, y: a.y + sin(angle) * length)
            }
            return choice.line ? .line(a, b, choice.color) : .arrow(a, b, choice.color)
        case .rectangle:
            if shift {
                // The largest square that still fits in the image in this direction.
                let room = min(d.dx < 0 ? a.x : renderer.size.width - a.x, d.dy < 0 ? a.y : renderer.size.height - a.y)
                let side = min(max(abs(d.dx), abs(d.dy)), room)
                b = CGPoint(x: a.x + (d.dx < 0 ? -side : side), y: a.y + (d.dy < 0 ? -side : side))
            }
            guard let r = box(a, b) else { return nil }
            return choice.oval ? .oval(r, choice.color) : .rect(r, choice.color)
        case .blur:
            return box(a, b).map { .blur($0) }
        case .text:
            return length < Self.clickSlop ? nil : .text(Bubble(tip: a, position: b, fontSize: choice.textSize, color: choice.color))
        }
    }

    private func box(_ a: CGPoint, _ b: CGPoint) -> CGRect? {
        let r = CGRect(x: min(a.x, b.x), y: min(a.y, b.y), width: abs(a.x - b.x), height: abs(a.y - b.y))
        return r.width < Self.minDrag || r.height < Self.minDrag ? nil : r
    }

    // MARK: Text bubbles

    /// Press = where the tail points, release = top left corner. A plain click puts the bubble up and to the right.
    private func placeBubble(tip: CGPoint, release p: CGPoint) {
        var b = Bubble(tip: tip, position: p, fontSize: choice.textSize, color: choice.color)
        if hypot(p.x - tip.x, p.y - tip.y) < Self.clickSlop {
            b.position = CGPoint(x: tip.x + 40, y: tip.y - 40 - b.body.height)
            if b.position.y < 0 { b.position.y = tip.y + 40 }
        }
        let before = marks
        marks.append(.text(b))
        beginText(marks.count - 1, isNew: true, before: before)
    }

    private func beginText(_ index: Int, isNew: Bool, before: [Mark]) {
        guard case .text(let b) = marks[index] else { return }
        editIndex = index
        editIsNew = isNew
        editBefore = before
        let field = BubbleTextView(frame: .zero)
        field.delegate = self
        field.onDone = { [weak self] in self?.commitText() }
        field.string = b.text
        self.field = field
        styleField(b)
        addSubview(field)
        window?.makeFirstResponder(field)
        field.setSelectedRange(NSRange(location: field.string.utf16.count, length: 0))
        needsDisplay = true
    }

    /// The field sits exactly where the bubble draws its text.
    private func styleField(_ b: Bubble) {
        guard let field else { return }
        field.textContainer?.size = CGSize(width: b.maxTextWidth, height: .greatestFiniteMagnitude)
        let attributes = Bubble.attributes(b.fontSize)
        field.typingAttributes = attributes
        field.font = attributes[.font] as? NSFont
        field.textColor = attributes[.foregroundColor] as? NSColor
        let body = b.body
        field.frame = CGRect(x: body.minX + Bubble.padX, y: body.minY + Bubble.padY,
                             width: body.width - 2 * Bubble.padX + 2, height: body.height - 2 * Bubble.padY)
    }

    private func updateEdited(_ change: (inout Bubble) -> Void) {
        guard let editIndex, case .text(var b) = marks[editIndex] else { return }
        change(&b)
        marks[editIndex] = .text(b)
        styleField(b)
    }

    func textDidChange(_ notification: Notification) {
        guard let field else { return }
        updateEdited { $0.text = field.string }
    }

    func undoManager(for view: NSTextView) -> UndoManager? { (view as? BubbleTextView)?.history }

    /// The bubble being typed into takes a new colour or size right away.
    func choiceChanged() {
        // Only what was just picked: a new size must not repaint an old bubble in the current colour.
        let (color, size) = (choice.color != lastColor, choice.textSize != lastSize)
        (lastColor, lastSize) = (choice.color, choice.textSize)
        if color || size {
            updateEdited {
                if color { $0.color = choice.color }
                if size { $0.fontSize = choice.textSize }
            }
        }
        if !brushActive { brushAt = nil }
    }

    /// Finishes typing. An empty bubble is removed; anything else becomes one undo step.
    func commitText() {
        guard let index = editIndex, case .text(var b) = marks[index] else { return }
        editIndex = nil
        field?.removeFromSuperview()
        field = nil
        while let last = b.text.last, last.isWhitespace { b.text.removeLast() }
        if b.text.isEmpty {
            marks.remove(at: index)
            if !editIsNew { record(editBefore) }
        } else {
            marks[index] = .text(b)
            var same = false
            if !editIsNew, case .text(let old) = editBefore[index] {
                same = old.text == b.text && old.fontSize == b.fontSize && old.color == b.color
            }
            if !same { record(editBefore) }
        }
        window?.makeFirstResponder(self)
    }

    // MARK: Undo

    private func add(_ mark: Mark) {
        let before = marks
        marks.append(mark)
        record(before)
    }

    private func record(_ before: [Mark]) {
        undoStack.append(before)
        redoStack = []
        changed = true
        onHistory()
    }

    func markSaved() { changed = false }

    @objc func undo(_ sender: Any?) {
        if let field { return field.history.undo() }
        cancelDrag()
        guard let state = undoStack.popLast() else { return }
        redoStack.append(marks)
        marks = state
        changed = true
        onHistory()
    }

    @objc func redo(_ sender: Any?) {
        if let field { return field.history.redo() }
        guard let state = redoStack.popLast() else { return }
        undoStack.append(marks)
        marks = state
        changed = true
        onHistory()
    }

    // MARK: Keys

    override func keyDown(with event: NSEvent) {
        if event.keyCode == 53, drag != nil { return cancelDrag() }
        if drag == nil, onKey(event) { return }
        super.keyDown(with: event)
    }
}

/// Text field of a bubble: Return is a new line, Esc or ⌘Return finishes.
final class BubbleTextView: NSTextView {
    var onDone: () -> Void = {}
    let history = UndoManager()

    override convenience init(frame: NSRect) {
        let container = NSTextContainer(size: CGSize(width: 320, height: CGFloat.greatestFiniteMagnitude))
        let layout = NSLayoutManager()
        let storage = NSTextStorage()
        storage.addLayoutManager(layout)
        layout.addTextContainer(container)
        self.init(frame: frame, textContainer: container)
        Self.keep(storage, for: self)
        container.lineFragmentPadding = 0
        container.widthTracksTextView = false
        textContainerInset = .zero
        isVerticallyResizable = false
        isHorizontallyResizable = false
        drawsBackground = false
        isRichText = false
        allowsUndo = true
        insertionPointColor = Theme.textPrimary
        // Typed text goes into a bug report as is.
        isAutomaticQuoteSubstitutionEnabled = false
        isAutomaticDashSubstitutionEnabled = false
        isAutomaticTextReplacementEnabled = false
        isAutomaticSpellingCorrectionEnabled = false
    }

    // The text storage owns the layout manager, and nothing else owns the storage.
    private var storageOwner: NSTextStorage?
    private static func keep(_ storage: NSTextStorage, for view: BubbleTextView) { view.storageOwner = storage }

    override func cancelOperation(_ sender: Any?) { onDone() }

    override func performKeyEquivalent(with event: NSEvent) -> Bool {
        if event.modifierFlags.contains(.command), event.keyCode == 36 || event.keyCode == 76 {
            onDone()
            return true
        }
        return super.performKeyEquivalent(with: event)
    }
}
