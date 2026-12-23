import AppKit
import XCTest
@testable import Snaphint

@MainActor
final class SnaphintTests: XCTestCase {
    /// 400×200 points at 2x; each quarter has its own colour (top left is red).
    private func testImage() -> CGImage {
        let c = CGContext(data: nil, width: 800, height: 400, bitsPerComponent: 8, bytesPerRow: 0,
                          space: CGColorSpace(name: CGColorSpace.sRGB)!, bitmapInfo: CGImageAlphaInfo.premultipliedLast.rawValue)!
        for (i, color) in [NSColor.blue, .green, .red, .yellow].enumerated() {
            c.setFillColor(color.usingColorSpace(.sRGB)!.cgColor)
            c.fill(CGRect(x: (i % 2) * 400, y: (i / 2) * 200, width: 400, height: 200))
        }
        return c.makeImage()!
    }

    private func overlay() -> OverlayView {
        OverlayView(frame: NSRect(x: 0, y: 0, width: 400, height: 200), image: testImage())
    }

    private func snapshot(_ view: NSView, _ name: String) throws {
        guard let dir = ProcessInfo.processInfo.environment["SNAPSHOT_DIR"] else { return }
        let window = NSWindow(contentRect: view.frame, styleMask: .borderless, backing: .buffered, defer: false)
        window.appearance = NSAppearance(named: .aqua)
        window.contentView = view
        view.layoutSubtreeIfNeeded()
        view.displayIfNeeded()
        CATransaction.flush()
        let c = CGContext(data: nil, width: Int(view.bounds.width * 2), height: Int(view.bounds.height * 2), bitsPerComponent: 8,
                          bytesPerRow: 0, space: CGColorSpace(name: CGColorSpace.sRGB)!, bitmapInfo: CGImageAlphaInfo.premultipliedLast.rawValue)!
        c.scaleBy(x: 2, y: 2)
        view.layer!.render(in: c)
        try Library.png(c.makeImage()!, scale: 2).write(to: URL(fileURLWithPath: dir).appendingPathComponent(name + ".png"))
    }

    func testCropIsRealPixelsFromTheRightPlace() throws {
        let view = overlay()
        var result: CGImage?
        view.onFinish = { image, _ in result = image }
        view.beginDrag(at: NSPoint(x: 150, y: 120)) // upper left quarter; AppKit's y goes up
        view.drag(to: NSPoint(x: 20, y: 180))       // dragging backwards works
        view.endDrag()
        XCTAssertFalse(view.toolbar.isHidden)
        XCTAssertEqual(view.pixels(view.confirmed!), CGRect(x: 40, y: 40, width: 260, height: 120))
        view.take()
        let image = try XCTUnwrap(result)
        XCTAssertEqual([image.width, image.height], [260, 120])
        let color = try XCTUnwrap(NSBitmapImageRep(cgImage: image).colorAt(x: 5, y: 5))
        XCTAssertGreaterThan(color.redComponent, 0.9)
        XCTAssertLessThan(color.greenComponent, 0.1)
    }

    func testClickKeepsPreviousSelectionAndDragStaysOnDisplay() {
        let view = overlay()
        view.beginDrag(at: NSPoint(x: 300, y: 100))
        view.drag(to: NSPoint(x: 900, y: -50))
        view.endDrag()
        XCTAssertEqual(view.confirmed, NSRect(x: 300, y: 0, width: 100, height: 100))
        view.beginDrag(at: NSPoint(x: 10, y: 10))
        view.endDrag()
        XCTAssertEqual(view.selection, NSRect(x: 300, y: 0, width: 100, height: 100))
        XCTAssertTrue(view.bounds.contains(view.toolbar.frame))
        view.reset()
        XCTAssertNil(view.selection)
        XCTAssertTrue(view.toolbar.isHidden)
    }

