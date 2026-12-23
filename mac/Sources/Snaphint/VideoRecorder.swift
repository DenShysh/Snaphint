import AVFoundation
import ScreenCaptureKit

/// Writes frames to an H.264 MP4. Calls must come from one queue.
final class VideoWriter {
    let url: URL
    private let writer: AVAssetWriter
    private let input: AVAssetWriterInput
    private let adaptor: AVAssetWriterInputPixelBufferAdaptor
    private(set) var last = CMTime.invalid
    private(set) var frames = 0, dropped = 0

    init(url: URL, width: Int, height: Int, fps: Int) throws {
        self.url = url
        writer = try AVAssetWriter(outputURL: url, fileType: .mp4)
        writer.shouldOptimizeForNetworkUse = true // plays in a browser before it is fully loaded
        // Screen content needs a generous bitrate to keep small text sharp while scrolling.
        let bitrate = min(40_000_000, max(4_000_000, Int(Double(width * height * fps) * 0.15)))
        input = AVAssetWriterInput(mediaType: .video, outputSettings: [
            AVVideoCodecKey: AVVideoCodecType.h264, AVVideoWidthKey: width, AVVideoHeightKey: height,
            AVVideoColorPropertiesKey: [
                AVVideoColorPrimariesKey: AVVideoColorPrimaries_ITU_R_709_2,
                AVVideoTransferFunctionKey: AVVideoTransferFunction_ITU_R_709_2,
                AVVideoYCbCrMatrixKey: AVVideoYCbCrMatrix_ITU_R_709_2,
            ],
            AVVideoCompressionPropertiesKey: [
                AVVideoAverageBitRateKey: bitrate, AVVideoProfileLevelKey: AVVideoProfileLevelH264HighAutoLevel,
                AVVideoExpectedSourceFrameRateKey: fps, AVVideoAllowFrameReorderingKey: false,
                AVVideoMaxKeyFrameIntervalDurationKey: 1, // quick jumps along the timeline
            ] as [String: Any],
        ])
        input.expectsMediaDataInRealTime = true
        adaptor = AVAssetWriterInputPixelBufferAdaptor(assetWriterInput: input, sourcePixelBufferAttributes: nil)
        writer.add(input)
    }

    func begin(at time: CMTime) throws {
        guard writer.startWriting() else { throw writer.error ?? CocoaError(.fileWriteUnknown) }
        writer.startSession(atSourceTime: time)
    }

    /// A frame that comes while the encoder is busy is dropped; timing never shifts.
    func append(_ buffer: CVPixelBuffer, at time: CMTime) {
        if last.isValid, time <= last { return }
        guard input.isReadyForMoreMediaData, adaptor.append(buffer, withPresentationTime: time) else { dropped += 1; return }
        last = time
        frames += 1
    }

    func finish(at end: CMTime) async throws {
        guard writer.status == .writing else { throw writer.error ?? CocoaError(.fileWriteUnknown) }
        input.markAsFinished()
        writer.endSession(atSourceTime: end)
        await writer.finishWriting()
        if writer.status != .completed { throw writer.error ?? CocoaError(.fileWriteUnknown) }
    }

    func cancel() {
        if writer.status == .writing { writer.cancelWriting() }
        try? FileManager.default.removeItem(at: url)
    }
}

/// Records part of a display with the mouse cursor, clicks and scrolling. All state lives on `queue`.
final class VideoRecorder: NSObject, SCStreamOutput, SCStreamDelegate, @unchecked Sendable {
    /// What H.264 encoders take; a larger area is scaled down.
    static let maxWidth: CGFloat = 4096, maxHeight: CGFloat = 2304

    let width: Int, height: Int
    private let display: CGDirectDisplayID
    private let source: CGRect // points inside the display, origin at the top left
    private let fps: Int
    private let maxLength: CMTime
    private let writer: VideoWriter
    private let painter: MarkPainter
    let queue = DispatchQueue(label: "Snaphint video", qos: .userInteractive)
    private var stream: SCStream?
    private var heartbeat: DispatchSourceTimer?
    private var latest: CVPixelBuffer?
    private var marks = VideoMarks()
    private var marked = false // the last written frame has marks
    private var wanted = false, stopped = false
    private var started = CMTime.invalid
    private var failure: Error?

    /// - Parameter area: points inside the display, origin at the top left.
    init(display: CGDirectDisplayID, area: CGRect, scale: CGFloat, fps: Int, maxSeconds: Double) throws {
        let w = (area.width * scale).rounded(), h = (area.height * scale).rounded()
        let fit = min(1, Self.maxWidth / w, Self.maxHeight / h)
        width = max(2, Int(w * fit) & ~1) // encoders need even sizes
        height = max(2, Int(h * fit) & ~1)
        self.display = display
        source = CGRect(x: area.minX, y: area.minY, width: CGFloat(width) / (scale * fit), height: CGFloat(height) / (scale * fit))
        self.fps = fps
        maxLength = CMTime(seconds: maxSeconds, preferredTimescale: 600)
        let temp = FileManager.default.temporaryDirectory.appendingPathComponent("snaphint-\(UUID().uuidString).mp4")
        writer = try VideoWriter(url: temp, width: width, height: height, fps: fps)
        painter = MarkPainter(area: source.size, width: width, height: height)
    }

    /// What to draw from now on.
    func show(_ marks: VideoMarks) { queue.async { self.marks = marks } }

