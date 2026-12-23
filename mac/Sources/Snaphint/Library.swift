import AppKit
import ImageIO
import UniformTypeIdentifiers

/// Where screenshots are kept and how they are named.
struct Library {
    let folder: URL

    static let standard = Library(folder: FileManager.default
        .urls(for: .picturesDirectory, in: .userDomainMask)[0].appendingPathComponent("Snaphint"))

    /// snaphint_dd-MM-yy_HH-mm_App.png, then _2, _3… within the same minute.
    func freeURL(at date: Date = Date(), app: String = "", type: String = "png") -> URL {
        let format = DateFormatter()
        format.locale = Locale(identifier: "en_US_POSIX")
        format.dateFormat = "dd-MM-yy_HH-mm"
        let stamp = "snaphint_" + format.string(from: date) + (app.isEmpty ? "" : "_" + app)
        var url = folder.appendingPathComponent("\(stamp).\(type)")
        var n = 2
        while FileManager.default.fileExists(atPath: url.path) {
            url = folder.appendingPathComponent("\(stamp)_\(n).\(type)")
            n += 1
        }
        return url
    }

    func save(png: Data, at date: Date = Date(), window: WindowInfo? = nil) throws -> URL {
        try FileManager.default.createDirectory(at: folder, withIntermediateDirectories: true)
        let url = freeURL(at: date, app: window?.app ?? "")
        try (window.map { PngText.insert($0, into: png) } ?? png).write(to: url, options: .withoutOverwriting)
        if let window { remember(url, window) }
        return url
    }

    /// Writes an edited screenshot over the old one, with the same window info inside.
    func update(_ url: URL, png: Data) throws {
        try (windows()[url.lastPathComponent].map { PngText.insert($0, into: png) } ?? png).write(to: url, options: .atomic)
    }

    /// Moves a finished recording into the folder.
    func save(video: URL, at date: Date, window: WindowInfo?) throws -> URL {
        try FileManager.default.createDirectory(at: folder, withIntermediateDirectories: true)
        let url = freeURL(at: date, app: window?.app ?? "", type: "mp4")
        try FileManager.default.moveItem(at: video, to: url)
        if let window { remember(url, window) }
        return url
    }

    /// All screenshots by the time in the name (survives edits), then the _2, _3… number, then creation time.
    func list(oldestFirst: Bool = false, videos: Bool = false) -> [URL] {
        let files = (try? FileManager.default.contentsOfDirectory(at: folder, includingPropertiesForKeys: [.creationDateKey])) ?? []
        let sorted = files.filter { ($0.pathExtension.lowercased() == "png" || videos && $0.isVideo) && !$0.lastPathComponent.hasPrefix(".") }
            .map { (url: $0, key: Self.sortKey($0), created: Self.created($0)) }
            .sorted { ($0.key.time, $0.key.number, $0.created) > ($1.key.time, $1.key.number, $1.created) }
            .map(\.url)
        return oldestFirst ? sorted.reversed() : sorted
    }

    private static func created(_ url: URL) -> Date {
        (try? url.resourceValues(forKeys: [.creationDateKey]).creationDate) ?? .distantPast
    }

    static func sortKey(_ url: URL) -> (time: Date, number: Int) {
        let name = url.deletingPathExtension().lastPathComponent
        guard name.hasPrefix("snaphint_") else { return (created(url), 0) }
        let rest = name.dropFirst("snaphint_".count)
        let format = DateFormatter()
        format.locale = Locale(identifier: "en_US_POSIX")
        format.dateFormat = "dd-MM-yy_HH-mm"
        guard rest.count >= 14, let time = format.date(from: String(rest.prefix(14))) else { return (created(url), 0) }
        return (time, rest.dropFirst(14).split(separator: "_").last.flatMap { Int($0) } ?? 1)
    }

    /// To the Trash, without a question.
    func trash(_ url: URL) throws {
        try FileManager.default.trashItem(at: url, resultingItemURL: nil)
        forget(url)
    }

    // MARK: Window index (same file as on Windows: name, app, title, page address and other windows, tab separated)

    private var indexURL: URL { folder.appendingPathComponent("snaphint-index.txt") }

    /// Search by window is a nice extra: trouble with the index never fails a capture.
    private func remember(_ url: URL, _ window: WindowInfo) {
        func clean(_ s: String) -> String { String(s.map { $0.isNewline || $0 == "\t" ? " " : $0 }) }
        let line = [url.lastPathComponent, window.app, window.title, window.url, window.others.joined(separator: " | ")]
            .map(clean).joined(separator: "\t")
        writeIndex(indexLines().filter { !$0.hasPrefix(url.lastPathComponent + "\t") } + [line])
    }

    private func forget(_ url: URL) {
        let lines = indexLines(), kept = lines.filter { !$0.hasPrefix(url.lastPathComponent + "\t") }
        if kept.count != lines.count { writeIndex(kept) }
    }

    private func indexLines() -> [String] {
        ((try? String(contentsOf: indexURL, encoding: .utf8)) ?? "").split(whereSeparator: \.isNewline).map(String.init)
    }

    private func writeIndex(_ lines: [String]) {
        try? Data(lines.map { $0 + "\r\n" }.joined().utf8).write(to: indexURL, options: .atomic)
        var url = indexURL, values = URLResourceValues()
        values.isHidden = true
        try? url.setResourceValues(values)
    }

    /// File name → its windows.
    func windows() -> [String: WindowInfo] {
        var result: [String: WindowInfo] = [:]
        for line in indexLines() {
            let parts = line.split(separator: "\t", omittingEmptySubsequences: false).map(String.init)
            guard parts.count >= 3 else { continue }
            result[parts[0]] = WindowInfo(app: parts[1], title: parts[2], url: parts.count > 3 ? parts[3] : "",
                                          others: parts.count > 4 && !parts[4].isEmpty ? parts[4].components(separatedBy: " | ") : [])
        }
        return result
    }

    /// PNG in real pixels. The DPI tag (144 on Retina) makes Mac apps show it at its on-screen size.
    static func png(_ image: CGImage, scale: CGFloat) throws -> Data {
        let data = NSMutableData()
        guard let dest = CGImageDestinationCreateWithData(data, UTType.png.identifier as CFString, 1, nil) else {
            throw CocoaError(.fileWriteUnknown)
        }
        let dpi = 72 * scale
        CGImageDestinationAddImage(dest, image, [kCGImagePropertyDPIWidth: dpi, kCGImagePropertyDPIHeight: dpi] as CFDictionary)
        guard CGImageDestinationFinalize(dest) else { throw CocoaError(.fileWriteUnknown) }
        return data as Data
    }

    static func copy(text: String) {
        NSPasteboard.general.clearContents()
        NSPasteboard.general.setString(text, forType: .string)
    }

    /// The file itself: pasting attaches it in Jira, Slack or Finder.
    static func copy(file: URL) {
        NSPasteboard.general.clearContents()
        NSPasteboard.general.writeObjects([file as NSURL])
    }

    /// PNG plus TIFF, for apps that only take one of them.
    static func copy(png: Data) {
        let board = NSPasteboard.general
        board.clearContents()
        board.setData(png, forType: .png)
        if let tiff = NSBitmapImageRep(data: png)?.tiffRepresentation { board.setData(tiff, forType: .tiff) }
    }
}

extension URL {
    var isVideo: Bool { pathExtension.lowercased() == "mp4" }
}
