import AVFoundation
import AppKit
import ImageIO

struct GalleryItem: Equatable {
    let url: URL
    let stamp: Date // last change, so an edited screenshot gets a fresh preview
    let window: WindowInfo?

    var name: String { url.deletingPathExtension().lastPathComponent }
    var key: String { "\(url.path)|\(stamp.timeIntervalSinceReferenceDate)" }

    /// File name, app, window titles or page address.
    func matches(_ query: String) -> Bool {
        let texts = [name] + (window.map { [$0.app, $0.title, $0.url] + $0.others } ?? [])
        return texts.contains { $0.localizedCaseInsensitiveContains(query) }
    }
}

/// Previews, made in the background and kept while Snaphint runs.
enum Thumbnails {
    static let aspect: CGFloat = 168 / 300
    private static let cache: NSCache<NSString, CGImage> = {
        let cache = NSCache<NSString, CGImage>()
        cache.countLimit = 400
        return cache
    }()
    private static let queue: OperationQueue = {
        let queue = OperationQueue()
        queue.maxConcurrentOperationCount = 2
        queue.qualityOfService = .userInitiated
        return queue
    }()

    static func cached(_ item: GalleryItem) -> CGImage? { cache.object(forKey: item.key as NSString) }

    static func load(_ item: GalleryItem, done: @escaping @MainActor (CGImage) -> Void) -> Operation {
        let operation = BlockOperation()
        operation.addExecutionBlock { [unowned operation] in
            guard !operation.isCancelled, let image = make(item.url) else { return }
            cache.setObject(image, forKey: item.key as NSString)
            DispatchQueue.main.async { MainActor.assumeIsolated { done(image) } }
        }
        queue.addOperation(operation)
        return operation
    }

    /// Fills a 600×336 box: the top of a tall screenshot, the middle of a wide one.
    static func make(_ url: URL) -> CGImage? {
        if url.isVideo {
            let generator = AVAssetImageGenerator(asset: AVURLAsset(url: url))
            generator.appliesPreferredTrackTransform = true
            return (try? generator.copyCGImage(at: .zero, actualTime: nil)).flatMap(crop)
        }
        guard let source = CGImageSourceCreateWithURL(url as CFURL, [kCGImageSourceShouldCache: false] as CFDictionary),
              let info = CGImageSourceCopyPropertiesAtIndex(source, 0, nil) as? [CFString: Any],
              let w = info[kCGImagePropertyPixelWidth] as? CGFloat, let h = info[kCGImagePropertyPixelHeight] as? CGFloat, w > 0, h > 0 else { return nil }
        let scale = min(1, max(600 / w, 600 * aspect / h))
        let options: [CFString: Any] = [
            kCGImageSourceCreateThumbnailFromImageAlways: true, kCGImageSourceShouldCacheImmediately: true,
            kCGImageSourceThumbnailMaxPixelSize: (max(w, h) * scale).rounded(.up),
        ]
        guard let image = CGImageSourceCreateThumbnailAtIndex(source, 0, options as CFDictionary) else { return nil }
        return crop(image)
    }

    private static func crop(_ image: CGImage) -> CGImage? {
        let (iw, ih) = (CGFloat(image.width), CGFloat(image.height))
        let crop = CGSize(width: min(iw, ih / aspect), height: min(ih, iw * aspect))
        return image.cropping(to: CGRect(x: (iw - crop.width) / 2, y: 0, width: max(1, crop.width), height: max(1, crop.height)))
    }
}

/// Icon above a small label, on a hovered card.
final class CardAction: NSButton {
    private var label = ""
    private var hovering = false
    private let hoverTint: NSColor
    private let handler: () -> Void

    init(_ symbol: String, _ label: String, danger: Bool = false, action: @escaping () -> Void) {
        hoverTint = danger ? Theme.danger : Theme.accent
        handler = action
        super.init(frame: .zero)
        isBordered = false
        imagePosition = .imageAbove
        wantsLayer = true
        layer?.cornerRadius = 8
        target = self
        self.action = #selector(pressed)
        addTrackingArea(NSTrackingArea(rect: .zero, options: [.activeInKeyWindow, .inVisibleRect, .mouseEnteredAndExited], owner: self))
        set(symbol, label)
    }

