import CoreGraphics

/// One picture out of the frozen pictures of several displays.
enum Stitch {
    /// - Parameters:
    ///   - frames: where each picture is, in points with the origin at the bottom left.
    ///   - scale: pixels per point of the result; pictures with fewer pixels are enlarged.
    static func image(_ parts: [(image: CGImage, frame: CGRect)], area: CGRect, scale: CGFloat) -> CGImage? {
        let left = (area.minX * scale).rounded(), bottom = (area.minY * scale).rounded()
        let size = pixels(area, scale: scale)
        guard let context = CGContext(data: nil, width: Int(size.width), height: Int(size.height), bitsPerComponent: 8, bytesPerRow: 0,
                                      space: CGColorSpace(name: CGColorSpace.sRGB)!, bitmapInfo: CGImageAlphaInfo.noneSkipLast.rawValue) else { return nil }
        // Displays of different sizes leave corners that no display shows: black.
        context.setFillColor(CGColor(gray: 0, alpha: 1))
        context.fill(CGRect(origin: .zero, size: size))
        for part in parts {
            let target = CGRect(x: (part.frame.minX * scale).rounded() - left, y: (part.frame.minY * scale).rounded() - bottom,
                                width: (part.frame.width * scale).rounded(), height: (part.frame.height * scale).rounded())
            let ratio = target.width / CGFloat(part.image.width)
            context.interpolationQuality = ratio == ratio.rounded() ? .none : .high // whole steps keep text sharp
            context.draw(part.image, in: target)
        }
        return context.makeImage()
    }

    static func pixels(_ area: CGRect, scale: CGFloat) -> CGSize {
        CGSize(width: max(1, (area.maxX * scale).rounded() - (area.minX * scale).rounded()),
               height: max(1, (area.maxY * scale).rounded() - (area.minY * scale).rounded()))
    }
}