    private func write(_ picture: CVPixelBuffer, at time: CMTime) {
        let now = ProcessInfo.processInfo.systemUptime // the clock of the scroll events
        if writer.last.isValid, time <= writer.last { return }
        marked = marks.isOn(at: now)
        writer.append(marked ? painter.paint(marks, on: picture, at: now) : picture, at: time)
    }

    private static var now: CMTime { CMClockGetTime(CMClockGetHostTimeClock()) }

    /// Starts the stream during the countdown, so that recording begins without a delay.
    /// - Parameter hidden: window numbers to keep out of the video.
    func prepare(hiding hidden: Set<Int>) async throws {
        let content = try await SCShareableContent.excludingDesktopWindows(false, onScreenWindowsOnly: true)
        guard let target = content.displays.first(where: { $0.displayID == display }) else { throw ScreenCapture.Failure.noDisplays }
        let filter = SCContentFilter(display: target, excludingWindows: content.windows.filter { hidden.contains(Int($0.windowID)) })
        let config = SCStreamConfiguration()
        config.sourceRect = source
        config.width = width
        config.height = height
        config.scalesToFit = true
        config.minimumFrameInterval = CMTime(value: 1, timescale: CMTimeScale(fps))
        config.queueDepth = 8
        config.showsCursor = true
        config.pixelFormat = kCVPixelFormatType_420YpCbCr8BiPlanarVideoRange
        config.colorMatrix = CGDisplayStream.yCbCrMatrix_ITU_R_709_2
        config.colorSpaceName = CGColorSpace.itur_709
        let stream = SCStream(filter: filter, configuration: config, delegate: self)
        try stream.addStreamOutput(self, type: .screen, sampleHandlerQueue: queue)
        try await stream.startCapture()
        let late = queue.sync { () -> Bool in
            self.stream = stream
            return stopped
        }
        if late { try? await stream.stopCapture() }
    }

    func begin() {
        queue.async { [self] in
            wanted = true
            startIfReady()
        }
    }

    private func startIfReady() {
        guard wanted, !stopped, !started.isValid, let latest else { return }
        let now = Self.now
        do { try writer.begin(at: now) } catch { failure = error; return }
        started = now
        write(latest, at: now)
        // The stream sends nothing while the picture stands still: repeat it now and then,
        // and at the full rate while a mark moves over it. A little behind, so that a real frame on its way still fits.
        let timer = DispatchSource.makeTimerSource(queue: queue)
        let step = 1 / Double(fps)
        timer.schedule(deadline: .now() + 0.1, repeating: step, leeway: .milliseconds(2))
        timer.setEventHandler { [weak self] in
            guard let self, let picture = self.latest else { return }
            let time = Self.now - CMTime(value: 50, timescale: 1000), gap = (time - writer.last).seconds
            let moving = marked || marks.isOn(at: ProcessInfo.processInfo.systemUptime) // one more frame wipes the mark off
            if gap > (moving ? step * 0.9 : 0.2), time < started + maxLength { write(picture, at: time) }
        }
        timer.resume()
        heartbeat = timer
    }

    /// Seconds recorded so far, or the reason it can't record.
    func progress() throws -> Double {
        try queue.sync {
            if let failure { throw failure }
            return started.isValid ? min((Self.now - started).seconds, maxLength.seconds) : 0
        }
    }

    func stream(_ stream: SCStream, didOutputSampleBuffer sample: CMSampleBuffer, of type: SCStreamOutputType) {
        guard type == .screen, sample.isValid, let picture = sample.imageBuffer,
              let info = (CMSampleBufferGetSampleAttachmentsArray(sample, createIfNecessary: false) as? [[SCStreamFrameInfo: Any]])?.first,
              info[.status] as? Int == SCFrameStatus.complete.rawValue else { return }
        receive(picture, at: sample.presentationTimeStamp)
    }

    /// A new picture of the screen. On `queue`.
    func receive(_ picture: CVPixelBuffer, at time: CMTime) {
        guard !stopped else { return }
        latest = picture
        if started.isValid {
            if time < started + maxLength { write(picture, at: time) }
        } else {
            startIfReady()
        }
    }

    func stream(_ stream: SCStream, didStopWithError error: Error) {
        queue.async { if !self.stopped { self.failure = error } }
    }

    private func halt() async -> CMTime {
        let (stream, end) = queue.sync { () -> (SCStream?, CMTime) in
            let end = started.isValid ? CMTimeMinimum(Self.now, started + maxLength) : .invalid
            // The picture stays until the very end.
            if !stopped, end.isValid, let latest { write(latest, at: end - CMTime(value: 1, timescale: CMTimeScale(fps))) }
            stopped = true
            heartbeat?.cancel()
            return (self.stream, end)
        }
        try? await stream?.stopCapture()
        return end
    }

    /// Finishes the file, in the temporary folder.
    func finish() async throws -> URL {
        let end = await halt()
        guard end.isValid else {
            writer.cancel()
            throw failure ?? NSError(domain: "Snaphint", code: 1, userInfo: [NSLocalizedDescriptionKey: Loc.s("Не записано жодного кадру.", "No frames were recorded.")])
        }
        do { try await writer.finish(at: end) } catch { writer.cancel(); throw error }
        return writer.url
    }

    func cancel() async {
        _ = await halt()
        writer.cancel()
    }
}
