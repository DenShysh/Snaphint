import AppKit

/// Something drawn over the screenshot. Coordinates are image points with the origin at the top left:
/// on a Retina screen one point is two image pixels, so marks look the same size on every display.
enum Mark {
    case rect(CGRect, NSColor)
    case oval(CGRect, NSColor)
    case arrow(CGPoint, CGPoint, NSColor)
    case line(CGPoint, CGPoint, NSColor)
    case blur(CGRect)
    case brush([CGPoint])
    case text(Bubble)

    static let brushDiameter: CGFloat = 24
}

/// Speech bubble: `position` is its top left corner, the tail points at `tip`.
struct Bubble {
    var tip: CGPoint
    var position: CGPoint
    var text = ""
    var fontSize: CGFloat
    var color: NSColor

    static let padX: CGFloat = 12, padY: CGFloat = 8
    private static let radius: CGFloat = 10, tailHalf: CGFloat = 7

    static func attributes(_ size: CGFloat) -> [NSAttributedString.Key: Any] {
        [.font: NSFont.systemFont(ofSize: size), .foregroundColor: NSColor(srgbRed: 0x1F / 255, green: 0x1F / 255, blue: 0x1F / 255, alpha: 1)]
    }

    /// Text wraps at this width; bigger text gets a proportionally wider bubble.
    var maxTextWidth: CGFloat { 320 * fontSize / 16 }

    var textSize: CGSize {
        // An empty last line still needs its height.
        let measured = text.isEmpty || text.hasSuffix("\n") ? text + " " : text
        let box = NSAttributedString(string: measured, attributes: Self.attributes(fontSize))
            .boundingRect(with: CGSize(width: maxTextWidth, height: .greatestFiniteMagnitude), options: [.usesLineFragmentOrigin])
        return CGSize(width: min(maxTextWidth, box.width.rounded(.up)), height: box.height.rounded(.up))
    }

    /// The body without the tail.
    var body: CGRect {
        let size = textSize
        return CGRect(x: position.x, y: position.y,
                      width: max(2 * Self.radius + 2 * Self.tailHalf + 8, size.width + 2 * Self.padX),
                      height: size.height + 2 * Self.padY)
    }

    /// Body and tail as one outline, without a seam between them.
    var outline: CGPath {
        let b = body
        let shape = CGPath(roundedRect: b, cornerWidth: min(Self.radius, b.height / 2), cornerHeight: min(Self.radius, b.height / 2), transform: nil)
        if b.contains(tip) { return shape }

        // The tail starts on the edge facing the tip, clear of the rounded corners.
        func along(_ v: CGFloat, _ lo: CGFloat, _ hi: CGFloat) -> CGFloat {
            let inset = min(Self.radius + Self.tailHalf, (hi - lo) / 2)
            return min(max(v, lo + inset), hi - inset)
        }
        let t = Self.tailHalf, into: CGFloat = 3
        let bx = along(tip.x, b.minX, b.maxX), by = along(tip.y, b.minY, b.maxY)
        let sideways = max(b.minX - tip.x, tip.x - b.maxX)
        let tail = CGMutablePath()
        if tip.y < b.minY, b.minY - tip.y >= sideways {
            tail.addLines(between: [CGPoint(x: bx - t, y: b.minY + into), tip, CGPoint(x: bx + t, y: b.minY + into)])
        } else if tip.y > b.maxY, tip.y - b.maxY >= sideways {
            tail.addLines(between: [CGPoint(x: bx - t, y: b.maxY - into), tip, CGPoint(x: bx + t, y: b.maxY - into)])
        } else if tip.x < b.minX {
            tail.addLines(between: [CGPoint(x: b.minX + into, y: by - t), tip, CGPoint(x: b.minX + into, y: by + t)])
        } else {
            tail.addLines(between: [CGPoint(x: b.maxX - into, y: by - t), tip, CGPoint(x: b.maxX - into, y: by + t)])
        }
        tail.closeSubpath()
        return shape.union(tail)
    }
}

/// Draws marks, both in the editor and into the final image.
final class MarkRenderer {
    let image: CGImage
    let scale: CGFloat // image pixels per point
    var size: CGSize { CGSize(width: CGFloat(image.width) / scale, height: CGFloat(image.height) / scale) }

