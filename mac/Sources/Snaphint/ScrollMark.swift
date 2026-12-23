import AppKit

/// Direction and strength of the scrolling that is going on.
struct ScrollMeter {
    enum Direction { case up, down, left, right }
    static let hold = 0.5 // seconds the mark stays after the last movement
    private static let window = 0.15, strong: CGFloat = 2500 // points per second for the biggest arrow
    /// A notch of a mouse wheel comes as lines, not points.
    static let line: CGFloat = 16

    private var x: CGFloat = 0, y: CGFloat = 0
    private var last = -Double.infinity
    private(set) var direction = Direction.down
    /// 0…1
    private(set) var strength: CGFloat = 0

    /// - Parameters: dx, dy: as macOS reports them, in points: up and left are positive, whatever "natural scrolling" is set to.
    mutating func add(dx: CGFloat, dy: CGFloat, at time: Double) {
        guard dx != 0 || dy != 0 else { return }
        let fresh = !isOn(at: time), fade = fresh ? 0 : CGFloat(exp(-(time - last) / Self.window))
        func sum(_ old: CGFloat, _ new: CGFloat) -> CGFloat { old * new < 0 ? new : old * fade + new } // turning back shows at once
        x = sum(x, dx)
        y = sum(y, dy)
        last = time
        direction = abs(x) > abs(y) ? (x > 0 ? .left : .right) : (y > 0 ? .up : .down)
        let target = min(1, max(abs(x), abs(y)) / CGFloat(Self.window) / Self.strong)
        strength = fresh ? target : strength + (target - strength) * 0.35
    }

    func isOn(at time: Double) -> Bool { time - last < Self.hold }
}

/// Mouse with a pulsing wheel and an arrow the way of the scrolling, longer and bigger when it is stronger.
/// At the right edge, half way up; for sideways scrolling at the bottom, in the middle.
final class ScrollMarkView: NSView {
    static let opacity: Float = 0.7
    static let yellow = NSColor(srgbRed: 1, green: 0xB5 / 255, blue: 0, alpha: 1)
    private static let mouse = CGSize(width: 24, height: 38), gap: CGFloat = 8, shortest: CGFloat = 36, longest: CGFloat = 120

    private let mark = CALayer()
    private let arrow = CAShapeLayer(), body = CAShapeLayer(), glow = CAShapeLayer(), wheel = CAShapeLayer()

    override init(frame: NSRect) {
        super.init(frame: frame)
        wantsLayer = true
        mark.opacity = Self.opacity
        mark.isHidden = true
        arrow.fillColor = Self.yellow.cgColor
        let half = Self.mouse.width / 2
        body.path = CGPath(roundedRect: CGRect(x: -half, y: -Self.mouse.height / 2, width: Self.mouse.width, height: Self.mouse.height),
                           cornerWidth: half, cornerHeight: half, transform: nil)
        body.fillColor = .white
        body.strokeColor = NSColor(white: 0.27, alpha: 1).cgColor
        body.lineWidth = 2
        glow.path = CGPath(roundedRect: CGRect(x: -5, y: 0, width: 10, height: 16), cornerWidth: 5, cornerHeight: 5, transform: nil)
        glow.fillColor = Self.yellow.withAlphaComponent(0.4).cgColor
        wheel.path = CGPath(roundedRect: CGRect(x: -2.5, y: 2, width: 5, height: 12), cornerWidth: 2.5, cornerHeight: 2.5, transform: nil)
        [arrow, body, glow, wheel].forEach(mark.addSublayer)
        layer?.addSublayer(mark)
    }

    required init?(coder: NSCoder) { fatalError("not used") }

    var isShown: Bool { !mark.isHidden }

    /// Where the arrow is, for tests.
    var arrowBox: CGRect { arrow.path.map { $0.boundingBox.applying(mark.affineTransform()).offsetBy(dx: mark.position.x, dy: mark.position.y) } ?? .null }

    func show(_ meter: ScrollMeter, at time: Double) {
        CATransaction.begin()
        CATransaction.setDisableActions(true)
        defer { CATransaction.commit() }
        mark.isHidden = !meter.isOn(at: time)
        guard isShown else { return }

        let sideways = meter.direction == .left || meter.direction == .right
        let w = bounds.width, h = bounds.height
        // Whole mark smaller in a very small area.
        let scale = min(1, sideways ? w / 130 : h / 140, sideways ? h / 60 : w / 70)
        mark.setAffineTransform(CGAffineTransform(scaleX: scale, y: scale))
        mark.contentsScale = window?.backingScaleFactor ?? 2
        mark.position = sideways ? CGPoint(x: w / 2, y: 34 * scale) : CGPoint(x: w - 32 * scale, y: h / 2)

        let from = (sideways ? Self.mouse.width : Self.mouse.height) / 2 + Self.gap
        let room = (sideways ? w : h) / 2 / scale - from - 4
        let to = from + min(Self.shortest + (Self.longest - Self.shortest) * meter.strength, room)
        let way: CGVector = switch meter.direction {
        case .up: CGVector(dx: 0, dy: 1)
        case .down: CGVector(dx: 0, dy: -1)
        case .left: CGVector(dx: -1, dy: 0)
        case .right: CGVector(dx: 1, dy: 0)
        }
        arrow.path = MarkRenderer.arrow(CGPoint(x: way.dx * from, y: way.dy * from), CGPoint(x: way.dx * to, y: way.dy * to))

        let pulse = CGFloat(0.5 - 0.5 * cos(time * 2 * .pi * 2)) // twice a second
        wheel.fillColor = NSColor(white: 0.27, alpha: 1).blended(withFraction: pulse, of: Self.yellow)?.cgColor
        glow.opacity = Float(pulse)
    }
}
