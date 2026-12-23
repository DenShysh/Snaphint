import AppKit
import XCTest
@testable import Snaphint

@MainActor
final class GalleryTests: XCTestCase, CardDelegate {
    private var folder: URL!
    private var library: Library!
    private var opened: [String] = []

    override func setUp() async throws {
        folder = FileManager.default.temporaryDirectory.appendingPathComponent(UUID().uuidString)
        library = Library(folder: folder)
    }

    override func tearDown() async throws { try? FileManager.default.removeItem(at: folder) }

    func open(_ item: GalleryItem) { opened.append(item.name) }
    func copy(_ item: GalleryItem) {}
    func copyLink(_ item: GalleryItem) { opened.append("link " + (item.window?.url ?? "")) }
    func reveal(_ item: GalleryItem) {}
    func delete(_ item: GalleryItem) {}

    private func image(_ w: Int, _ h: Int, _ hue: CGFloat) throws -> Data {
        let c = CGContext(data: nil, width: w, height: h, bitsPerComponent: 8, bytesPerRow: 0,
                          space: CGColorSpace(name: CGColorSpace.sRGB)!, bitmapInfo: CGImageAlphaInfo.premultipliedLast.rawValue)!
        c.setFillColor(NSColor(hue: hue, saturation: 0.3, brightness: 0.95, alpha: 1).cgColor)
        c.fill(CGRect(x: 0, y: 0, width: w, height: h))
        c.setFillColor(NSColor.red.usingColorSpace(.sRGB)!.cgColor)
        c.fill(CGRect(x: 0, y: h - 20, width: w, height: 20)) // a red strip along the top
        return try Library.png(c.makeImage()!, scale: 2)
    }

    private func date(_ minute: Int) -> Date {
        DateComponents(calendar: .init(identifier: .gregorian), year: 2026, month: 12, day: 22, hour: 10, minute: minute).date!
    }

    private func window(_ id: Int, _ app: String, _ r: CGRect, own: Bool = false) -> WindowSnapshot.Window {
        .init(id: id, app: app, title: app + " title", bounds: r, own: own)
    }

    func testWindowNaming() {
        let screen = CGRect(x: 0, y: 0, width: 1000, height: 800)
        let snapshot = WindowSnapshot(windows: [window(1, "Telegram", CGRect(x: 0, y: 0, width: 300, height: 800)), window(2, "Chrome", screen),
                                                window(3, "Hidden", screen)], active: 1)
        let both = snapshot.resolve(CGRect(x: 100, y: 0, width: 800, height: 400))
        XCTAssertEqual(both?.app, "Telegram") // active wins over larger
        XCTAssertEqual(both?.others, ["Chrome: Chrome title"])
        XCTAssertEqual(snapshot.resolve(CGRect(x: 400, y: 0, width: 200, height: 200)), WindowInfo(app: "Chrome", title: "Chrome title"))
        let own = WindowSnapshot(windows: [window(9, "Snaphint", screen, own: true), window(2, "Chrome", screen)], active: nil)
        XCTAssertNil(own.resolve(CGRect(x: 0, y: 0, width: 100, height: 100)))
        XCTAssertEqual(["Google Chrome", "Microsoft Word", "zoom.us", "Visual Studio Code", "Telegram"].map(WindowInfo.shortName),
                       ["Chrome", "Word", "Zoom", "VSCode", "Telegram"])
    }

    func testIndexRoundTrip() throws {
        let info = WindowInfo(app: "Chrome", title: "Вхід\tі логін", others: ["Telegram: Чат", "Slack"])
        let first = try library.save(png: image(40, 40, 0), at: date(1), window: info)
        let second = try library.save(png: image(40, 40, 0), at: date(1), window: info)
        XCTAssertEqual([first, second].map(\.lastPathComponent), ["snaphint_22-12-26_10-01_Chrome.png", "snaphint_22-12-26_10-01_Chrome_2.png"])
        XCTAssertEqual(library.windows()[first.lastPathComponent], WindowInfo(app: "Chrome", title: "Вхід і логін", others: ["Telegram: Чат", "Slack"]))
        XCTAssertEqual(library.list().map(\.lastPathComponent), [second, first].map(\.lastPathComponent))
        XCTAssertEqual(library.list(oldestFirst: true).first?.lastPathComponent, first.lastPathComponent)
        XCTAssertEqual(library.windows().count, 2)
    }

