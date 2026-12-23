import AppKit
import CoreImage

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
/// At the right edge, half way up; for sideways scrolling at the bottom, in the middle. Origin at the bottom left.
struct ScrollMark {
    static let opacity: CGFloat = 0.7
    static let yellow = CGColor(srgbRed: 1, green: 0xB5 / 255, blue: 0, alpha: 1)
    private static let mouse = CGSize(width: 24, height: 38), gap: CGFloat = 8, shortest: CGFloat = 36, longest: CGFloat = 120

    private let position: CGPoint, scale: CGFloat, arrow: CGPath, pulse: CGFloat

    /// - Parameter area: size of the recorded area in points.
    init(_ meter: ScrollMeter, in area: CGSize, at time: Double) {
        let sideways = meter.direction == .left || meter.direction == .right
        let w = area.width, h = area.height
        // Whole mark smaller in a very small area.
        scale = min(1, sideways ? w / 130 : h / 140, sideways ? h / 60 : w / 70)
        position = sideways ? CGPoint(x: w / 2, y: 34 * scale) : CGPoint(x: w - 32 * scale, y: h / 2)

        let from = (sideways ? Self.mouse.width : Self.mouse.height) / 2 + Self.gap
        let room = (sideways ? w : h) / 2 / scale - from - 4
        let to = from + min(Self.shortest + (Self.longest - Self.shortest) * meter.strength, room)
        let way: CGVector = switch meter.direction {
        case .up: CGVector(dx: 0, dy: 1)
        case .down: CGVector(dx: 0, dy: -1)
        case .left: CGVector(dx: -1, dy: 0)
        case .right: CGVector(dx: 1, dy: 0)
        }
        arrow = MarkRenderer.arrow(CGPoint(x: way.dx * from, y: way.dy * from), CGPoint(x: way.dx * to, y: way.dy * to))
        pulse = CGFloat(0.5 - 0.5 * cos(time * 2 * .pi * 2)) // twice a second
    }

    private func placed(_ r: CGRect) -> CGRect {
        CGRect(x: position.x + r.minX * scale, y: position.y + r.minY * scale, width: r.width * scale, height: r.height * scale)
    }

    var arrowBox: CGRect { placed(arrow.boundingBox) }

    /// Everything that is drawn.
    var box: CGRect {
        let mouse = CGRect(x: -Self.mouse.width / 2, y: -Self.mouse.height / 2, width: Self.mouse.width, height: Self.mouse.height)
        return placed(arrow.boundingBox.union(mouse).insetBy(dx: -2, dy: -2))
    }

    func draw(in c: CGContext) {
        c.saveGState()
        defer { c.restoreGState() }
        c.translateBy(x: position.x, y: position.y)
        c.scaleBy(x: scale, y: scale)
        c.setAlpha(Self.opacity)
        c.beginTransparencyLayer(auxiliaryInfo: nil) // see-through as a whole, not part by part
        func pill(_ r: CGRect, _ fill: CGColor) {
            c.setFillColor(fill)
            c.addPath(CGPath(roundedRect: r, cornerWidth: r.width / 2, cornerHeight: r.width / 2, transform: nil))
        }
        c.setFillColor(Self.yellow)
        c.addPath(arrow)
        c.fillPath()
        let grey: CGFloat = 0.27
        c.setStrokeColor(CGColor(srgbRed: grey, green: grey, blue: grey, alpha: 1))
        c.setLineWidth(2)
        pill(CGRect(x: -Self.mouse.width / 2, y: -Self.mouse.height / 2, width: Self.mouse.width, height: Self.mouse.height),
             CGColor(srgbRed: 1, green: 1, blue: 1, alpha: 1))
        c.drawPath(using: .fillStroke)
        pill(CGRect(x: -5, y: 0, width: 10, height: 16), Self.yellow.copy(alpha: 0.4 * pulse)!)
        c.fillPath()
        func mix(_ to: CGFloat) -> CGFloat { grey + (to - grey) * pulse }
        pill(CGRect(x: -2.5, y: 2, width: 5, height: 12), CGColor(srgbRed: mix(1), green: mix(0xB5 / 255), blue: mix(0), alpha: 1))
        c.fillPath()
        c.endTransparencyLayer()
    }
}

