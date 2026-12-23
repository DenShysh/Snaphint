import AppKit

class FlippedView: NSView {
    override var isFlipped: Bool { true }
}

final class PassthroughView: NSView {
    override func hitTest(_ point: NSPoint) -> NSView? { nil }
}

/// Rounded label that sizes itself to its text.
final class ChipView: NSView {
    private let label = NSTextField(labelWithString: "")
    private let padding: NSSize

    init(fontSize: CGFloat, padding: NSSize, radius: CGFloat, dark: Bool = true) {
        self.padding = padding
        super.init(frame: .zero)
        wantsLayer = true
        layer?.backgroundColor = (dark ? Theme.darkChip : NSColor(white: 0, alpha: 0.05)).cgColor
        layer?.cornerRadius = radius
        label.font = .monospacedDigitSystemFont(ofSize: fontSize, weight: .regular)
        label.textColor = dark ? .white : Theme.textSecondary
        label.lineBreakMode = .byTruncatingMiddle
        addSubview(label)
    }

    required init?(coder: NSCoder) { fatalError("not used") }
    override func hitTest(_ point: NSPoint) -> NSView? { nil }

    /// Longer text is cut in the middle.
    var maxWidth: CGFloat = .greatestFiniteMagnitude { didSet { fit() } }
    var text: String = "" { didSet { label.stringValue = text; fit() } }

    private func fit() {
        label.sizeToFit()
        let width = min(label.frame.width, max(0, maxWidth - padding.width * 2))
        label.frame = NSRect(x: padding.width, y: padding.height, width: width, height: label.frame.height)
        setFrameSize(NSSize(width: width + padding.width * 2, height: label.frame.height + padding.height * 2))
    }
}

/// White rounded card with a soft shadow.
class CardView: FlippedView {
    init(radius: CGFloat = 14) {
        super.init(frame: .zero)
        wantsLayer = true
        layer?.backgroundColor = NSColor(white: 1, alpha: 0.92).cgColor
        layer?.cornerRadius = radius
        layer?.borderWidth = 1
        layer?.borderColor = NSColor(white: 0, alpha: 0.08).cgColor
        layer?.masksToBounds = false
        shadow = NSShadow() // lets AppKit keep the layer's shadow settings
        layer?.shadowOpacity = 0.2
        layer?.shadowRadius = 6
        layer?.shadowOffset = CGSize(width: 0, height: -2)
    }

    required init?(coder: NSCoder) { fatalError("not used") }

    // Clicks between the buttons must not reach what is under the card.
    override func mouseDown(with event: NSEvent) {}
    override func mouseDragged(with event: NSEvent) {}
    override func mouseUp(with event: NSEvent) {}

    func addSeparator(_ frame: NSRect) {
        let line = PassthroughView(frame: frame)
        line.wantsLayer = true
        line.layer?.backgroundColor = NSColor(white: 0, alpha: 0.1).cgColor
        addSubview(line)
    }
}

/// White rounded card with icon buttons in a row.
final class ToolbarView: CardView {
    private(set) var buttons: [IconButton] = []

    init() { super.init(radius: 12) }
    required init?(coder: NSCoder) { fatalError("not used") }

    func add(_ symbol: String, _ tip: String, danger: Bool = false, action: @escaping () -> Void) {
        let button = IconButton(.symbol(symbol), tip: tip, danger: danger, action: action)
        button.setFrameOrigin(NSPoint(x: 4 + CGFloat(buttons.count) * 38, y: 4))
        buttons.append(button)
        addSubview(button)
        setFrameSize(NSSize(width: 8 + CGFloat(buttons.count) * 38 - 2, height: 42))
    }
}

/// Borderless icon button: grey, soft background on hover, accent colour on white when it is the chosen one.
final class IconButton: NSButton {
    enum Icon {
        case symbol(String)
        case letter(CGFloat) // «A» of this size
    }

