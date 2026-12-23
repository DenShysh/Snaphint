import AppKit

/// Short click-through notification at the bottom centre of a screen. Only one at a time.
@MainActor
enum Toast {
    enum Kind { case done, info, error }
    private static var current: NSPanel?

    static func show(_ text: String, on screen: NSScreen, kind: Kind = .done, seconds: Double = 2) {
        hide()
        let (symbol, tint): (String, NSColor) = switch kind {
        case .done: ("checkmark", Theme.accent)
        case .info: ("info.circle", Theme.accent)
        case .error: ("exclamationmark.circle", Theme.danger)
        }
        let label = NSTextField(labelWithString: text)
        label.font = .systemFont(ofSize: 14)
        label.textColor = Theme.textPrimary
        label.sizeToFit()
        let icon = NSImageView(frame: NSRect(x: 16, y: 10, width: 20, height: 20))
        icon.image = NSImage(systemSymbolName: symbol, accessibilityDescription: nil)?
            .withSymbolConfiguration(.init(pointSize: 15, weight: .medium))
        icon.contentTintColor = tint
        label.setFrameOrigin(NSPoint(x: 44, y: ((40 - label.frame.height) / 2).rounded()))

        let size = NSSize(width: label.frame.maxX + 18, height: 40)
        let content = NSView(frame: NSRect(origin: .zero, size: size))
        content.wantsLayer = true
        content.layer?.backgroundColor = NSColor(white: 1, alpha: 0.94).cgColor
        content.layer?.cornerRadius = 20
        content.addSubview(icon)
        content.addSubview(label)

        let area = screen.visibleFrame // without the Dock
        let origin = NSPoint(x: (area.midX - size.width / 2).rounded(), y: area.minY + 24)
        let panel = NSPanel(contentRect: NSRect(origin: origin, size: size),
                            styleMask: [.borderless, .nonactivatingPanel], backing: .buffered, defer: false)
        panel.level = .statusBar
        panel.collectionBehavior = [.canJoinAllSpaces, .fullScreenAuxiliary, .stationary, .ignoresCycle]
        panel.isOpaque = false
        panel.backgroundColor = .clear
        panel.hasShadow = true
        panel.ignoresMouseEvents = true
        panel.hidesOnDeactivate = false
        panel.isReleasedWhenClosed = false
        panel.appearance = NSAppearance(named: .aqua)
        panel.contentView = content
        panel.orderFrontRegardless()
        current = panel

        DispatchQueue.main.asyncAfter(deadline: .now() + seconds) {
            NSAnimationContext.runAnimationGroup({ context in
                context.duration = 0.2
                panel.animator().alphaValue = 0
            }, completionHandler: {
                MainActor.assumeIsolated {
                    panel.close()
                    if current === panel { current = nil }
                }
            })
        }
    }

    /// Called before a capture too, so the notification never gets into a screenshot.
    static func hide() {
        current?.close()
        current = nil
    }
}
