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

    private func meter(_ dx: CGFloat, _ dy: CGFloat, from time: Double = 10) -> ScrollMeter {
        var meter = ScrollMeter()
        for i in 0..<30 { meter.add(dx: dx, dy: dy, at: time + Double(i) / 60) }
        return meter
    }

    func testScrollMark() {
        func mark(_ dx: CGFloat, _ dy: CGFloat, _ size: CGSize) -> ScrollMark {
            let mark = ScrollMark(meter(dx, dy), in: size, at: 10.75)
            XCTAssertTrue(CGRect(origin: .zero, size: size).contains(mark.arrowBox), "\(size) \(mark.arrowBox)")
            return mark
        }
        let size = CGSize(width: 250, height: 320)
        let weak = mark(0, 2, size), strong = mark(0, 60, size), down = mark(0, -60, size), left = mark(20, 0, size), right = mark(-60, 0, size)
        XCTAssertGreaterThan(strong.arrowBox.height, weak.arrowBox.height * 2)
        XCTAssertGreaterThan(strong.arrowBox.width, weak.arrowBox.width * 1.5)
        XCTAssertGreaterThan(weak.arrowBox.minY, 160)
        XCTAssertLessThan(down.arrowBox.maxY, 160)
        XCTAssertGreaterThan(down.arrowBox.minX, 125) // right edge
        XCTAssertLessThan(left.arrowBox.maxX, 125)
        XCTAssertGreaterThan(right.arrowBox.minX, 125)
        XCTAssertLessThan(right.arrowBox.maxY, 80) // bottom
        for small in [CGSize(width: 30, height: 30), CGSize(width: 400, height: 40), CGSize(width: 40, height: 400)] {
            _ = mark(0, 60, small)
            _ = mark(60, 0, small)
        }
    }

    /// As the screen capture delivers them: video-range YCbCr, tagged BT.709.
    private func frame(_ w: Int, _ h: Int) -> CVPixelBuffer {
        var out: CVPixelBuffer?
        CVPixelBufferCreate(nil, w, h, kCVPixelFormatType_420YpCbCr8BiPlanarVideoRange, [kCVPixelBufferIOSurfacePropertiesKey: [:]] as CFDictionary, &out)
        let b = out!
        CVBufferSetAttachment(b, kCVImageBufferYCbCrMatrixKey, kCVImageBufferYCbCrMatrix_ITU_R_709_2, .shouldPropagate)
        CVBufferSetAttachment(b, kCVImageBufferColorPrimariesKey, kCVImageBufferColorPrimaries_ITU_R_709_2, .shouldPropagate)
        CVBufferSetAttachment(b, kCVImageBufferTransferFunctionKey, kCVImageBufferTransferFunction_ITU_R_709_2, .shouldPropagate)
        CVPixelBufferLockBaseAddress(b, [])
        for y in 0..<h { memset(CVPixelBufferGetBaseAddressOfPlane(b, 0)! + y * CVPixelBufferGetBytesPerRowOfPlane(b, 0), Int32(40 + 160 * y / h), w) }
        for y in 0..<h / 2 {
            let row = (CVPixelBufferGetBaseAddressOfPlane(b, 1)! + y * CVPixelBufferGetBytesPerRowOfPlane(b, 1)).assumingMemoryBound(to: UInt8.self)
            for x in 0..<w / 2 { row[x * 2] = 122; row[x * 2 + 1] = 134 }
        }
        CVPixelBufferUnlockBaseAddress(b, [])
        return b
    }

    private func pixel(_ b: CVPixelBuffer, _ x: Int, _ y: Int) -> [Int] {
        CVPixelBufferLockBaseAddress(b, .readOnly)
        defer { CVPixelBufferUnlockBaseAddress(b, .readOnly) }
        let luma = (CVPixelBufferGetBaseAddressOfPlane(b, 0)! + y * CVPixelBufferGetBytesPerRowOfPlane(b, 0)).assumingMemoryBound(to: UInt8.self)
        let chroma = (CVPixelBufferGetBaseAddressOfPlane(b, 1)! + y / 2 * CVPixelBufferGetBytesPerRowOfPlane(b, 1)).assumingMemoryBound(to: UInt8.self)
        return [Int(luma[x]), Int(chroma[x / 2 * 2]), Int(chroma[x / 2 * 2 + 1])]
    }

    /// The page stands still: the marks must move over it all the same, and go away.
    func testMarksOverAStillPicture() async throws {
        let recorder = try VideoRecorder(display: 1, area: CGRect(x: 0, y: 0, width: 200, height: 150), scale: 2, fps: 30, maxSeconds: 8)
        let still = frame(400, 300)
        recorder.begin()
        recorder.queue.sync { recorder.receive(still, at: CMClockGetTime(CMClockGetHostTimeClock())) }
        try await Task.sleep(nanoseconds: 400_000_000)
        recorder.show(VideoMarks(click: CGPoint(x: 50, y: 75)))
        try await Task.sleep(nanoseconds: 600_000_000)
        recorder.show(VideoMarks())
        try await Task.sleep(nanoseconds: 500_000_000)
        let url = try await recorder.finish()
        defer { try? FileManager.default.removeItem(at: url) }

        let asset = AVURLAsset(url: url), reader = try AVAssetReader(asset: asset)
        let track = try await asset.loadTracks(withMediaType: .video)[0]
        let output = AVAssetReaderTrackOutput(track: track, outputSettings: [kCVPixelBufferPixelFormatTypeKey as String: kCVPixelFormatType_420YpCbCr8BiPlanarVideoRange])
        reader.add(output)
        reader.startReading()
        var on: [Double] = [], last = false
        while let sample = output.copyNextSampleBuffer() {
            guard let picture = sample.imageBuffer else { continue }
            last = pixel(picture, 100, 150)[1] < 110
            if last { on.append(sample.presentationTimeStamp.seconds) }
        }
        print("MARKED \(on.count) frames, \(on.first ?? 0) to \(on.last ?? 0)")
        XCTAssertGreaterThan(on.count, 12)
        XCTAssertEqual(on.first ?? 0, 0.4, accuracy: 0.15)
        XCTAssertEqual(on.last ?? 0, 1, accuracy: 0.15)
        XCTAssertFalse(last)
    }

    func testMarksArePaintedIntoFrames() throws {
        let w = 800, h = 600, painter = MarkPainter(area: CGSize(width: 400, height: 300), width: w, height: h), source = frame(w, h)
        XCTAssertTrue(painter.paint(VideoMarks(), on: source, at: 10) === source) // nothing to draw: untouched
        let before = pixel(source, 200, 150)
        let out = painter.paint(VideoMarks(click: CGPoint(x: 100, y: 225), scroll: meter(0, 60)), on: source, at: 10.6) // 225 up is 75 down
        XCTAssertFalse(out === source)
        XCTAssertEqual(pixel(source, 200, 150), before) // the captured frame is not ours to change
        for (x, y) in [(10, 10), (400, 300), (300, 590), (200, 250), (620, 100)] { // away from the marks: same colours
            for (a, b) in zip(pixel(out, x, y), pixel(source, x, y)) { XCTAssertEqual(a, b, accuracy: 1, "\(x) \(y)") }
        }
        XCTAssertLessThan(pixel(out, 200, 150)[1], 110) // yellow disc: little blue
        XCTAssertLessThan(pixel(out, 736, 100)[1], 90)  // yellow arrow above the mouse
        XCTAssertGreaterThan(pixel(out, 720, 320)[0], pixel(source, 720, 320)[0] + 20) // white mouse
        XCTAssertEqual(pixel(out, 736, 450), pixel(source, 736, 450)) // no arrow below
        if let dir = ProcessInfo.processInfo.environment["SNAPSHOT_DIR"] {
            let image = try XCTUnwrap(CIContext().createCGImage(CIImage(cvPixelBuffer: out), from: CGRect(x: 0, y: 0, width: w, height: h)))
            try Library.png(image, scale: 2).write(to: URL(fileURLWithPath: dir).appendingPathComponent("marks.png"))
        }

        // A whole Retina display must fit into 60 frames a second.
        let big = MarkPainter(area: CGSize(width: 1280, height: 800), width: 2560, height: 1600), screen = frame(2560, 1600)
        let marks = VideoMarks(click: CGPoint(x: 100, y: 100), scroll: meter(0, 60))
        _ = big.paint(marks, on: screen, at: 10.6)
        let start = Date()
        for i in 0..<60 { _ = big.paint(marks, on: screen, at: 10.6 + Double(i) / 1000) }
        let each = Date().timeIntervalSince(start) / 60 * 1000
        print("PAINT \(each) ms")
        XCTAssertLessThan(each, 16)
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