    private lazy var pixels: [UInt8] = Self.read(image)
    private var blurs: [String: CGImage] = [:]
    private lazy var brushImage: CGImage? = pixelate(CGRect(x: 0, y: 0, width: image.width, height: image.height), block: Int(10 * scale))

    init(image: CGImage, scale: CGFloat) {
        self.image = image
        self.scale = max(scale, 0.1)
    }

    /// The screenshot with all marks at its original pixel size.
    func render(_ marks: [Mark]) -> CGImage? {
        guard let c = Self.context(image.width, image.height) else { return nil }
        c.draw(image, in: CGRect(x: 0, y: 0, width: image.width, height: image.height))
        c.translateBy(x: 0, y: CGFloat(image.height))
        c.scaleBy(x: scale, y: -scale)
        NSGraphicsContext.saveGraphicsState()
        NSGraphicsContext.current = NSGraphicsContext(cgContext: c, flipped: true)
        draw(marks, in: c)
        NSGraphicsContext.restoreGraphicsState()
        return c.makeImage()
    }

    /// Blur first, then shapes, then bubbles on top. Needs a flipped current NSGraphicsContext.
    /// - Parameter editing: bubble being typed into; its text comes from the text field instead.
    func draw(_ marks: [Mark], in c: CGContext, editing: Int? = nil) {
        for mark in marks {
            switch mark {
            case .blur(let area): drawBlur(area, in: c)
            case .brush(let points): drawBrush(points, in: c)
            default: break
            }
        }
        for mark in marks {
            switch mark {
            case .rect(let r, let color):
                c.setStrokeColor(color.cgColor)
                c.setLineJoin(.miter)
                c.stroke(r, width: 3)
            case .oval(let r, let color):
                c.setStrokeColor(color.cgColor)
                c.setLineWidth(3)
                c.strokeEllipse(in: r)
            case .line(let a, let b, let color):
                c.setStrokeColor(color.cgColor)
                c.setLineWidth(4)
                c.setLineCap(.round)
                c.strokeLineSegments(between: [a, b])
            case .arrow(let a, let b, let color):
                c.setFillColor(color.cgColor)
                c.addPath(Self.arrow(a, b))
                c.fillPath()
            default: break
            }
        }
        for (i, mark) in marks.enumerated() {
            if case .text(let bubble) = mark { drawBubble(bubble, text: i != editing, in: c) }
        }
    }

    /// One shape: a shaft growing from a sharp tail, and a head whose barbs sweep back past the joint.
    static func arrow(_ from: CGPoint, _ to: CGPoint) -> CGPath {
        let len = hypot(to.x - from.x, to.y - from.y)
        let path = CGMutablePath()
        guard len >= 0.5 else { return path }
        let u = CGVector(dx: (to.x - from.x) / len, dy: (to.y - from.y) / len)
        let head = min(min(max(len * 0.28, 14), 44), len * 0.7)
        let shaft = min(max(head * 0.18, 2.5), 7)
        func at(_ back: CGFloat, _ side: CGFloat) -> CGPoint { // back from the tip, sideways from the axis
            CGPoint(x: to.x - u.dx * back - u.dy * side, y: to.y - u.dy * back + u.dx * side)
        }
        path.addLines(between: [at(len, 0.5), at(head * 0.7, shaft), at(head, head * 0.55), to,
                                at(head, -head * 0.55), at(head * 0.7, -shaft), at(len, -0.5)])
        path.closeSubpath()
        return path
    }

    private func drawBubble(_ b: Bubble, text: Bool, in c: CGContext) {
        let outline = b.outline
        c.saveGState()
        c.translateBy(x: 0, y: 2)
        c.setFillColor(CGColor(gray: 0, alpha: 0x30 / 255))
        c.addPath(outline)
        c.fillPath()
        c.restoreGState()
        c.setFillColor(.white)
        c.setStrokeColor(b.color.cgColor)
        c.setLineWidth(2)
        c.setLineJoin(.round)
        c.addPath(outline)
        c.drawPath(using: .fillStroke)
        if text {
            NSAttributedString(string: b.text, attributes: Bubble.attributes(b.fontSize))
                .draw(with: CGRect(x: b.position.x + Bubble.padX, y: b.position.y + Bubble.padY, width: b.maxTextWidth, height: b.textSize.height),
                      options: [.usesLineFragmentOrigin])
        }
    }