    func set(_ symbol: String, _ label: String) {
        self.label = label
        if let icon = NSImage(systemSymbolName: symbol, accessibilityDescription: nil)?.withSymbolConfiguration(.init(pointSize: 13, weight: .regular)) {
            // Same box for every icon, so the labels line up.
            image = NSImage(size: NSSize(width: 22, height: 18), flipped: false) { box in
                icon.draw(in: NSRect(x: box.midX - icon.size.width / 2, y: box.midY - icon.size.height / 2, width: icon.size.width, height: icon.size.height))
                return true
            }
            image?.isTemplate = true
        }
        style(hover: hovering)
    }

    required init?(coder: NSCoder) { fatalError("not used") }
    override var acceptsFirstResponder: Bool { false }
    @objc private func pressed() { handler() }
    override func mouseEntered(with event: NSEvent) { style(hover: true) }
    override func mouseExited(with event: NSEvent) { style(hover: false) }

    func style(hover: Bool) {
        hovering = hover
        let tint = hover ? hoverTint : Theme.textSecondary
        contentTintColor = tint
        attributedTitle = NSAttributedString(string: label, attributes: [.font: NSFont.systemFont(ofSize: 10.5), .foregroundColor: tint])
        layer?.backgroundColor = hover ? hoverTint.withAlphaComponent(0.12).cgColor : nil
    }
}

/// Page address along the bottom of a preview, with a button that copies it.
final class LinkStrip: NSView {
    private let icon = NSImageView(), label = NSTextField(labelWithString: "")
    let button = LinkButton()

    init() {
        super.init(frame: .zero)
        wantsLayer = true
        layer?.backgroundColor = Theme.darkChip.cgColor
        layer?.cornerRadius = 8
        icon.image = NSImage(systemSymbolName: "link", accessibilityDescription: nil)?.withSymbolConfiguration(.init(pointSize: 10, weight: .medium))
        icon.contentTintColor = NSColor(white: 1, alpha: 0.8)
        label.font = .systemFont(ofSize: 11.5)
        label.textColor = .white
        label.lineBreakMode = .byTruncatingTail
        [icon, label, button].forEach(addSubview)
    }

    required init?(coder: NSCoder) { fatalError("not used") }

    var text: String {
        get { label.stringValue }
        set { label.stringValue = newValue }
    }

    /// Only the button is for clicks; the rest belongs to the card.
    override func hitTest(_ point: NSPoint) -> NSView? { button.frame.contains(convert(point, from: superview)) ? button : nil }

    override func layout() {
        super.layout()
        button.frame = NSRect(x: bounds.width - button.fittingWidth - 3, y: 3, width: button.fittingWidth, height: bounds.height - 6)
        icon.frame = NSRect(x: 8, y: (bounds.height - 14) / 2, width: 14, height: 14)
        label.sizeToFit()
        label.frame = NSRect(x: 27, y: (bounds.height - label.frame.height) / 2, width: max(0, button.frame.minX - 31), height: label.frame.height)
    }
}

final class LinkButton: NSButton {
    var onPress: () -> Void = {}

    init() {
        super.init(frame: .zero)
        isBordered = false
        wantsLayer = true
        layer?.cornerRadius = 6
        imagePosition = .imageLeading
        image = NSImage(systemSymbolName: "doc.on.doc", accessibilityDescription: nil)?.withSymbolConfiguration(.init(pointSize: 10, weight: .regular))
        contentTintColor = .white
        attributedTitle = NSAttributedString(string: " " + Loc.s("Копіювати", "Copy"), attributes: [.font: NSFont.systemFont(ofSize: 11), .foregroundColor: NSColor.white])
        setAccessibilityLabel(Loc.s("Скопіювати лінк", "Copy link"))
        target = self
        action = #selector(pressed)
        addTrackingArea(NSTrackingArea(rect: .zero, options: [.activeInKeyWindow, .inVisibleRect, .mouseEnteredAndExited], owner: self))
    }

    required init?(coder: NSCoder) { fatalError("not used") }
    var fittingWidth: CGFloat { ceil(attributedTitle.size().width) + 26 }
    override var acceptsFirstResponder: Bool { false }
    @objc private func pressed() { onPress() }
    override func mouseEntered(with event: NSEvent) { layer?.backgroundColor = Theme.accent.cgColor }
    override func mouseExited(with event: NSEvent) { layer?.backgroundColor = nil }
}

