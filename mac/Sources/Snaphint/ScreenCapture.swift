import AppKit
import ScreenCaptureKit

/// A frozen picture of one display, in physical pixels.
struct DisplayShot {
    let screen: NSScreen
    let image: CGImage
}

enum ScreenCapture {
    enum Failure: LocalizedError {
        case noDisplays
        var errorDescription: String? { Loc.s("macOS не віддала зображення екрана.", "macOS returned no screen image.") }
    }

    @MainActor
    static func captureAll() async throws -> [DisplayShot] {
        var shots: [DisplayShot] = []
        if #available(macOS 14.0, *) {
            let content = try await SCShareableContent.excludingDesktopWindows(false, onScreenWindowsOnly: true)
            for screen in NSScreen.screens {
                guard let display = content.displays.first(where: { $0.displayID == screen.displayID }) else { continue }
                let filter = SCContentFilter(display: display, excludingWindows: [])
                let config = SCStreamConfiguration()
                config.width = Int((filter.contentRect.width * CGFloat(filter.pointPixelScale)).rounded())
                config.height = Int((filter.contentRect.height * CGFloat(filter.pointPixelScale)).rounded())
                config.showsCursor = false
                config.captureResolution = .best
                config.colorSpaceName = CGColorSpace.sRGB // same colours wherever the report is opened
                let image = try await SCScreenshotManager.captureImage(contentFilter: filter, configuration: config)
                shots.append(DisplayShot(screen: screen, image: image))
            }
        } else {
            // macOS 13 has no SCScreenshotManager.
            for screen in NSScreen.screens {
                if let image = CGDisplayCreateImage(screen.displayID) { shots.append(DisplayShot(screen: screen, image: image)) }
            }
        }
        if shots.isEmpty { throw Failure.noDisplays }
        return shots
    }
}

extension NSScreen {
    var displayID: CGDirectDisplayID {
        (deviceDescription[NSDeviceDescriptionKey("NSScreenNumber")] as? NSNumber)?.uint32Value ?? 0
    }
}
