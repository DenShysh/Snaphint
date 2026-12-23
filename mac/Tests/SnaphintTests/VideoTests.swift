import AVFoundation
import AppKit
import XCTest
@testable import Snaphint

@MainActor
final class VideoTests: XCTestCase {
    private func buffer(_ w: Int, _ h: Int, _ level: UInt8) -> CVPixelBuffer {
        var out: CVPixelBuffer?
        CVPixelBufferCreate(nil, w, h, kCVPixelFormatType_32BGRA, [kCVPixelBufferIOSurfacePropertiesKey: [:]] as CFDictionary, &out)
        CVPixelBufferLockBaseAddress(out!, [])
        memset(CVPixelBufferGetBaseAddress(out!)!, Int32(level), CVPixelBufferGetDataSize(out!))
        CVPixelBufferUnlockBaseAddress(out!, [])
        return out!
    }

    private func sample(_ seconds: Double = 1, w: Int = 640, h: Int = 360) async throws -> URL {
        let url = FileManager.default.temporaryDirectory.appendingPathComponent("snaphint-test-\(UUID().uuidString).mp4")
        let writer = try VideoWriter(url: url, width: w, height: h, fps: 30)
        let zero = CMTime(seconds: 1000, preferredTimescale: 600)
        try writer.begin(at: zero)
        for i in 0..<Int(seconds * 30) {
            writer.append(buffer(w, h, UInt8(60 + i * 4 % 160)), at: zero + CMTime(value: CMTimeValue(i), timescale: 30))
            try await Task.sleep(nanoseconds: 4_000_000)
        }
        XCTAssertGreaterThan(writer.frames, Int(seconds * 15))
        writer.append(buffer(w, h, 0), at: zero) // out of order: ignored
        try await writer.finish(at: zero + CMTime(seconds: seconds, preferredTimescale: 600))
        return url
    }

    func testFileHasRightSizeLengthAndCodec() async throws {
        let url = try await sample()
        defer { try? FileManager.default.removeItem(at: url) }
        let asset = AVURLAsset(url: url)
        let length = try await asset.load(.duration).seconds
        XCTAssertEqual(length, 1, accuracy: 0.05)
        let size = await VideoController.pixels(of: url)
        XCTAssertEqual(size, CGSize(width: 640, height: 360))
        let track = try await asset.loadTracks(withMediaType: .video)[0]
        let format = try await track.load(.formatDescriptions)[0]
        XCTAssertEqual(format.mediaSubType, .h264)
        XCTAssertNotNil(Thumbnails.make(url))
    }

    func testSizesAreEvenAndFitTheEncoder() throws {
        let small = try VideoRecorder(display: 1, area: CGRect(x: 0, y: 0, width: 100.5, height: 51), scale: 2, fps: 30, maxSeconds: 8)
        XCTAssertEqual([small.width, small.height], [200, 102])
        let huge = try VideoRecorder(display: 1, area: CGRect(x: 0, y: 0, width: 2560, height: 1440), scale: 2, fps: 30, maxSeconds: 8)
        XCTAssertEqual([huge.width, huge.height], [4096, 2304])
    }

    func testLibraryKeepsVideosWithScreenshots() async throws {
        let folder = FileManager.default.temporaryDirectory.appendingPathComponent(UUID().uuidString)
        defer { try? FileManager.default.removeItem(at: folder) }
        let library = Library(folder: folder)
        let date = DateComponents(calendar: .init(identifier: .gregorian), year: 2026, month: 12, day: 23, hour: 14, minute: 0).date!
        let url = try library.save(video: try await sample(0.5), at: date, window: WindowInfo(app: "Chrome", title: "Кошик"))
        XCTAssertEqual(url.lastPathComponent, "snaphint_23-12-26_14-00_Chrome.mp4")
        XCTAssertEqual(library.list(videos: true).count, 1)
        XCTAssertTrue(library.list().isEmpty) // the editor never opens a video
        XCTAssertEqual(library.windows()[url.lastPathComponent]?.title, "Кошик")
    }