@MainActor
protocol CardDelegate: AnyObject {
    func open(_ item: GalleryItem)
    func copy(_ item: GalleryItem)
    func copyLink(_ item: GalleryItem)
    func reveal(_ item: GalleryItem)
    func delete(_ item: GalleryItem)
}

/// Preview with the name under it; on hover the name gives way to the actions.
final class CardItem: NSCollectionViewItem {
    static let id = NSUserInterfaceItemIdentifier("card")
    override func loadView() { view = CardItemView() }
    var card: CardItemView { view as! CardItemView }
    override func prepareForReuse() {
        super.prepareForReuse()
        card.clear()
    }
}

@MainActor
final class CardItemView: FlippedView {
    static let nameHeight: CGFloat = 46

    weak var delegate: CardDelegate?
    private(set) var item: GalleryItem?
    private let picture = PassthroughView()
    private let name = NSTextField(labelWithString: "")
    private let playBadge = PassthroughView(frame: NSRect(x: 0, y: 0, width: 44, height: 44))
    private let videoChip = ChipView(fontSize: 11, padding: NSSize(width: 8, height: 2), radius: 9)
    let link = LinkStrip()
    private var actions: [CardAction] = []
    private var loading: Operation?
    private var pressed = false
    private(set) var hovered = false

    init() {
        super.init(frame: .zero)
        wantsLayer = true
        layer?.cornerRadius = 12
        layer?.borderWidth = 1
        layer?.masksToBounds = false
        shadow = NSShadow()
        layer?.shadowOffset = CGSize(width: 0, height: -1)
        picture.wantsLayer = true
        picture.layer?.cornerRadius = 8
        picture.layer?.masksToBounds = true
        picture.layer?.backgroundColor = NSColor(srgbRed: 0xE9 / 255, green: 0xED / 255, blue: 0xF3 / 255, alpha: 1).cgColor
        picture.layer?.contentsGravity = .resizeAspectFill
        name.font = .systemFont(ofSize: 13, weight: .semibold)
        name.textColor = Theme.textPrimary
        name.alignment = .center
        name.lineBreakMode = .byTruncatingMiddle
        playBadge.wantsLayer = true
        playBadge.layer?.cornerRadius = 22
        playBadge.layer?.backgroundColor = NSColor(white: 0.11, alpha: 0.55).cgColor
        let triangle = NSImageView(frame: NSRect(x: 1.5, y: 0, width: 44, height: 44))
        triangle.image = NSImage(systemSymbolName: "play.fill", accessibilityDescription: nil)?.withSymbolConfiguration(.init(pointSize: 16, weight: .regular))
        triangle.contentTintColor = .white
        playBadge.addSubview(triangle)
        videoChip.text = Loc.s("Відео", "Video")
        [picture, playBadge, videoChip, link, name].forEach(addSubview)
        func act(_ f: @escaping (CardDelegate, GalleryItem) -> Void) -> () -> Void {
            { [weak self] in if let self, let item = self.item, let delegate = self.delegate { f(delegate, item) } }
        }
        actions = [
            CardAction("doc.on.doc", Loc.s("Копіювати", "Copy"), action: act { $0.copy($1) }),
            CardAction("pencil", Loc.s("Редагувати", "Edit"), action: act { $0.open($1) }),
            CardAction("folder", Loc.s("Знайти", "Find"), action: act { $0.reveal($1) }),
            CardAction("trash", Loc.s("Видалити", "Delete"), danger: true, action: act { $0.delete($1) }),
        ]
        actions.forEach(addSubview)
        link.button.onPress = act { $0.copyLink($1) }
        addTrackingArea(NSTrackingArea(rect: .zero, options: [.activeInKeyWindow, .inVisibleRect, .mouseEnteredAndExited], owner: self))
        setAccessibilityElement(true)
        setAccessibilityRole(.button)
        setHovered(false)
    }

    required init?(coder: NSCoder) { fatalError("not used") }

    func show(_ item: GalleryItem, delegate: CardDelegate) {
        clear()
        self.item = item
        self.delegate = delegate
        name.stringValue = item.name
        setAccessibilityLabel(item.name)
        let video = item.url.isVideo
        playBadge.isHidden = !video
        videoChip.isHidden = !video
        let address = item.window?.url ?? ""
        link.isHidden = address.isEmpty
        link.text = PageAddress.short(address)
        link.needsLayout = true
        actions[1].set(video ? "play.fill" : "pencil", video ? Loc.s("Відтворити", "Play") : Loc.s("Редагувати", "Edit"))
        if let image = Thumbnails.cached(item) {
            picture.layer?.contents = image
        } else {
            loading = Thumbnails.load(item) { [weak self] image in
                if self?.item == item { self?.picture.layer?.contents = image }
            }
        }
    }

