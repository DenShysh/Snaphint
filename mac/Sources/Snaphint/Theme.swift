import AppKit

/// Same colours as the Windows app (Theme.xaml).
enum Theme {
    static let accent = NSColor(srgbRed: 0x0A / 255, green: 0x84 / 255, blue: 1, alpha: 1)
    static let danger = NSColor(srgbRed: 0xE8 / 255, green: 0x3E / 255, blue: 0x3E / 255, alpha: 1)
    static let textPrimary = NSColor(srgbRed: 0x1D / 255, green: 0x1D / 255, blue: 0x1F / 255, alpha: 1)
    static let textSecondary = NSColor(srgbRed: 0x6E / 255, green: 0x6E / 255, blue: 0x73 / 255, alpha: 1)
    static let darkChip = NSColor(srgbRed: 0x1C / 255, green: 0x1C / 255, blue: 0x1E / 255, alpha: 0.85)
    static let veil = NSColor(white: 0, alpha: 0x88 / 255)

    /// Soft grey-blue behind the editor and the gallery.
    static func background() -> CALayer {
        let layer = CAGradientLayer()
        layer.colors = [NSColor(srgbRed: 0xEE / 255, green: 0xF2 / 255, blue: 0xF8 / 255, alpha: 1).cgColor,
                        NSColor(srgbRed: 0xDC / 255, green: 0xE3 / 255, blue: 0xEE / 255, alpha: 1).cgColor]
        return layer
    }
}