    func testScrollMeter() {
        var meter = ScrollMeter()
        XCTAssertFalse(meter.isOn(at: 100))
        meter.add(dx: 0, dy: 16, at: 100) // one notch
        XCTAssertEqual(meter.direction, .up)
        XCTAssertLessThan(meter.strength, 0.1)
        for i in 1...30 { meter.add(dx: 3, dy: -60, at: 100 + Double(i) / 60) } // a strong swipe the other way
        XCTAssertEqual(meter.direction, .down)
        XCTAssertGreaterThan(meter.strength, 0.9)
        XCTAssertTrue(meter.isOn(at: 100.9))
        XCTAssertFalse(meter.isOn(at: 101.01))
        meter.add(dx: -20, dy: 2, at: 102)
        XCTAssertEqual(meter.direction, .right)
        meter.add(dx: 20, dy: 0, at: 102.02)
        XCTAssertEqual(meter.direction, .left)
    }

    func testScrollMark() throws {
        func mark(_ dx: CGFloat, _ dy: CGFloat, _ size: NSSize) -> ScrollMarkView {
            var meter = ScrollMeter()
            for i in 0..<30 { meter.add(dx: dx, dy: dy, at: 10 + Double(i) / 60) }
            let view = ScrollMarkView(frame: NSRect(origin: .zero, size: size))
            view.show(meter, at: 10.75)
            XCTAssertTrue(view.isShown)
            XCTAssertTrue(view.bounds.contains(view.arrowBox), "\(size) \(view.arrowBox)")
            return view
        }
        let size = NSSize(width: 250, height: 320)
        let weak = mark(0, 2, size), strong = mark(0, 60, size), down = mark(0, -60, size), left = mark(20, 0, size), right = mark(-60, 0, size)
        XCTAssertGreaterThan(strong.arrowBox.height, weak.arrowBox.height * 2)
        XCTAssertGreaterThan(strong.arrowBox.width, weak.arrowBox.width * 1.5)
        XCTAssertGreaterThan(weak.arrowBox.minY, 160)
        XCTAssertLessThan(down.arrowBox.maxY, 160)
        XCTAssertGreaterThan(down.arrowBox.minX, 125) // right edge
        XCTAssertLessThan(left.arrowBox.maxX, 125)
        XCTAssertGreaterThan(right.arrowBox.minX, 125)
        XCTAssertLessThan(right.arrowBox.maxY, 80) // bottom
        for small in [NSSize(width: 30, height: 30), NSSize(width: 400, height: 40), NSSize(width: 40, height: 400)] {
            _ = mark(0, 60, small)
            _ = mark(60, 0, small)
        }
        var idle = ScrollMeter()
        idle.add(dx: 0, dy: 5, at: 1)
        weak.show(idle, at: 1.6)
        XCTAssertFalse(weak.isShown)
        weak.show(idle, at: 1.1)

        guard let dir = ProcessInfo.processInfo.environment["SNAPSHOT_DIR"] else { return }
        let views = [weak, strong, down, left, right], c = CGContext(data: nil, width: 1300 * 2, height: 640, bitsPerComponent: 8, bytesPerRow: 0,
                          space: CGColorSpace(name: CGColorSpace.sRGB)!, bitmapInfo: CGImageAlphaInfo.premultipliedLast.rawValue)!
        c.scaleBy(x: 2, y: 2)
        for (i, view) in views.enumerated() {
            c.setFillColor(CGColor(gray: i % 2 == 0 ? 1 : 0.12, alpha: 1))
            c.fill(CGRect(x: i * 260, y: 0, width: 250, height: 320))
            c.saveGState()
            c.translateBy(x: CGFloat(i * 260), y: 0)
            view.layer!.render(in: c)
            c.restoreGState()
        }
        try Library.png(c.makeImage()!, scale: 2).write(to: URL(fileURLWithPath: dir).appendingPathComponent("scroll.png"))
    }

