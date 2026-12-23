import AppKit

/// Tools, options and colours in a small panel outside the editor's edge, so they never cover the screenshot.
/// It never takes focus, so shortcuts and typing keep working.
@MainActor
final class Palette {
    static let shadow: CGFloat = 12, card: CGFloat = 50, gap: CGFloat = 6, height: CGFloat = 274
    static let width = 2 * card + gap

    let panel: NSPanel
    let root = FlippedView(frame: NSRect(x: 0, y: 0, width: width + 2 * shadow, height: height + 2 * shadow))
    private let choice: ToolChoice
    private let tools = CardView(), options = CardView(), colors = CardView()
    private var toolButtons: [(Tool, IconButton)] = []
    private var swatches: [SwatchButton] = []
    private var colorButton: SwatchButton!
    private var undoButton: IconButton!, redoButton: IconButton!
    private var optionsLeft = true

    static let palette: [(NSColor, String, String)] = [
        (Theme.danger, "Червоний", "Red"),
        (NSColor(srgbRed: 1, green: 0xB8 / 255, blue: 0, alpha: 1), "Жовтий", "Yellow"),
        (NSColor(srgbRed: 0x22 / 255, green: 0xA3 / 255, blue: 0x5A / 255, alpha: 1), "Зелений", "Green"),
        (Theme.accent, "Синій", "Blue"),
        (NSColor(srgbRed: 0x8E / 255, green: 0x44 / 255, blue: 0xEC / 255, alpha: 1), "Фіолетовий", "Purple"),
        (NSColor(srgbRed: 0x1F / 255, green: 0x1F / 255, blue: 0x1F / 255, alpha: 1), "Чорний", "Black"),
    ]

    init(choice: ToolChoice, undo: @escaping () -> Void, redo: @escaping () -> Void) {
        self.choice = choice
        panel = NSPanel(contentRect: root.frame, styleMask: [.borderless, .nonactivatingPanel], backing: .buffered, defer: false)
        panel.isOpaque = false
        panel.backgroundColor = .clear
        panel.hasShadow = false
        panel.hidesOnDeactivate = false
        panel.isReleasedWhenClosed = false
        panel.animationBehavior = .none
        panel.collectionBehavior = [.moveToActiveSpace, .fullScreenAuxiliary, .ignoresCycle]
        panel.appearance = NSAppearance(named: .aqua)
        panel.contentView = root

        let names: [(Tool, String)] = [
            (.rectangle, Loc.s("Прямокутник (R)", "Rectangle (R)")), (.arrow, Loc.s("Стрілка (A)", "Arrow (A)")),
            (.text, Loc.s("Текст (T)", "Text (T)")), (.blur, Loc.s("Розмиття (B)", "Blur (B)")),
        ]
        for (i, (tool, tip)) in names.enumerated() {
            let button = IconButton(.symbol("rectangle"), tip: tip, size: NSSize(width: 40, height: 40), pointSize: 17) { choice.tool = tool }
            button.setFrameOrigin(NSPoint(x: 5, y: Self.toolTop(i)))
            tools.addSubview(button)
            toolButtons.append((tool, button))
        }
        tools.addSeparator(NSRect(x: 9, y: 186, width: 32, height: 1))
        colorButton = SwatchButton(color: choice.color, tip: Loc.s("Колір", "Colour"), size: NSSize(width: 40, height: 34)) { [weak self] in
            guard let self else { return }
            colors.isHidden.toggle()
        }
        colorButton.setFrameOrigin(NSPoint(x: 5, y: 192))
        tools.addSubview(colorButton)
        tools.addSeparator(NSRect(x: 9, y: 231, width: 32, height: 1))
        let half = NSSize(width: 20, height: 32)
        undoButton = IconButton(.symbol("arrow.uturn.backward"), tip: Loc.s("Скасувати (⌘Z)", "Undo (⌘Z)"), size: half, pointSize: 12, action: undo)
        redoButton = IconButton(.symbol("arrow.uturn.forward"), tip: Loc.s("Повернути (⇧⌘Z)", "Redo (⇧⌘Z)"), size: half, pointSize: 12, action: redo)
        undoButton.setFrameOrigin(NSPoint(x: 5, y: 237))
        redoButton.setFrameOrigin(NSPoint(x: 25, y: 237))
        tools.addSubview(undoButton)
        tools.addSubview(redoButton)

        for (i, (color, uk, en)) in Self.palette.enumerated() {
            let swatch = SwatchButton(color: color, tip: Loc.s(uk, en)) { [weak self] in
                choice.color = color
                self?.colors.isHidden = true
            }
            swatch.setFrameOrigin(NSPoint(x: 5 + CGFloat(i % 2) * 20, y: 7 + CGFloat(i / 2) * 24))
            colors.addSubview(swatch)
            swatches.append(swatch)
        }
        colors.isHidden = true
        [tools, options, colors].forEach(root.addSubview)
        update()
    }