/// What to draw into the video: never shown on the screen.
struct VideoMarks {
    /// The mouse while a button is down: points inside the recorded area, origin at the bottom left.
    var click: CGPoint?
    var scroll = ScrollMeter()

    func isOn(at time: Double) -> Bool { click != nil || scroll.isOn(at: time) }
}

/// Puts the marks into copies of video frames. Calls must come from one queue.
final class MarkPainter {
    private static let radius: CGFloat = 18
    private let area: CGSize, width: Int, height: Int
    private let scale: CGFloat // pixels per point
    // Plain numbers in, plain numbers out: a frame with a mark keeps the colours of the frames without.
    private let context = CIContext(options: [.workingColorSpace: NSNull(), .outputColorSpace: NSNull(), .cacheIntermediates: false])
    private var pool: CVPixelBufferPool?
    private lazy var disc: CIImage? = picture(CGRect(x: 0, y: 0, width: Self.radius * 2, height: Self.radius * 2)) {
        $0.setFillColor(CGColor(srgbRed: 1, green: 0xD0 / 255, blue: 0x20 / 255, alpha: 0.45))
        $0.fillEllipse(in: CGRect(x: 0, y: 0, width: Self.radius * 2, height: Self.radius * 2))
    }

    /// - Parameters: area: in points; width, height: of the video in pixels.
    init(area: CGSize, width: Int, height: Int) {
        self.area = area
        self.width = width
        self.height = height
        scale = CGFloat(width) / area.width
        CVPixelBufferPoolCreate(nil, nil, [
            kCVPixelBufferPixelFormatTypeKey: kCVPixelFormatType_420YpCbCr8BiPlanarVideoRange,
            kCVPixelBufferWidthKey: width, kCVPixelBufferHeightKey: height, kCVPixelBufferIOSurfacePropertiesKey: [:] as CFDictionary,
        ] as CFDictionary, &pool)
    }

    /// Draws part of the area, in points, into a picture in video pixels.
    private func picture(_ box: CGRect, _ draw: (CGContext) -> Void) -> CIImage? {
        let pixels = CGRect(x: box.minX * scale, y: box.minY * scale, width: box.width * scale, height: box.height * scale).integral
        guard let c = CGContext(data: nil, width: Int(pixels.width), height: Int(pixels.height), bitsPerComponent: 8, bytesPerRow: 0,
                                space: CGColorSpace(name: CGColorSpace.sRGB)!, bitmapInfo: CGImageAlphaInfo.premultipliedLast.rawValue) else { return nil }
        c.translateBy(x: -pixels.minX, y: -pixels.minY)
        c.scaleBy(x: scale, y: scale)
        draw(c)
        return c.makeImage().map { CIImage(cgImage: $0, options: [.colorSpace: NSNull()]).transformed(by: CGAffineTransform(translationX: pixels.minX, y: pixels.minY)) }
    }

    /// The frame itself when there is nothing to draw.
    func paint(_ marks: VideoMarks, on frame: CVPixelBuffer, at time: Double) -> CVPixelBuffer {
        guard marks.isOn(at: time), let pool else { return frame }
        var image = CIImage(cvPixelBuffer: frame, options: [.colorSpace: NSNull()])
        if marks.scroll.isOn(at: time) {
            let mark = ScrollMark(marks.scroll, in: area, at: time)
            if let picture = picture(mark.box, mark.draw) { image = picture.composited(over: image) }
        }
        if let click = marks.click, let disc {
            image = disc.transformed(by: CGAffineTransform(translationX: ((click.x - Self.radius) * scale).rounded(), y: ((click.y - Self.radius) * scale).rounded())).composited(over: image)
        }
        var out: CVPixelBuffer?
        guard CVPixelBufferPoolCreatePixelBuffer(nil, pool, &out) == kCVReturnSuccess, let out else { return frame }
        CVBufferPropagateAttachments(frame, out)
        context.render(image, to: out, bounds: CGRect(x: 0, y: 0, width: width, height: height), colorSpace: nil)
        return out
    }
}