    func testTimeFormat() {
        XCTAssertEqual([0, 7.96, 8, 65.25].map(VideoView.format), ["0:00.0", "0:07.9", "0:08.0", "1:05.2"])
    }

    func testVideoWindowSnapshot() async throws {
        guard let dir = ProcessInfo.processInfo.environment["SNAPSHOT_DIR"] else { return }
        let url = try await sample()
        defer { try? FileManager.default.removeItem(at: url) }
        let view = VideoView(url: url, pixels: CGSize(width: 640, height: 360), copy: {}, saveAs: {}, delete: {})
        view.frame = CGRect(origin: .zero, size: VideoView.ideal(CGSize(width: 640, height: 360)))
        let window = NSWindow(contentRect: view.frame, styleMask: .borderless, backing: .buffered, defer: false)
        window.isReleasedWhenClosed = false
        window.appearance = NSAppearance(named: .aqua)
        window.contentView = view
        for _ in 0..<40 where view.duration == 0 { try await Task.sleep(nanoseconds: 50_000_000) }
        XCTAssertEqual(view.duration, 1, accuracy: 0.05)
        view.togglePause()
        view.step(0.5)
        try await Task.sleep(nanoseconds: 400_000_000)
        XCTAssertEqual(view.player.currentTime().seconds, 0.5, accuracy: 0.05)
        view.layoutSubtreeIfNeeded()
        let rep = NSBitmapImageRep(bitmapDataPlanes: nil, pixelsWide: Int(view.bounds.width * 2), pixelsHigh: Int(view.bounds.height * 2), bitsPerSample: 8,
                                   samplesPerPixel: 4, hasAlpha: true, isPlanar: false, colorSpaceName: .deviceRGB, bytesPerRow: 0, bitsPerPixel: 0)!
        rep.size = view.bounds.size
        window.displayIfNeeded()
        view.cacheDisplay(in: view.bounds, to: rep)
        try rep.representation(using: .png, properties: [:])!.write(to: URL(fileURLWithPath: dir).appendingPathComponent("video.png"))
        view.stop()
    }

    /// Real capture of a small window of our own. Runs only on request and with the Screen Recording permission.
    func testLiveRecording() async throws {
        guard ProcessInfo.processInfo.environment["LIVE"] != nil else { throw XCTSkip("LIVE not set") }
        guard CGPreflightScreenCaptureAccess() else { throw XCTSkip("no Screen Recording permission") }
        let screen = NSScreen.screens[0]
        let window = NSWindow(contentRect: NSRect(x: 100, y: 200, width: 300, height: 200), styleMask: .borderless, backing: .buffered, defer: false)
        window.isReleasedWhenClosed = false
        window.level = .screenSaver
        window.backgroundColor = .systemGreen
        window.orderFrontRegardless()
        defer { window.close() }
        let area = CGRect(x: 100, y: screen.frame.height - 400, width: 300, height: 200)
        let recorder = try VideoRecorder(display: screen.displayID, area: area, scale: screen.backingScaleFactor, fps: 30, maxSeconds: 8)
        try await recorder.prepare(hiding: [])
        try await Task.sleep(nanoseconds: 500_000_000)
        recorder.begin()
        for i in 0..<30 {
            window.backgroundColor = i % 2 == 0 ? .systemBlue : .systemGreen
            try await Task.sleep(nanoseconds: 33_000_000)
        }
        try await Task.sleep(nanoseconds: 1_000_000_000) // still picture
        let url = try await recorder.finish()
        defer { try? FileManager.default.removeItem(at: url) }
        let length = try await AVURLAsset(url: url).load(.duration).seconds
        print("LIVE length \(length)")
        XCTAssertGreaterThan(length, 1.9)
    }
}
