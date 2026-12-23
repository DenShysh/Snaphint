import AppKit

/// Simplified logo for the menu bar: corner brackets, a dot and a pointer.
/// A template image, so macOS colours it for a light or dark menu bar.
enum MenuBarIcon {
    static func make() -> NSImage {
        let image = NSImage(size: NSSize(width: 18, height: 18), flipped: true) { _ in
            NSColor.black.setStroke()
            NSColor.black.setFill()
            let brackets = NSBezierPath()
            brackets.lineWidth = 1.7
            brackets.lineCapStyle = .round
            brackets.lineJoinStyle = .round
            let (a, b, arm): (CGFloat, CGFloat, CGFloat) = (2, 16, 3.6)
            for (x, y, dx, dy) in [(a, a, arm, arm), (b, a, -arm, arm), (a, b, arm, -arm), (b, b, -arm, -arm)] {
                brackets.move(to: NSPoint(x: x + dx, y: y))
                brackets.line(to: NSPoint(x: x, y: y))
                brackets.line(to: NSPoint(x: x, y: y + dy))
            }
            brackets.stroke()

            NSBezierPath(ovalIn: NSRect(x: 4.9, y: 4.9, width: 3.6, height: 3.6)).fill()

            let head = NSBezierPath()
            head.move(to: NSPoint(x: 8.6, y: 8.6))
            head.line(to: NSPoint(x: 12.9, y: 10.0))
            head.line(to: NSPoint(x: 10.0, y: 12.9))
            head.close()
            head.lineJoinStyle = .round
            head.lineWidth = 0.8
            head.fill()
            head.stroke()
            let shaft = NSBezierPath()
            shaft.move(to: NSPoint(x: 10.8, y: 10.8))
            shaft.line(to: NSPoint(x: 13.2, y: 13.2))
            shaft.lineWidth = 1.7
            shaft.lineCapStyle = .round
            shaft.stroke()
            return true
        }
        image.isTemplate = true
        image.accessibilityDescription = "Snaphint"
        return image
    }
}