    func testCornersResizeTheSelection() throws {
        let view = overlay()
        view.beginDrag(at: NSPoint(x: 100, y: 50))
        view.drag(to: NSPoint(x: 200, y: 120))
        XCTAssertFalse(view.resizing)
        view.endDrag()
        // Each corner, grabbed 3 points off: the opposite one stays, and nothing jumps.
        for (corner, by, expected) in [
            (NSPoint(x: 200, y: 120), NSPoint(x: 20, y: 10), NSRect(x: 100, y: 50, width: 120, height: 80)),
            (NSPoint(x: 100, y: 50), NSPoint(x: -20, y: -10), NSRect(x: 80, y: 40, width: 140, height: 90)),
            (NSPoint(x: 80, y: 130), NSPoint(x: 10, y: 5), NSRect(x: 90, y: 40, width: 130, height: 95)),
            (NSPoint(x: 220, y: 40), NSPoint(x: -5, y: 5), NSRect(x: 90, y: 45, width: 125, height: 90)),
        ] {
            let grab = NSPoint(x: corner.x + 3, y: corner.y - 3)
            view.beginDrag(at: grab)
            XCTAssertTrue(view.resizing)
            XCTAssertNotNil(view.selection)
            view.drag(to: grab)
            XCTAssertEqual(view.selection, view.confirmed)
            view.drag(to: NSPoint(x: grab.x + by.x, y: grab.y + by.y))
            XCTAssertEqual(view.selection, expected) // live
            view.endDrag()
            XCTAssertEqual(view.confirmed, expected)
            XCTAssertFalse(view.toolbar.isHidden)
        }
        try snapshot(view, "handles")
        let again = overlay()
        again.beginDrag(at: NSPoint(x: 100, y: 50))
        again.drag(to: NSPoint(x: 200, y: 120))
        again.endDrag()
        again.beginDrag(at: NSPoint(x: 200, y: 120)) // past the opposite corner, and off the display
        again.drag(to: NSPoint(x: -500, y: 20))
        again.endDrag()
        XCTAssertEqual(again.confirmed, NSRect(x: 0, y: 20, width: 100, height: 30))
        again.beginDrag(at: NSPoint(x: 0, y: 20)) // squeezed to nothing: the old one comes back
        again.drag(to: NSPoint(x: 100, y: 50))
        again.endDrag()
        XCTAssertEqual(again.confirmed, NSRect(x: 0, y: 20, width: 100, height: 30))
        again.beginDrag(at: NSPoint(x: 300, y: 100)) // elsewhere: a new selection
        XCTAssertFalse(again.resizing)
    }

    func testCornerOnAnotherDisplay() {
        let left = overlay(), right = overlay()
        left.limits = NSRect(x: 0, y: 0, width: 800, height: 200)
        right.limits = NSRect(x: -400, y: 0, width: 800, height: 200)
        left.onChange = { right.mirror(left, dx: -400, dy: 0, controls: true); left.mirror(left, dx: 0, dy: 0, controls: false) }
        right.onChange = { left.mirror(right, dx: 400, dy: 0, controls: false); right.mirror(right, dx: 0, dy: 0, controls: true) }
        left.beginDrag(at: NSPoint(x: 300, y: 150))
        left.drag(to: NSPoint(x: 500, y: 50))
        left.endDrag()
        right.beginDrag(at: NSPoint(x: 100, y: 50))
        XCTAssertTrue(left.resizing)
        right.drag(to: NSPoint(x: -50, y: 40)) // back onto the left display only
        right.endDrag()
        XCTAssertEqual(left.confirmed, NSRect(x: 300, y: 40, width: 50, height: 110))
        XCTAssertFalse(left.resizing)
    }

    func testSelectionAcrossDisplays() throws {
        // Two displays side by side, 400×200 points each; the drag starts on the left one.
        let left = overlay(), right = overlay()
        left.limits = NSRect(x: 0, y: 0, width: 800, height: 200)
        left.onChange = { right.mirror(left, dx: -400, dy: 0, controls: true); left.mirror(left, dx: 0, dy: 0, controls: false) }
        left.beginDrag(at: NSPoint(x: 300, y: 150))
        left.drag(to: NSPoint(x: 500, y: 50))
        XCTAssertTrue(right.toolbar.isHidden) // still dragging
        left.endDrag()
        XCTAssertEqual(left.confirmed, NSRect(x: 300, y: 50, width: 200, height: 100))
        XCTAssertEqual(right.confirmed, NSRect(x: -100, y: 50, width: 200, height: 100))
        XCTAssertTrue(left.toolbar.isHidden)
        XCTAssertFalse(right.toolbar.isHidden)
        XCTAssertTrue(right.bounds.contains(right.toolbar.frame))

        // Across displays only a screenshot: no video from the button or the R key.
        var taken: [Bool] = []
        right.spans = { $0.minX < 0 }
        right.crop = { _ in self.testImage() }
        right.onFinish = { _, video in taken.append(video) }
        right.mirror(left, dx: -400, dy: 0, controls: true)
        XCTAssertFalse(right.toolbar.buttons[1].isEnabled)
        right.take(video: true)
        XCTAssertEqual(taken, [])
        right.take()
        XCTAssertEqual(taken, [false])
        right.reset()
        right.beginDrag(at: NSPoint(x: 50, y: 50))
        right.drag(to: NSPoint(x: 150, y: 150))
        right.endDrag()
        XCTAssertTrue(right.toolbar.buttons[1].isEnabled)
        right.take(video: true)
        XCTAssertEqual(taken, [false, true])
    }