    private let danger: Bool
    private let pointSize: CGFloat
    private let handler: () -> Void
    private var hovering = false { didSet { restyle() } }
    var isOn = false { didSet { restyle() } }
    override var isEnabled: Bool { didSet { restyle() } }

    init(_ icon: Icon, tip: String, size: NSSize = NSSize(width: 36, height: 34), pointSize: CGFloat = 16,
         danger: Bool = false, action: @escaping () -> Void) {
        self.danger = danger
        self.pointSize = pointSize
        handler = action
        super.init(frame: NSRect(origin: .zero, size: size))
        isBordered = false
        imagePosition = .imageOnly
        toolTip = tip
        setAccessibilityLabel(tip)
        wantsLayer = true
        layer?.cornerRadius = min(10, size.width / 3)
        target = self
        self.action = #selector(pressed)
        addTrackingArea(NSTrackingArea(rect: .zero, options: [.activeAlways, .inVisibleRect, .mouseEnteredAndExited], owner: self))
        set(icon)
        restyle()
    }

    required init?(coder: NSCoder) { fatalError("not used") }
    override var acceptsFirstResponder: Bool { false }
    override func acceptsFirstMouse(for event: NSEvent?) -> Bool { true }

    func set(_ icon: Icon) {
        switch icon {
        case .symbol(let name):
            image = NSImage(systemSymbolName: name, accessibilityDescription: toolTip)?
                .withSymbolConfiguration(.init(pointSize: pointSize, weight: .regular))
        case .letter(let size):
            let text = NSAttributedString(string: "A", attributes: [.font: NSFont.systemFont(ofSize: size, weight: .semibold)])
            image = NSImage(size: text.size(), flipped: false) { text.draw(in: $0); return true }
            image?.isTemplate = true
        }
    }

    @objc private func pressed() { handler() }
    override func mouseEntered(with event: NSEvent) { hovering = true }
    override func mouseExited(with event: NSEvent) { hovering = false }

    private func restyle() {
        let hover = hovering && isEnabled
        let tint = danger ? Theme.danger : Theme.textPrimary
        contentTintColor = isOn ? Theme.accent : hover ? tint : Theme.textSecondary
        layer?.backgroundColor = isOn ? NSColor.white.cgColor : hover ? tint.withAlphaComponent(0.08).cgColor : nil
        layer?.borderWidth = isOn ? 1 : 0
        layer?.borderColor = Theme.accent.withAlphaComponent(0.35).cgColor
        alphaValue = isEnabled ? 1 : 0.35
    }
}

/// Round colour dot, ringed in the accent colour when chosen.
final class SwatchButton: NSButton {
    var color: NSColor { didSet { needsDisplay = true } }
    var isOn = false { didSet { needsDisplay = true } }
    private let dot: CGFloat
    private let handler: () -> Void

    init(color: NSColor, tip: String, size: NSSize = NSSize(width: 20, height: 20), dot: CGFloat = 16, action: @escaping () -> Void) {
        self.color = color
        self.dot = dot
        handler = action
        super.init(frame: NSRect(origin: .zero, size: size))
        isBordered = false
        title = ""
        toolTip = tip
        setAccessibilityLabel(tip)
        target = self
        self.action = #selector(pressed)
    }

    required init?(coder: NSCoder) { fatalError("not used") }
    override var acceptsFirstResponder: Bool { false }
    override func acceptsFirstMouse(for event: NSEvent?) -> Bool { true }
    @objc private func pressed() { handler() }

    override func draw(_ dirtyRect: NSRect) {
        func circle(_ d: CGFloat) -> NSBezierPath {
            NSBezierPath(ovalIn: NSRect(x: bounds.midX - d / 2, y: bounds.midY - d / 2, width: d, height: d))
        }
        if isOn {
            Theme.accent.setStroke()
            let ring = circle(18)
            ring.lineWidth = 2
            ring.stroke()
        }
        color.setFill()
        circle(isOn ? dot - 4 : dot).fill()
    }
}
