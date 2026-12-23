import AppKit
import Carbon.HIToolbox

/// A key with modifiers. The key is a physical one, so it works in every keyboard layout.
struct KeyCombo: Equatable {
    var key: Int
    var modifiers: NSEvent.ModifierFlags

    /// Command+Shift+2: next to macOS's own screenshot keys (3, 4, 5), but free.
    static let standard = KeyCombo(key: kVK_ANSI_2, modifiers: [.command, .shift])
    static let used: NSEvent.ModifierFlags = [.control, .option, .shift, .command]
    private static let keyName = "HotkeyKey", modifiersName = "HotkeyModifiers"

    static func load(_ store: UserDefaults = .standard) -> KeyCombo {
        guard let key = store.object(forKey: keyName) as? Int, let raw = store.object(forKey: modifiersName) as? Int else { return standard }
        let combo = KeyCombo(key: key, modifiers: NSEvent.ModifierFlags(rawValue: UInt(raw)).intersection(used))
        return combo.isValid ? combo : standard
    }

    func save(_ store: UserDefaults = .standard) {
        store.set(key, forKey: Self.keyName)
        store.set(Int(modifiers.rawValue), forKey: Self.modifiersName)
    }

    /// Needs Control, Option or Command: a bare key or Shift alone would block typing.
    var isValid: Bool { !modifiers.isDisjoint(with: [.control, .option, .command]) && !name.isEmpty }

    var text: String { Self.text(modifiers) + name }

    static func text(_ m: NSEvent.ModifierFlags) -> String {
        (m.contains(.control) ? "⌃" : "") + (m.contains(.option) ? "⌥" : "") + (m.contains(.shift) ? "⇧" : "") + (m.contains(.command) ? "⌘" : "")
    }

    var carbonModifiers: Int {
        (modifiers.contains(.control) ? controlKey : 0) | (modifiers.contains(.option) ? optionKey : 0)
            | (modifiers.contains(.shift) ? shiftKey : 0) | (modifiers.contains(.command) ? cmdKey : 0)
    }

    /// Taken by macOS itself (Spotlight, its own screenshots…): registering would seem to work, but the system wins.
    var isSystem: Bool {
        var list: Unmanaged<CFArray>?
        guard CopySymbolicHotKeys(&list) == noErr, let keys = list?.takeRetainedValue() as? [[String: Any]] else { return false }
        return keys.contains {
            $0[kHISymbolicHotKeyEnabled] as? Bool == true && $0[kHISymbolicHotKeyCode] as? Int == key
                && ($0[kHISymbolicHotKeyModifiers] as? Int).map { $0 & (controlKey | optionKey | shiftKey | cmdKey) } == carbonModifiers
        }
    }

    /// macOS's own screenshot keys: the user may want Snaphint there instead, see SystemShortcut.
    var isScreenshot: Bool { modifiers == [.command, .shift] && [kVK_ANSI_3, kVK_ANSI_4, kVK_ANSI_5].contains(key) }

    private static let functionKeys = [kVK_F1, kVK_F2, kVK_F3, kVK_F4, kVK_F5, kVK_F6, kVK_F7, kVK_F8, kVK_F9, kVK_F10,
                                       kVK_F11, kVK_F12, kVK_F13, kVK_F14, kVK_F15, kVK_F16, kVK_F17, kVK_F18, kVK_F19, kVK_F20]
    private static let named = [kVK_Space: "Space", kVK_Return: "↩", kVK_Tab: "⇥", kVK_Delete: "⌫", kVK_ForwardDelete: "⌦", kVK_Escape: "⎋",
                                kVK_LeftArrow: "←", kVK_RightArrow: "→", kVK_UpArrow: "↑", kVK_DownArrow: "↓",
                                kVK_Home: "↖", kVK_End: "↘", kVK_PageUp: "⇞", kVK_PageDown: "⇟"]

    /// As printed on the key: the Latin letter, whatever layout is on.
    var name: String {
        if let n = Self.functionKeys.firstIndex(of: key) { return "F\(n + 1)" }
        return Self.named[key] ?? letter
    }

    private var letter: String {
        guard (0..<128).contains(key), let source = TISCopyCurrentASCIICapableKeyboardLayoutInputSource()?.takeRetainedValue(),
              let property = TISGetInputSourceProperty(source, kTISPropertyUnicodeKeyLayoutData) else { return "" }
        let data = Unmanaged<CFData>.fromOpaque(property).takeUnretainedValue() as Data
        var dead: UInt32 = 0, length = 0, chars = [UniChar](repeating: 0, count: 4)
        let status = data.withUnsafeBytes {
            UCKeyTranslate($0.bindMemory(to: UCKeyboardLayout.self).baseAddress, UInt16(key), UInt16(kUCKeyActionDisplay), 0, UInt32(LMGetKbdType()),
                           OptionBits(kUCKeyTranslateNoDeadKeysMask), &dead, chars.count, &length, &chars)
        }
        guard status == noErr else { return "" }
        return String(utf16CodeUnits: chars, count: length).trimmingCharacters(in: .controlCharacters.union(.whitespaces)).uppercased()
    }

    /// For showing it in a menu.
    var menuKey: String {
        if let n = Self.functionKeys.firstIndex(of: key) { return String(UnicodeScalar(UInt32(NSF1FunctionKey + n))!) }
        return key == kVK_Space ? " " : Self.named[key] == nil ? letter.lowercased() : ""
    }
}

/// System-wide hotkey through Carbon, which needs no Accessibility permission.
final class Hotkey {
    private(set) static var combo = KeyCombo.load()
    static var text: String { combo.text }

    private var ref: EventHotKeyRef?
    private var handler: EventHandlerRef?
    private let onPress: () -> Void

    init(onPress: @escaping () -> Void) { self.onPress = onPress }

    /// Returns false when the combination could not be registered.
    func register(_ combo: KeyCombo = Hotkey.combo) -> Bool {
        unregister()
        if handler == nil {
            var type = EventTypeSpec(eventClass: OSType(kEventClassKeyboard), eventKind: UInt32(kEventHotKeyPressed))
            let status = InstallEventHandler(GetApplicationEventTarget(), { _, _, context in
                guard let context else { return OSStatus(eventNotHandledErr) }
                Unmanaged<Hotkey>.fromOpaque(context).takeUnretainedValue().onPress()
                return noErr
            }, 1, &type, Unmanaged.passUnretained(self).toOpaque(), &handler)
            guard status == noErr else { return false }
        }
        let id = EventHotKeyID(signature: OSType(0x534E_4150), id: 1) // "SNAP"
        return RegisterEventHotKey(UInt32(combo.key), UInt32(combo.carbonModifiers), id, GetApplicationEventTarget(), 0, &ref) == noErr
    }

    func unregister() {
        if let ref { UnregisterEventHotKey(ref) }
        ref = nil
    }

    /// macOS still answers to the combination itself.
    static var isTakenBySystem: Bool { combo.isSystem }

    /// Switches to another combination and remembers it; keeps the old one if the new one is taken.
    func change(to combo: KeyCombo) -> Bool {
        guard combo.isValid, !combo.isSystem || combo.isScreenshot, register(combo) else {
            _ = register()
            return false
        }
        Self.combo = combo
        combo.save()
        return true
    }

    deinit {
        unregister()
        if let handler { RemoveEventHandler(handler) }
    }
}