    func testStitchedPicture() throws {
        // Left: Retina, 400×200 points. Right: 1x, 200×100 points, standing 50 points higher than the left one's bottom.
        let c = CGContext(data: nil, width: 200, height: 100, bitsPerComponent: 8, bytesPerRow: 0,
                          space: CGColorSpace(name: CGColorSpace.sRGB)!, bitmapInfo: CGImageAlphaInfo.noneSkipLast.rawValue)!
        c.setFillColor(CGColor(srgbRed: 1, green: 1, blue: 1, alpha: 1))
        c.fill(CGRect(x: 0, y: 0, width: 200, height: 100))
        let parts = [(image: testImage(), frame: CGRect(x: 0, y: 0, width: 400, height: 200)),
                     (image: c.makeImage()!, frame: CGRect(x: 400, y: 50, width: 200, height: 100))]
        let image = try XCTUnwrap(Stitch.image(parts, area: CGRect(x: 300, y: 0, width: 200, height: 200), scale: 2))
        XCTAssertEqual([image.width, image.height], [400, 400])
        let rep = NSBitmapImageRep(cgImage: image)
        func at(_ x: Int, _ y: Int) -> [Int] {
            let c = rep.colorAt(x: x, y: y)!
            return [c.redComponent, c.greenComponent, c.blueComponent].map { Int($0.rounded()) }
        }
        XCTAssertEqual(at(199, 10), [1, 1, 0]) // top right quarter of the left display: yellow
        XCTAssertEqual(at(200, 99), [0, 0, 0]) // above the right display
        XCTAssertEqual(at(200, 100), [1, 1, 1])
        XCTAssertEqual(at(200, 299), [1, 1, 1])
        XCTAssertEqual(at(200, 300), [0, 0, 0])
    }

    func testButtonsAreWhereTheSelectionIs() {
        let frames = [NSRect(x: 0, y: 0, width: 1280, height: 800), NSRect(x: -1920, y: 0, width: 1920, height: 1080)]
        let both = NSRect(x: -100, y: 100, width: 300, height: 300)
        XCTAssertEqual(OverlayController.home(NSPoint(x: -100, y: 100), both, frames), 1)
        XCTAssertEqual(OverlayController.home(NSPoint(x: 200, y: 400), both, frames), 0)
        // A click on the other display brings the old selection back: the buttons stay with it.
        XCTAssertEqual(OverlayController.home(NSPoint(x: -900, y: 500), NSRect(x: 10, y: 10, width: 50, height: 50), frames), 0)
        // Dragged exactly to the shared edge.
        XCTAssertEqual(OverlayController.home(NSPoint(x: 0, y: 300), NSRect(x: 0, y: 100, width: 200, height: 200), frames), 0)
        XCTAssertEqual(OverlayController.home(NSPoint(x: -5, y: 5), nil, frames), 1)
    }

    func testNothingIsTakenWithoutSelection() {
        let view = overlay()
        view.onFinish = { _, _ in XCTFail("no selection yet") }
        view.take()
    }

    func testHotkey() throws {
        let store = try XCTUnwrap(UserDefaults(suiteName: "snaphint-test-\(UUID().uuidString)"))
        XCTAssertEqual(KeyCombo.load(store), .standard)
        XCTAssertEqual(KeyCombo.standard.text, "⇧⌘2")
        XCTAssertEqual(KeyCombo.standard.menuKey, "2")
        let combo = KeyCombo(key: 100, modifiers: [.command, .option]) // F8
        combo.save(store)
        XCTAssertEqual(KeyCombo.load(store), combo)
        XCTAssertEqual(combo.text, "⌥⌘F8")
        KeyCombo(key: 12, modifiers: [.shift]).save(store) // broken setting
        XCTAssertEqual(KeyCombo.load(store), .standard)
        XCTAssertFalse(KeyCombo.standard.isSystem) // free by default
        XCTAssertFalse(KeyCombo.standard.isScreenshot)
        XCTAssertTrue(KeyCombo(key: 21, modifiers: [.command, .shift]).isScreenshot) // ⇧⌘4
        XCTAssertFalse(KeyCombo(key: 12, modifiers: [.control, .shift]).isSystem)
        XCTAssertFalse(KeyCombo(key: 49, modifiers: [.command]).isScreenshot) // Spotlight stays refused

        let window = HotkeyWindow(.standard)
        var result: KeyCombo?? = .none
        window.onDone = { result = .some($0) }
        window.press(nil, [.control])
        window.press(0, [.shift]) // ⇧A isn't enough
        window.press(36, [])
        XCTAssertTrue(result == nil)
        window.press(0, [.control, .capsLock])
        try snapshot(window.view, "hotkey")
        window.press(36, [])
        XCTAssertEqual(result, .some(KeyCombo(key: 0, modifiers: [.control])))
    }