    private static func toolTop(_ index: Int) -> CGFloat { 7 + CGFloat(index) * 44 }

    func setHistory(undo: Bool, redo: Bool) {
        undoButton.isEnabled = undo
        redoButton.isEnabled = redo
    }

    /// Shows the current choice.
    func update() {
        for (tool, button) in toolButtons {
            button.isOn = tool == choice.tool
            switch tool { // the icon follows the chosen option
            case .rectangle: button.set(.symbol(choice.oval ? "oval" : "rectangle"))
            case .arrow: button.set(.symbol(choice.line ? "line.diagonal" : "arrow.up.right"))
            case .text: button.set(.symbol("text.bubble"))
            case .blur: button.set(.symbol(choice.brush ? "paintbrush.pointed" : "square.grid.3x3.fill"))
            }
        }
        colorButton.color = choice.color
        for (swatch, item) in zip(swatches, Self.palette) { swatch.isOn = item.0 == choice.color }
        buildOptions()
        layout()
    }

    private func buildOptions() {
        let choice = choice
        let items: [(IconButton.Icon, String, Bool, () -> Void)] = switch choice.tool {
        case .rectangle: [
            (.symbol("rectangle"), Loc.s("Прямокутник", "Rectangle"), !choice.oval, { choice.oval = false }),
            (.symbol("oval"), Loc.s("Овал", "Oval"), choice.oval, { choice.oval = true })]
        case .arrow: [
            (.symbol("arrow.up.right"), Loc.s("Стрілка", "Arrow"), !choice.line, { choice.line = false }),
            (.symbol("line.diagonal"), Loc.s("Лінія", "Line"), choice.line, { choice.line = true })]
        case .blur: [
            (.symbol("rectangle"), Loc.s("Розмиття прямокутником", "Blur with a rectangle"), !choice.brush, { choice.brush = false }),
            (.symbol("paintbrush.pointed"), Loc.s("Розмиття пензлем: затисніть і малюйте", "Blur brush: hold and paint"), choice.brush, { choice.brush = true })]
        case .text: [
            (.letter(11), Loc.s("Малий текст", "Small text"), choice.textSize == 12, { choice.textSize = 12 }),
            (.letter(14), Loc.s("Середній текст", "Medium text"), choice.textSize == 16, { choice.textSize = 16 }),
            (.letter(18), Loc.s("Великий текст", "Large text"), choice.textSize == 22, { choice.textSize = 22 })]
        }
        options.subviews.forEach { $0.removeFromSuperview() }
        for (i, item) in items.enumerated() {
            let button = IconButton(item.0, tip: item.1, size: NSSize(width: 40, height: 30), pointSize: 14, action: item.3)
            button.isOn = item.2
            button.setFrameOrigin(NSPoint(x: 5, y: 6 + CGFloat(i) * 32))
            options.addSubview(button)
        }
        options.setFrameSize(NSSize(width: Self.card, height: 10 + CGFloat(items.count) * 32))
    }

    private func layout() {
        let s = Self.shadow
        let side = optionsLeft ? s : s + Self.card + Self.gap
        tools.frame = NSRect(x: optionsLeft ? s + Self.card + Self.gap : s, y: s, width: Self.card, height: Self.height)
        // Options line up with their tool and never reach the colour card.
        let h = options.frame.height
        let top: CGFloat = switch choice.tool {
        case .rectangle: Self.toolTop(0) - 5
        case .arrow: Self.toolTop(1) + 20 - h / 2
        case .text: Self.toolTop(2) + 20 - h / 2
        case .blur: Self.toolTop(3) + 45 - h
        }
        options.setFrameOrigin(NSPoint(x: side, y: s + top))
        colors.frame = NSRect(x: side, y: s + 187, width: Self.card, height: 82)
    }

    /// Left of the editor with the options further out; right of it if there is no room; else inside.
    func position(beside editor: NSRect, on area: NSRect) {
        let s = Self.shadow
        var x = editor.minX + 2 - Self.width
        optionsLeft = x >= area.minX
        if !optionsLeft {
            x = editor.maxX - 2
            if x + Self.width > area.maxX { x = editor.minX + 8 }
        }
        layout()
        panel.setFrameOrigin(NSPoint(x: x - s, y: editor.maxY - 50 + s - panel.frame.height))
    }
}