    private func texts(_ png: Data) -> [String: String] {
        var result: [String: String] = [:], at = 8
        while at + 12 <= png.count {
            let length = png[at..<at + 4].reduce(0) { $0 << 8 | Int($1) }
            if png[at + 4..<at + 8].elementsEqual("iTXt".utf8) {
                let body = png[at + 8..<at + 8 + length], end = body.firstIndex(of: 0)!
                result[String(decoding: body[..<end], as: UTF8.self)] = String(decoding: body[(end + 5)...], as: UTF8.self)
            }
            at += 12 + length
        }
        return result
    }

    func testPageAddress() throws {
        XCTAssertEqual(["shop.ua/cart?id=1", " https://a.b/c ", "localhost:3000", "qa checklist", "", "chrome://settings", "about:blank", "test"].map(PageAddress.normalize),
                       ["https://shop.ua/cart?id=1", "https://a.b/c", "http://localhost:3000", nil, nil, nil, nil, nil])
        XCTAssertEqual(["https://www.shop.ua/", "http://a.b/c"].map(PageAddress.short), ["shop.ua", "a.b/c"])
        XCTAssertEqual(["com.google.Chrome", "company.thebrowser.Browser", "com.apple.Safari", "ru.keepcoder.Telegram", nil].map(PageAddress.isBrowser), [true, true, true, false, false])

        let screen = CGRect(x: 0, y: 0, width: 1000, height: 800)
        let snapshot = WindowSnapshot(windows: [window(1, "Telegram", CGRect(x: 0, y: 0, width: 300, height: 800)), window(2, "Chrome", screen)], active: nil)
        let urls = [2: "https://shop.ua/cart"]
        XCTAssertEqual(snapshot.resolve(CGRect(x: 400, y: 0, width: 300, height: 300), addresses: urls)?.url, "https://shop.ua/cart")
        XCTAssertEqual(snapshot.resolve(CGRect(x: 0, y: 0, width: 200, height: 300), addresses: urls)?.url, "") // of the main window only

        let info = WindowInfo(app: "Chrome", title: "Кошик", url: "https://www.shop.ua/cart/")
        let url = try library.save(png: image(300, 200, 0), at: date(5), window: info)
        XCTAssertEqual(texts(try Data(contentsOf: url))["URL"], info.url)
        let item = GalleryItem(url: url, stamp: Date(), window: library.windows()[url.lastPathComponent])
        XCTAssertTrue(item.matches("shop.ua/CART"))
        let card = CardItemView()
        card.frame = NSRect(x: 0, y: 0, width: 312, height: 220)
        card.show(item, delegate: self)
        card.layoutSubtreeIfNeeded()
        XCTAssertFalse(card.link.isHidden)
        XCTAssertEqual(card.link.text, "shop.ua/cart")
        card.link.button.performClick(nil)
        XCTAssertEqual(opened, ["link https://www.shop.ua/cart/"]) // copies, doesn't open
        XCTAssertNil(card.toolTip)
        card.show(GalleryItem(url: url, stamp: Date(), window: nil), delegate: self)
        XCTAssertTrue(card.link.isHidden)
    }