    func testMenu() throws {
        let menu = AppDelegate().makeMenu()
        let settings = try XCTUnwrap(menu.items.compactMap(\.submenu).first)
        let about = try XCTUnwrap(settings.items.last), version = menu.items[menu.items.count - 2]
        XCTAssertEqual(about.title, Loc.s("Про програму", "About app"))
        for item in [about, version] {
            XCTAssertNotNil(item.image)
            XCTAssertEqual(item.action, NSSelectorFromString("openAbout"))
            XCTAssertTrue(item.target is AppDelegate?)
        }
        XCTAssertTrue(version.title.hasPrefix("Snaphint "))
        XCTAssertEqual(AppDelegate.aboutPage.absoluteString, Loc.s("https://bazhanka.app/about/snaphint", "https://bazhanka.app/en/about/snaphint"))
        // Every line has an icon and does something.
        for item in menu.items + settings.items where !item.isSeparatorItem {
            XCTAssertNotNil(item.image, item.title)
            XCTAssertTrue(item.action != nil || item.submenu != nil, item.title)
        }
    }

    func testLoginItemNeedsAPermanentPlace() {
        XCTAssertTrue(LoginItem.isTemporary("/Volumes/Snaphint 0.1.311/Snaphint.app"))
        XCTAssertTrue(LoginItem.isTemporary("/private/var/folders/x/T/AppTranslocation/1/d/Snaphint.app"))
        XCTAssertFalse(LoginItem.isTemporary("/Applications/Snaphint.app"))
    }

    func testNamesAndPNG() throws {
        let folder = FileManager.default.temporaryDirectory.appendingPathComponent(UUID().uuidString)
        defer { try? FileManager.default.removeItem(at: folder) }
        let library = Library(folder: folder)
        let date = DateComponents(calendar: .init(identifier: .gregorian), year: 2026, month: 12, day: 22, hour: 9, minute: 5).date!
        let png = try Library.png(testImage(), scale: 2)
        let names = try (0..<3).map { _ in try library.save(png: png, at: date).lastPathComponent }
        XCTAssertEqual(names, ["snaphint_22-12-26_09-05.png", "snaphint_22-12-26_09-05_2.png", "snaphint_22-12-26_09-05_3.png"])
        let rep = try XCTUnwrap(NSBitmapImageRep(data: png))
        XCTAssertEqual([rep.pixelsWide, rep.pixelsHigh], [800, 400])
        XCTAssertEqual(rep.size.width, 400, accuracy: 0.5) // 144 dpi
    }

    func testSnapshots() throws {
        let start = OverlayView(frame: NSRect(x: 0, y: 0, width: 640, height: 320), image: testImage())
        try snapshot(start, "hint")
        let view = OverlayView(frame: NSRect(x: 0, y: 0, width: 640, height: 320), image: testImage())
        view.beginDrag(at: NSPoint(x: 120, y: 240))
        view.drag(to: NSPoint(x: 480, y: 90))
        view.endDrag()
        try snapshot(view, "selected")
        if let dir = ProcessInfo.processInfo.environment["SNAPSHOT_DIR"] {
            let icon = MenuBarIcon.make()
            let c = CGContext(data: nil, width: 288, height: 288, bitsPerComponent: 8, bytesPerRow: 0,
                              space: CGColorSpace(name: CGColorSpace.sRGB)!, bitmapInfo: CGImageAlphaInfo.premultipliedLast.rawValue)!
            c.setFillColor(.white); c.fill(CGRect(x: 0, y: 0, width: 288, height: 288))
            NSGraphicsContext.current = NSGraphicsContext(cgContext: c, flipped: false)
            icon.draw(in: NSRect(x: 0, y: 0, width: 288, height: 288))
            try Library.png(c.makeImage()!, scale: 1).write(to: URL(fileURLWithPath: dir).appendingPathComponent("menubar.png"))
        }
    }
}
