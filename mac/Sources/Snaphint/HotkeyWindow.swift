import AppKit

/// Asks for a new key combination: whatever is pressed is shown, then saved.
@MainActor
final class HotkeyWindow: NSObject, NSWindowDelegate {
    private let window: NSWindow
    private let shown = NSTextField(labelWithString: "")
    private let save: NSButton
    private var monitor: Any?
    private(set) var combo: KeyCombo
    /// Once: the new combination, or nil when cancelled.
    var onDone: (KeyCombo?) -> Void = { _ in }

    init(_ combo: KeyCombo) {
        self.combo = combo
        window = NSWindow(contentRect: NSRect(x: 0, y: 0, width: 400, height: 238), styleMask: [.titled, .closable], backing: .buffered, defer: false)
        save = NSButton(title: Loc.s("Зберегти", "Save"), target: nil, action: #selector(savePressed))
        super.init()
        window.title = Loc.s("Snaphint: гаряча клавіша", "Snaphint: hotkey")
        window.level = .floating
        window.isReleasedWhenClosed = false
        window.appearance = NSAppearance(named: .aqua)
        window.delegate = self
        window.contentView = content()
        update()
    }

    var view: NSView { window.contentView! }

    private func content() -> NSView {
        let root = FlippedView(frame: NSRect(x: 0, y: 0, width: 400, height: 238))
        root.wantsLayer = true
        root.layer = Theme.background()
        let card = CardView()
        card.frame = NSRect(x: 14, y: 14, width: 372, height: 210)
        root.addSubview(card)

        func text(_ s: String, _ size: CGFloat, _ color: NSColor, y: CGFloat, height: CGFloat) {
            let label = NSTextField(wrappingLabelWithString: s)
            label.font = .systemFont(ofSize: size)
            label.textColor = color
            label.isSelectable = false
            label.frame = NSRect(x: 18, y: y, width: 336, height: height)
            card.addSubview(label)
        }
        text(Loc.s("Натисніть нову комбінацію клавіш (наприклад, \(KeyCombo.standard.text)).", "Press a new key combination (for example, \(KeyCombo.standard.text))."),
             13, Theme.textPrimary, y: 16, height: 36)
        let box = PassthroughView(frame: NSRect(x: 18, y: 58, width: 336, height: 48))
        box.wantsLayer = true
        box.layer?.backgroundColor = .white
        box.layer?.cornerRadius = 12
        box.layer?.borderWidth = 1.5
        box.layer?.borderColor = Theme.accent.cgColor
        card.addSubview(box)
        shown.font = .systemFont(ofSize: 20, weight: .semibold)
        shown.textColor = Theme.textPrimary
        shown.alignment = .center
        shown.frame = NSRect(x: 18, y: 69, width: 336, height: 26)
        card.addSubview(shown)
        text(Loc.s("Потрібна клавіша ⌃, ⌥ або ⌘ разом зі звичайною клавішею.", "Use ⌃, ⌥ or ⌘ together with a regular key."),
             11.5, Theme.textSecondary, y: 114, height: 34)

        let reset = NSButton(title: Loc.s("За замовчуванням", "Default"), target: self, action: #selector(resetPressed))
        let cancel = NSButton(title: Loc.s("Скасувати", "Cancel"), target: self, action: #selector(cancelPressed))
        save.target = self
        save.bezelColor = Theme.accent
        var right: CGFloat = 360
        for button in [save, cancel, reset] {
            button.bezelStyle = .rounded
            button.sizeToFit()
            right -= button.frame.width
            button.setFrameOrigin(NSPoint(x: right, y: 164))
            right -= 2
            card.addSubview(button)
        }
        return root
    }

    func show() {
        // Before menus and buttons see them, so any combination can be pressed.
        monitor = NSEvent.addLocalMonitorForEvents(matching: [.keyDown, .flagsChanged]) { [weak self] event in
            let key = event.type == .keyDown ? Int(event.keyCode) : nil, flags = event.modifierFlags
            let handled = MainActor.assumeIsolated {
                guard let self, self.window.isKeyWindow else { return false }
                self.press(key, flags)
                return true
            }
            return handled ? nil : event
        }
        window.center()
        NSApp.activate(ignoringOtherApps: true)
        window.makeKeyAndOrderFront(nil)
    }

    /// - Parameter key: nil while only modifiers are held.
    func press(_ key: Int?, _ flags: NSEvent.ModifierFlags) {
        let modifiers = flags.intersection(KeyCombo.used)
        guard let key else {
            // Shows what is held; letting go brings the last full combination back.
            if modifiers.isEmpty { return update() }
            shown.stringValue = KeyCombo.text(modifiers) + "…"
            return
        }
        if modifiers.isEmpty, key == 53 { return finish(nil) } // Esc
        if modifiers.isEmpty, key == 36 || key == 76 { return savePressed() }
        combo = KeyCombo(key: key, modifiers: modifiers)
        update()
    }

    private func update() {
        shown.stringValue = combo.text
        save.isEnabled = combo.isValid
    }

    @objc private func resetPressed() {
        combo = .standard
        update()
    }

    @objc private func cancelPressed() { finish(nil) }
    @objc private func savePressed() { if combo.isValid { finish(combo) } }
    func windowWillClose(_ notification: Notification) { finish(nil) }
    func focus() { window.makeKeyAndOrderFront(nil) }

    private func finish(_ result: KeyCombo?) {
        let done = onDone
        onDone = { _ in }
        if let monitor { NSEvent.removeMonitor(monitor) }
        monitor = nil
        window.delegate = nil
        window.close()
        done(result)
    }
}