    func testWindowInfoIsInsideThePNG() throws {
        let plain = try image(40, 40, 0)
        let url = try library.save(png: plain, at: date(3), window: WindowInfo(app: "Chrome", title: "Кошик", others: ["Telegram: Чат", "Slack"]))
        let expected = ["Software": "Snaphint; Chrome", "Title": "Кошик", "Windows": "Telegram: Чат\nSlack"]
        XCTAssertEqual(texts(try Data(contentsOf: url)), expected)
        try library.update(url, png: image(40, 40, 0.5)) // editing keeps it
        let saved = try Data(contentsOf: url)
        XCTAssertEqual(texts(saved), expected)
        let rep = try XCTUnwrap(NSBitmapImageRep(data: saved))
        XCTAssertEqual([rep.pixelsWide, rep.pixelsHigh], [40, 40])
        XCTAssertEqual(rep.size.width, 20, accuracy: 0.5) // still 144 dpi
        if let dir = ProcessInfo.processInfo.environment["SNAPSHOT_DIR"] { try saved.write(to: URL(fileURLWithPath: dir).appendingPathComponent("meta.png")) }

        XCTAssertTrue(texts(PngText.strip(saved)).isEmpty) // what goes to the clipboard
        XCTAssertEqual(PngText.strip(PngText.insert(WindowInfo(app: "A"), into: plain)), PngText.strip(plain))
        XCTAssertEqual(PngText.insert(WindowInfo(app: "A"), into: Data("no png".utf8)), Data("no png".utf8))
        XCTAssertEqual(try Data(contentsOf: library.save(png: plain, at: date(4))), plain) // no window, nothing added
    }

    func testThumbnailShowsTheTopOfATallImage() throws {
        let url = try library.save(png: image(300, 3000, 0.6), at: date(2))
        let thumb = try XCTUnwrap(Thumbnails.make(url))
        XCTAssertEqual(CGFloat(thumb.height) / CGFloat(thumb.width), Thumbnails.aspect, accuracy: 0.01)
        let top = try XCTUnwrap(NSBitmapImageRep(cgImage: thumb).colorAt(x: thumb.width / 2, y: 2))
        XCTAssertLessThan(top.greenComponent, 0.3)
    }

    func testSearchAndLayout() throws {
        let sizes = [(1200, 800), (400, 1800), (2400, 300), (120, 80), (900, 600), (1000, 1000), (800, 500)]
        for (i, (w, h)) in sizes.enumerated() {
            let info = i == 1 ? WindowInfo(app: "Telegram", title: "Баг у кошику") : WindowInfo(app: "Chrome", title: "Магазин")
            _ = try library.save(png: image(w, h, CGFloat(i) / 7), at: date(i), window: info)
        }
        let windows = library.windows()
        let items = library.list().map { GalleryItem(url: $0, stamp: .distantPast, window: windows[$0.lastPathComponent]) }
        let view = GalleryView(frame: NSRect(x: 0, y: 0, width: 994, height: 640))
        view.delegate = self
        let host = NSWindow(contentRect: view.frame, styleMask: .borderless, backing: .buffered, defer: false)
        host.appearance = NSAppearance(named: .aqua)
        host.contentView = view
        view.setItems(items)
        view.layoutSubtreeIfNeeded()
        RunLoop.current.run(until: Date().addingTimeInterval(0.8)) // previews

        let cards = view.grid.visibleItems().compactMap { $0 as? CardItem }
        XCTAssertGreaterThanOrEqual(cards.count, 6)
        XCTAssertEqual(Set(cards.prefix(6).map { $0.view.frame.minX }).count, 3) // three columns
        cards.first { $0.card.item?.name == items[1].name }?.card.setHovered(true)
        XCTAssertEqual(view.hoveredItem?.name, items[1].name)
        if let dir = ProcessInfo.processInfo.environment["SNAPSHOT_DIR"] {
            let rep = NSBitmapImageRep(bitmapDataPlanes: nil, pixelsWide: 1988, pixelsHigh: 1280, bitsPerSample: 8, samplesPerPixel: 4,
                                       hasAlpha: true, isPlanar: false, colorSpaceName: .deviceRGB, bytesPerRow: 0, bitsPerPixel: 0)!
            rep.size = view.bounds.size
            host.displayIfNeeded()
            view.cacheDisplay(in: view.bounds, to: rep)
            try rep.representation(using: .png, properties: [:])!.write(to: URL(fileURLWithPath: dir).appendingPathComponent("gallery.png"))
        }

        view.search.stringValue = "КОШИКУ"
        view.filter()
        XCTAssertEqual(view.shown.map(\.name), ["snaphint_22-12-26_10-01_Telegram"])
        view.search.stringValue = "немає такого"
        view.filter()
        XCTAssertTrue(view.shown.isEmpty)
    }
}