    // MARK: Blur (average colour per block, so text under it can't be read)

    private func drawBlur(_ area: CGRect, in c: CGContext) {
        let px = CGRect(x: area.minX * scale, y: area.minY * scale, width: area.width * scale, height: area.height * scale)
            .integral.intersection(CGRect(x: 0, y: 0, width: image.width, height: image.height))
        guard !px.isNull, px.width >= 1, px.height >= 1 else { return }
        let key = "\(px)"
        if blurs[key] == nil {
            if blurs.count > 64 { blurs.removeAll() } // previews while dragging
            blurs[key] = pixelate(px, block: Int(max(12 * scale, max(px.width, px.height) / 25)))
        }
        if let blurred = blurs[key] {
            Self.draw(blurred, in: CGRect(x: px.minX / scale, y: px.minY / scale, width: px.width / scale, height: px.height / scale), c)
        }
    }

    private func drawBrush(_ points: [CGPoint], in c: CGContext) {
        guard let first = points.first, let brushImage else { return }
        c.saveGState()
        let d = Mark.brushDiameter
        if points.count == 1 {
            c.addEllipse(in: CGRect(x: first.x - d / 2, y: first.y - d / 2, width: d, height: d))
        } else {
            let path = CGMutablePath()
            path.addLines(between: points)
            c.addPath(path.copy(strokingWithWidth: d, lineCap: .round, lineJoin: .round, miterLimit: 10))
        }
        c.clip()
        Self.draw(brushImage, in: CGRect(origin: .zero, size: size), c)
        c.restoreGState()
    }

    private static func draw(_ image: CGImage, in r: CGRect, _ c: CGContext) {
        c.saveGState()
        c.interpolationQuality = .none
        c.translateBy(x: r.minX, y: r.maxY)
        c.scaleBy(x: 1, y: -1)
        c.draw(image, in: CGRect(origin: .zero, size: r.size))
        c.restoreGState()
    }

    private func pixelate(_ area: CGRect, block: Int) -> CGImage? {
        let (ax, ay, w, h) = (Int(area.minX), Int(area.minY), Int(area.width), Int(area.height))
        guard w > 0, h > 0, let c = Self.context(w, h), let raw = c.data else { return nil }
        let out = raw.assumingMemoryBound(to: UInt8.self), outRow = c.bytesPerRow, row = image.width * 4
        pixels.withUnsafeBufferPointer { src in
            for by in stride(from: 0, to: h, by: block) {
                for bx in stride(from: 0, to: w, by: block) {
                    let bw = min(block, w - bx), bh = min(block, h - by)
                    var (r, g, b) = (0, 0, 0)
                    for y in 0..<bh {
                        var i = (ay + by + y) * row + (ax + bx) * 4
                        for _ in 0..<bw { r += Int(src[i]); g += Int(src[i + 1]); b += Int(src[i + 2]); i += 4 }
                    }
                    let n = bw * bh
                    let (r8, g8, b8) = (UInt8(r / n), UInt8(g / n), UInt8(b / n))
                    for y in 0..<bh {
                        var i = (by + y) * outRow + bx * 4
                        for _ in 0..<bw { out[i] = r8; out[i + 1] = g8; out[i + 2] = b8; out[i + 3] = 255; i += 4 }
                    }
                }
            }
        }
        return c.makeImage()
    }

    private static func context(_ w: Int, _ h: Int, row: Int = 0) -> CGContext? {
        CGContext(data: nil, width: w, height: h, bitsPerComponent: 8, bytesPerRow: row,
                  space: CGColorSpace(name: CGColorSpace.sRGB)!, bitmapInfo: CGImageAlphaInfo.premultipliedLast.rawValue)
    }

    /// RGBA rows from the top, without padding.
    private static func read(_ image: CGImage) -> [UInt8] {
        let count = image.width * image.height * 4
        guard let c = context(image.width, image.height, row: image.width * 4) else { return [UInt8](repeating: 0, count: count) }
        c.draw(image, in: CGRect(x: 0, y: 0, width: image.width, height: image.height))
        guard let data = c.data else { return [UInt8](repeating: 0, count: count) }
        return [UInt8](UnsafeRawBufferPointer(start: data, count: count))
    }
}
