import Foundation

/// Window info inside a PNG, as on Windows: uncompressed UTF-8 iTXt chunks right after the header.
enum PngText {
    private static let signature: [UInt8] = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]
    private static let afterHeader = 8 + 25 // signature, then IHDR: length, type, 13 bytes, CRC

    /// Software (app), Title (window), URL (page) and Windows (the others, one per line). Anything but a PNG comes back unchanged.
    static func insert(_ window: WindowInfo, into png: Data) -> Data {
        let png = Data(png)
        guard png.count >= afterHeader, png.starts(with: signature), png[12..<16].elementsEqual("IHDR".utf8) else { return png }
        var out = png.prefix(afterHeader)
        for (key, text) in [("Software", window.app.isEmpty ? "Snaphint" : "Snaphint; " + window.app), ("Title", window.title),
                            ("URL", window.url), ("Windows", window.others.joined(separator: "\n"))] where !text.isEmpty {
            // Keyword \0, not compressed, method 0, no language \0, no translated keyword \0, text.
            let body = Data("iTXt".utf8) + Data(key.utf8) + Data(count: 5) + Data(text.utf8)
            out += bigEndian(UInt32(body.count - 4)) + body + bigEndian(crc(body))
        }
        return out + png.dropFirst(afterHeader)
    }

    /// Without any text chunks: what is pasted elsewhere shouldn't carry window titles along.
    static func strip(_ png: Data) -> Data {
        let png = Data(png)
        guard png.starts(with: signature) else { return png }
        var out = png.prefix(8), at = 8
        while at + 12 <= png.count {
            let length = png[at..<at + 4].reduce(0) { $0 << 8 | Int($1) }
            guard at + 12 + length <= png.count else { return png }
            if !["iTXt", "tEXt", "zTXt"].contains(String(decoding: png[at + 4..<at + 8], as: UTF8.self)) { out += png[at..<at + 12 + length] }
            at += 12 + length
        }
        return out
    }

    private static func bigEndian(_ value: UInt32) -> Data { withUnsafeBytes(of: value.bigEndian) { Data($0) } }

    private static func crc(_ data: Data) -> UInt32 {
        ~data.reduce(0xFFFF_FFFF as UInt32) { crc, byte in
            (0..<8).reduce(crc ^ UInt32(byte)) { c, _ in c & 1 != 0 ? 0xEDB8_8320 ^ (c >> 1) : c >> 1 }
        }
    }
}