    func clear() {
        loading?.cancel()
        loading = nil
        item = nil
        picture.layer?.contents = nil
        setHovered(false)
    }

    func setHovered(_ on: Bool) {
        hovered = on
        name.isHidden = on
        actions.forEach { $0.isHidden = !on; if !on { $0.style(hover: false) } }
        layer?.backgroundColor = NSColor(white: 1, alpha: on ? 1 : 0.85).cgColor
        layer?.borderColor = on ? Theme.accent.cgColor : NSColor(white: 0, alpha: 0.08).cgColor
        layer?.shadowOpacity = on ? 0.2 : 0.1
        layer?.shadowRadius = on ? 8 : 5
    }

    override func layout() {
        super.layout()
        let width = bounds.width - 12
        picture.frame = NSRect(x: 6, y: 6, width: width, height: bounds.height - 6 - Self.nameHeight)
        let top = picture.frame.maxY
        playBadge.setFrameOrigin(NSPoint(x: picture.frame.midX - 22, y: picture.frame.midY - 22))
        videoChip.setFrameOrigin(NSPoint(x: picture.frame.minX + 8, y: picture.frame.minY + 8))
        link.frame = NSRect(x: picture.frame.minX + 6, y: top - 32, width: max(0, width - 12), height: 26)
        name.sizeToFit()
        name.frame = NSRect(x: 12, y: top + (Self.nameHeight - name.frame.height) / 2, width: bounds.width - 24, height: name.frame.height)
        let each = (bounds.width - 8) / CGFloat(actions.count)
        for (i, action) in actions.enumerated() {
            action.frame = NSRect(x: 4 + CGFloat(i) * each + 1, y: top + 3, width: each - 2, height: Self.nameHeight - 6)
        }
        layer?.shadowPath = CGPath(roundedRect: bounds, cornerWidth: 12, cornerHeight: 12, transform: nil) // cheap while scrolling
    }

    override func resetCursorRects() { addCursorRect(bounds, cursor: .pointingHand) }
    override func mouseEntered(with event: NSEvent) { setHovered(true) }
    override func mouseExited(with event: NSEvent) { setHovered(false) }
    override func mouseDown(with event: NSEvent) { pressed = true }
    override func mouseUp(with event: NSEvent) {
        defer { pressed = false }
        if pressed, bounds.contains(convert(event.locationInWindow, from: nil)), let item { delegate?.open(item) }
    }

    override func accessibilityPerformPress() -> Bool {
        if let item { delegate?.open(item) }
        return item != nil
    }

