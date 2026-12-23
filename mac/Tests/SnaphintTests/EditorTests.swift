import AppKit
import XCTest
@testable import Snaphint

@MainActor
final class EditorTests: XCTestCase {
    private var choice: ToolChoice!

    /// Black and white one-pixel stripes at 2x.
    private func image(_ w: Int = 1200, _ h: Int = 800) -> CGImage {
        let c = CGContext(data: nil, width: w, height: h, bitsPerComponent: 8, bytesPerRow: 0,
                          space: CGColorSpace(name: CGColorSpace.sRGB)!, bitmapInfo: CGImageAlphaInfo.premultipliedLast.rawValue)!
        c.setFillColor(.white)
        c.fill(CGRect(x: 0, y: 0, width: w, height: h))
        c.setFillColor(.black)
        for x in stride(from: 0, to: w, by: 2) { c.fill(CGRect(x: x, y: 0, width: 1, height: h)) }
        return c.makeImage()!
    }

    private func canvas() -> CanvasView {
        choice = ToolChoice()
        return CanvasView(renderer: MarkRenderer(image: image(), scale: 2), choice: choice)
    }

    private func drag(_ c: CanvasView, _ a: (CGFloat, CGFloat), _ b: (CGFloat, CGFloat), shift: Bool = false) {
        c.press(CGPoint(x: a.0, y: a.1))
        c.move(CGPoint(x: (a.0 + b.0) / 2, y: (a.1 + b.1) / 2), shift: shift)
        c.move(CGPoint(x: b.0, y: b.1), shift: shift)
        c.release(CGPoint(x: b.0, y: b.1), shift: shift)
    }

    private func pixel(_ image: CGImage, _ x: Int, _ y: Int) -> [CGFloat] {
        let c = NSBitmapImageRep(cgImage: image).colorAt(x: x, y: y)!
        return [c.redComponent, c.greenComponent, c.blueComponent]
    }

    func testRectangleLandsWhereDrawnAndSizeIsKept() throws {
        let c = canvas()
        drag(c, (100, 50), (200, 150))
        let out = try XCTUnwrap(c.renderer.render(c.marks))
        XCTAssertEqual([out.width, out.height], [1200, 800])
        let edge = pixel(out, 300, 100) // top edge: y = 50 points = 100 pixels
        XCTAssertGreaterThan(edge[0], 0.85)
        XCTAssertLessThan(edge[1], 0.35)
        XCTAssertEqual(pixel(out, 301, 200)[0], pixel(c.renderer.image, 301, 200)[0], accuracy: 0.01) // inside is untouched
        XCTAssertTrue(c.changed)
    }

    func testBlurHidesDetailOnlyInsideTheArea() throws {
        for brush in [false, true] {
            let c = canvas()
            choice.tool = .blur
            choice.brush = brush
            drag(c, (100, 100), (200, 130))
            let out = try XCTUnwrap(c.renderer.render(c.marks))
            let (x, y) = (300, 230)
            XCTAssertEqual(pixel(out, x, y)[0], pixel(out, x + 1, y)[0], accuracy: 0.02)
            XCTAssertEqual(pixel(out, x, y)[0], 0.5, accuracy: 0.05)
            XCTAssertGreaterThan(abs(pixel(out, 800, 600)[0] - pixel(out, 801, 600)[0]), 0.9)
        }
    }

    func testShiftSmallDragsUndoRedo() {
        let c = canvas()
        drag(c, (10, 10), (11, 11))
        XCTAssertTrue(c.marks.isEmpty)
        drag(c, (10, 10), (60, 30), shift: true)
        guard case .rect(let r, _) = c.marks[0] else { return XCTFail() }
        XCTAssertEqual(r, CGRect(x: 10, y: 10, width: 50, height: 50))
        choice.tool = .arrow
        drag(c, (100, 100), (200, 104), shift: true)
        guard case .arrow(_, let tip, _) = c.marks[1] else { return XCTFail() }
        XCTAssertEqual(tip.y, 100, accuracy: 0.001)
        c.undo(nil); c.undo(nil)
        XCTAssertTrue(c.marks.isEmpty)
        XCTAssertFalse(c.canUndo)
        c.redo(nil)
        XCTAssertEqual(c.marks.count, 1)
        drag(c, (100, 100), (200, 104))
        XCTAssertFalse(c.canRedo)
    }

    func testTextBubble() {
        let c = canvas()
        choice.onChange = [{ c.choiceChanged() }]
        choice.tool = .text
        drag(c, (100, 100), (100, 100))
        XCTAssertNotNil(c.field)
        c.commitText() // left empty: no bubble, nothing to undo
        XCTAssertTrue(c.marks.isEmpty)
        XCTAssertFalse(c.canUndo)

        drag(c, (100, 200), (200, 220))
        c.field?.insertText("Кнопка не працює", replacementRange: NSRange(location: 0, length: 0))
        choice.color = Theme.accent
        c.commitText()
        guard case .text(let b) = c.marks[0] else { return XCTFail() }
        XCTAssertEqual(b.text, "Кнопка не працює")
        XCTAssertEqual(b.color, Theme.accent)
        XCTAssertEqual(b.tip, CGPoint(x: 100, y: 200))

        choice.color = Theme.danger
        c.press(CGPoint(x: 210, y: 230), clicks: 2)
        choice.textSize = 22
        c.commitText()
        guard case .text(let bigger) = c.marks[0] else { return XCTFail() }
        XCTAssertEqual(bigger.fontSize, 22)
        XCTAssertEqual(bigger.color, Theme.accent) // the size changed, not the colour
        c.undo(nil)

        drag(c, (210, 230), (310, 280)) // moves the body, the tail stays
        guard case .text(let moved) = c.marks[0] else { return XCTFail() }
        XCTAssertEqual(moved.position, CGPoint(x: 300, y: 270))
        XCTAssertEqual(moved.tip, b.tip)
        c.undo(nil); c.undo(nil)
        XCTAssertTrue(c.marks.isEmpty)
    }

    func testTextUsesNoSmartQuotesAndWraps() {
        var b = Bubble(tip: .zero, position: CGPoint(x: 50, y: 50), fontSize: 16, color: .red)
        let one = b.body.height
        b.text = String(repeating: "довгий текст ", count: 12)
        XCTAssertGreaterThan(b.body.height, one * 2)
        XCTAssertLessThanOrEqual(b.body.width, 344)
    }

    func testListIsNewestFirst() throws {
        let folder = FileManager.default.temporaryDirectory.appendingPathComponent(UUID().uuidString)
        defer { try? FileManager.default.removeItem(at: folder) }
        try FileManager.default.createDirectory(at: folder, withIntermediateDirectories: true)
        for n in ["snaphint_31-01-26_10-00", "snaphint_01-02-26_09-00", "snaphint_01-02-26_09-00_10", "snaphint_01-02-26_09-00_2"] {
            try Data().write(to: folder.appendingPathComponent(n + ".png"))
        }
        XCTAssertEqual(Library(folder: folder).list().map { $0.deletingPathExtension().lastPathComponent },
                       ["snaphint_01-02-26_09-00_10", "snaphint_01-02-26_09-00_2", "snaphint_01-02-26_09-00", "snaphint_31-01-26_10-00"])
    }

    func testSnapshot() throws {
        guard let dir = ProcessInfo.processInfo.environment["SNAPSHOT_DIR"] else { return }
        let c = CGContext(data: nil, width: 1400, height: 900, bitsPerComponent: 8, bytesPerRow: 0,
                          space: CGColorSpace(name: CGColorSpace.sRGB)!, bitmapInfo: CGImageAlphaInfo.premultipliedLast.rawValue)!
        c.setFillColor(CGColor(srgbRed: 0.93, green: 0.95, blue: 0.97, alpha: 1))
        c.fill(CGRect(x: 0, y: 0, width: 1400, height: 900))
        NSGraphicsContext.current = NSGraphicsContext(cgContext: c, flipped: false)
        for i in 0..<9 {
            ("Рядок \(i + 1): user\(i)@example.com, замовлення 10\(i)42" as NSString)
                .draw(at: NSPoint(x: 60, y: 800 - i * 90), withAttributes: [.font: NSFont.systemFont(ofSize: 40), .foregroundColor: NSColor.darkGray])
        }
        choice = ToolChoice()
        let canvas = CanvasView(renderer: MarkRenderer(image: c.makeImage()!, scale: 2), choice: choice)
        drag(canvas, (20, 15), (330, 50))
        choice.oval = true; choice.color = Palette.palette[2].0
        drag(canvas, (400, 60), (520, 100))
        choice.tool = .arrow; choice.color = Theme.danger
        drag(canvas, (640, 60), (500, 150))
        choice.line = true
        drag(canvas, (30, 190), (300, 190))
        choice.tool = .blur
        drag(canvas, (110, 200), (330, 235))
        choice.brush = true
        drag(canvas, (110, 265), (320, 265))
        choice.tool = .text
        drag(canvas, (300, 320), (400, 250))
        canvas.field?.insertText("Тут має бути\nінша пошта, а не ця", replacementRange: NSRange(location: 0, length: 0))

        let view = EditorView(copy: {}, saveAs: {}, delete: {})
        view.frame = CGRect(origin: .zero, size: EditorView.ideal(CGSize(width: 630, height: 405))) // 90 %
        let window = NSWindow(contentRect: view.frame, styleMask: .borderless, backing: .buffered, defer: false)
        window.appearance = NSAppearance(named: .aqua)
        window.contentView = view
        view.show(canvas, name: "snaphint_22-12-26_19-13.png")
        view.setPosition((2, 14))
        try save(view, dir, "editor-typing")
        canvas.commitText()
        try save(view, dir, "editor")
        try Library.png(canvas.renderer.render(canvas.marks)!, scale: 2).write(to: URL(fileURLWithPath: dir).appendingPathComponent("final.png"))

        let palette = Palette(choice: choice, undo: {}, redo: {})
        palette.setHistory(undo: true, redo: false)
        try save(palette.root, dir, "palette")
    }

    private func save(_ view: NSView, _ dir: String, _ name: String) throws {
        view.layoutSubtreeIfNeeded()
        let rep = NSBitmapImageRep(bitmapDataPlanes: nil, pixelsWide: Int(view.bounds.width * 2), pixelsHigh: Int(view.bounds.height * 2),
                                   bitsPerSample: 8, samplesPerPixel: 4, hasAlpha: true, isPlanar: false, colorSpaceName: .deviceRGB, bytesPerRow: 0, bitsPerPixel: 0)!
        rep.size = view.bounds.size
        view.window?.displayIfNeeded()
        view.cacheDisplay(in: view.bounds, to: rep)
        try rep.representation(using: .png, properties: [:])!.write(to: URL(fileURLWithPath: dir).appendingPathComponent(name + ".png"))
    }
}