    override func menu(for event: NSEvent) -> NSMenu? {
        let menu = NSMenu()
        var entries = [(Loc.s("Копіювати", "Copy"), #selector(copyItem)), (Loc.s("Видалити", "Delete"), #selector(deleteItem))]
        if item?.window?.url.isEmpty == false { entries.insert((Loc.s("Скопіювати лінк", "Copy link"), #selector(copyLinkItem)), at: 1) }
        for (title, selector) in entries {
            menu.addItem(withTitle: title, action: selector, keyEquivalent: "").target = self
        }
        return menu
    }

    @objc private func copyItem() { if let item { delegate?.copy(item) } }
    @objc private func copyLinkItem() { if let item { delegate?.copyLink(item) } }
    @objc private func deleteItem() { if let item { delegate?.delete(item) } }
}

/// Search and sorting above a grid of cards that always fills the width.
@MainActor
final class GalleryView: FlippedView, NSCollectionViewDataSource, NSCollectionViewDelegate, NSSearchFieldDelegate {
    static let cardWidth: CGFloat = 312, minCardWidth: CGFloat = 272, spacing: CGFloat = 14, inset: CGFloat = 15, barHeight: CGFloat = 46

    weak var delegate: CardDelegate?
    let search = NSSearchField()
    let grid = NSCollectionView()
    private let scroll = NSScrollView()
    private let bar = CardView()
    private let count = ChipView(fontSize: 12, padding: NSSize(width: 8, height: 3), radius: 9, dark: false)
    private let sort = NSButton()
    private let empty = NSTextField(labelWithString: "")
    private let flow = NSCollectionViewFlowLayout()
    private var all: [GalleryItem] = []
    private(set) var shown: [GalleryItem] = []
    var onSort: () -> Void = {}

    override init(frame: NSRect) {
        super.init(frame: frame)
        wantsLayer = true
        layer = Theme.background()

        search.placeholderString = Loc.s("Пошук: назва, вікно, лінк", "Search: name, window, link")
        search.delegate = self
        search.font = .systemFont(ofSize: 13)
        search.controlSize = .large
        sort.bezelStyle = .rounded
        sort.imagePosition = .imageTrailing
        sort.title = Loc.s("Сортування: Дата", "Sort: Date")
        sort.target = self
        sort.action = #selector(sortPressed)
        [search, count, sort].forEach(bar.addSubview)

        flow.minimumInteritemSpacing = 0
        flow.minimumLineSpacing = Self.spacing
        flow.sectionInset = NSEdgeInsets(top: 11, left: Self.inset, bottom: Self.inset, right: Self.inset)
        grid.collectionViewLayout = flow
        grid.register(CardItem.self, forItemWithIdentifier: CardItem.id)
        grid.dataSource = self
        grid.delegate = self
        grid.backgroundColors = [.clear]
        scroll.documentView = grid
        scroll.drawsBackground = false
        scroll.hasVerticalScroller = true
        scroll.contentView.postsBoundsChangedNotifications = true
        NotificationCenter.default.addObserver(self, selector: #selector(refreshHover), name: NSView.boundsDidChangeNotification, object: scroll.contentView)

        empty.font = .systemFont(ofSize: 15)
        empty.textColor = Theme.textSecondary
        [scroll, empty, bar].forEach(addSubview)
        setSort(oldestFirst: false)
    }

    required init?(coder: NSCoder) { fatalError("not used") }

    func setSort(oldestFirst: Bool) {
        sort.image = NSImage(systemSymbolName: oldestFirst ? "arrow.up" : "arrow.down", accessibilityDescription: nil)
        sort.toolTip = oldestFirst ? Loc.s("Спочатку старіші", "Oldest first") : Loc.s("Спочатку новіші", "Newest first")
    }

    @objc private func sortPressed() {
        onSort()
        grid.scroll(.zero)
    }

    func setItems(_ items: [GalleryItem]) {
        all = items
        filter()
    }

    func controlTextDidChange(_ notification: Notification) { filter() }

    func filter() {
        let query = search.stringValue.trimmingCharacters(in: .whitespaces)
        let next = query.isEmpty ? all : all.filter { $0.matches(query) }
        if next != shown { // otherwise the scroll position and previews stay as they are
            shown = next
            grid.reloadData()
        }
        count.text = Loc.s("Знімків: \(shown.count)", "Screenshots: \(shown.count)")
        empty.isHidden = !shown.isEmpty
        empty.stringValue = all.isEmpty
            ? Loc.s("Тут з'являться ваші знімки. Натисніть \(Hotkey.text)", "Your screenshots will appear here. Press \(Hotkey.text)")
            : Loc.s("Нічого не знайдено", "Nothing found")
        needsLayout = true
        DispatchQueue.main.async { [weak self] in self?.refreshHover() }
    }

    /// Scrolling or deleting moves other cards under a still mouse.
    @objc private func refreshHover() {
        guard let window, window.isKeyWindow else { return }
        let mouse = window.mouseLocationOutsideOfEventStream
        let overGrid = scroll.frame.contains(convert(mouse, from: nil))
        for case let card as CardItem in grid.visibleItems() {
            let on = overGrid && card.card.bounds.contains(card.card.convert(mouse, from: nil))
            if on != card.card.hovered { card.card.setHovered(on) }
        }
    }

    var hoveredItem: GalleryItem? {
        grid.visibleItems().lazy.compactMap { $0 as? CardItem }.first { $0.card.hovered }?.card.item
    }

    override func layout() {
        super.layout()
        bar.frame = NSRect(x: 12, y: 12, width: bounds.width - 24, height: Self.barHeight)
        search.frame = NSRect(x: 10, y: 8, width: 280, height: 30)
        count.setFrameOrigin(NSPoint(x: 302, y: (Self.barHeight - count.frame.height) / 2))
        sort.sizeToFit()
        sort.setFrameOrigin(NSPoint(x: bar.bounds.width - sort.frame.width - 8, y: (Self.barHeight - sort.frame.height) / 2))
        let top = bar.frame.maxY + 4
        scroll.frame = NSRect(x: 0, y: top, width: bounds.width, height: max(0, bounds.height - top))
        empty.sizeToFit()
        empty.setFrameOrigin(NSPoint(x: ((bounds.width - empty.frame.width) / 2).rounded(), y: ((top + bounds.height) / 2).rounded()))

        // Cards stretch to fill the row, so there is never an empty band on the right.
        let room = scroll.contentSize.width - 2 * Self.inset + Self.spacing
        let columns = max(1, (room / (Self.minCardWidth + Self.spacing)).rounded(.down))
        let width = max(100, (room / columns - Self.spacing).rounded(.down))
        let size = NSSize(width: width, height: ((width - 12) * Thumbnails.aspect).rounded() + 6 + CardItemView.nameHeight)
        if flow.itemSize != size { flow.itemSize = size }
    }

    func collectionView(_ collectionView: NSCollectionView, numberOfItemsInSection section: Int) -> Int { shown.count }

    func collectionView(_ collectionView: NSCollectionView, itemForRepresentedObjectAt indexPath: IndexPath) -> NSCollectionViewItem {
        let card = collectionView.makeItem(withIdentifier: CardItem.id, for: indexPath)
        if let card = card as? CardItem, let delegate { card.card.show(shown[indexPath.item], delegate: delegate) }
        return card
    }
}

/// The gallery window. Follows the folder, so captures, edits and deletions show up by themselves.
@MainActor
final class GalleryController: NSObject, NSWindowDelegate, CardDelegate {
    /// Shared with the editor's navigation; back to newest first when the gallery closes.
    static var oldestFirst = false

    private let library: Library
    private let openEditor: (URL, NSScreen) -> Void
    private let window: GalleryWindow
    private let view = GalleryView(frame: .zero)
    private var watcher: DispatchSourceFileSystemObject?
    private var reloadScheduled = false
    private var closing = false
    var onClose: () -> Void = {}

    init(library: Library, openEditor: @escaping (URL, NSScreen) -> Void) {
        self.library = library
        self.openEditor = openEditor
        window = GalleryWindow(contentRect: NSRect(x: 0, y: 0, width: 1000, height: 700),
                               styleMask: [.titled, .closable, .miniaturizable, .resizable], backing: .buffered, defer: false)
        super.init()
        window.title = Loc.s("Snaphint · Галерея", "Snaphint · Gallery")
        window.contentView = view
        window.contentMinSize = NSSize(width: 560, height: 360)
        window.delegate = self
        window.isReleasedWhenClosed = false
        window.animationBehavior = .none
        window.appearance = NSAppearance(named: .aqua)
        window.collectionBehavior = [.moveToActiveSpace, .fullScreenAuxiliary]
        window.onFind = { [weak self] in self?.focusSearch() }
        window.onDelete = { [weak self] in
            guard let self, let item = view.hoveredItem else { return false }
            delete(item)
            return true
        }
        view.delegate = self
        view.onSort = { [weak self] in
            Self.oldestFirst.toggle()
            self?.view.setSort(oldestFirst: Self.oldestFirst)
            self?.reload()
        }
    }

    func show(on screen: NSScreen) {
        if !window.isVisible, !window.isMiniaturized {
            fit(to: screen.visibleFrame)
            reload()
            watch()
            window.alphaValue = 0
        }
        NSApp.activate(ignoringOtherApps: true)
        if window.isMiniaturized { window.deminiaturize(nil) }
        window.makeKeyAndOrderFront(nil)
        window.makeFirstResponder(nil) // not the search field: Backspace deletes the card under the mouse
        fade(to: 1)
    }

    /// As many cards as fit in 92 % of the screen (at most 5), 85 % of its height, centred.
    private func fit(to area: NSRect) {
        let scroller = NSScroller.preferredScrollerStyle == .legacy ? NSScroller.scrollerWidth(for: .regular, scrollerStyle: .legacy) : 0
        let edges = 2 * GalleryView.inset - GalleryView.spacing + scroller, card = GalleryView.cardWidth + GalleryView.spacing
        let columns = max(1, min(5, ((area.width * 0.92 - edges) / card).rounded(.down)))
        let width = max(window.contentMinSize.width, columns * card + edges), height = (area.height * 0.85).rounded()
        window.setFrame(NSRect(x: (area.midX - width / 2).rounded(), y: (area.midY - height / 2).rounded(), width: width, height: height), display: false)
        view.layoutSubtreeIfNeeded()
    }

    private func reload() {
        let windows = library.windows()
        view.setItems(library.list(oldestFirst: Self.oldestFirst, videos: true).compactMap { url in
            var fresh = url
            fresh.removeAllCachedResourceValues()
            guard let stamp = try? fresh.resourceValues(forKeys: [.contentModificationDateKey]).contentModificationDate else { return nil }
            return GalleryItem(url: url, stamp: stamp, window: windows[url.lastPathComponent])
        })
    }

    private func watch() {
        try? FileManager.default.createDirectory(at: library.folder, withIntermediateDirectories: true)
        let folder = Darwin.open(library.folder.path, O_EVTONLY)
        guard folder >= 0 else { return }
        let source = DispatchSource.makeFileSystemObjectSource(fileDescriptor: folder, eventMask: [.write], queue: .main)
        source.setEventHandler { [weak self] in MainActor.assumeIsolated { self?.scheduleReload() } }
        source.setCancelHandler { Darwin.close(folder) }
        source.resume()
        watcher = source
    }

    private func scheduleReload() {
        guard !reloadScheduled else { return }
        reloadScheduled = true
        DispatchQueue.main.asyncAfter(deadline: .now() + 0.3) { [weak self] in
            self?.reloadScheduled = false
            self?.reload()
        }
    }

    private func focusSearch() { window.makeFirstResponder(view.search) }

    // MARK: Cards

    private var screen: NSScreen? { window.screen ?? NSScreen.main }

    func open(_ item: GalleryItem) {
        if !closing, let screen { openEditor(item.url, screen) }
    }

    func copy(_ item: GalleryItem) {
        guard !closing, let screen else { return }
        if item.url.isVideo {
            Library.copy(file: item.url)
            close()
            return Toast.show(Loc.s("Відео скопійовано: вставте його через ⌘V", "Video copied: paste it with ⌘V"), on: screen)
        }
        guard let png = try? Data(contentsOf: item.url) else {
            return Toast.show(Loc.s("Не вдалося відкрити знімок", "Couldn't open the screenshot"), on: screen, kind: .error)
        }
        Library.copy(png: PngText.strip(png))
        close()
        Toast.show(Loc.s("Знімок скопійовано", "Screenshot copied"), on: screen)
    }

    func copyLink(_ item: GalleryItem) {
        guard !closing, let screen, let url = item.window?.url, !url.isEmpty else { return }
        Library.copy(text: url)
        Toast.show(Loc.s("Лінк скопійовано", "Link copied"), on: screen)
    }

    func reveal(_ item: GalleryItem) { NSWorkspace.shared.activateFileViewerSelecting([item.url]) }

    func delete(_ item: GalleryItem) {
        guard !closing, let screen else { return }
        do {
            try library.trash(item.url)
            Toast.show(Loc.s("Переміщено в Смітник", "Moved to Trash"), on: screen)
        } catch {
            Toast.show(Loc.s("Не вдалося видалити", "Couldn't delete"), on: screen, kind: .error)
        }
        reload()
    }

    // MARK: Window

    private func fade(to alpha: CGFloat, done: @escaping @MainActor () -> Void = {}) { Fade.run([window], to: alpha, done: done) }

    func close() {
        guard !closing else { return }
        closing = true
        watcher?.cancel()
        fade(to: 0) { [self] in
            window.close()
            Self.oldestFirst = false
            onClose()
        }
    }

    func windowShouldClose(_ sender: NSWindow) -> Bool {
        close()
        return false
    }
}

final class GalleryWindow: NSWindow {
    var onFind: () -> Void = {}
    var onDelete: () -> Bool = { false }

    @objc func findInGallery(_ sender: Any?) { onFind() }

    override func keyDown(with event: NSEvent) {
        let plain = event.modifierFlags.intersection([.command, .control, .option]).isEmpty
        if plain, event.keyCode == 51 || event.keyCode == 117, !event.isARepeat, onDelete() { return }
        super.keyDown(with: event)
    }
}
