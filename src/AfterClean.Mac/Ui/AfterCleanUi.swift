// Draws the windows of the macOS app and reports what the user does. All decisions and texts are
// in App/MacApp.cs. The functions named ac_ are called from App/Ui.cs.
import AppKit
import ServiceManagement

struct MenuView: Decodable {
    struct Entry: Decodable { let type: String; let title: String; let enabled: Bool }
    let status: String
    let items: [Entry]
}

struct CardView: Decodable {
    let title: String
    let lines: [[String]]
    let status: String
    let keep: String
    let keepEnabled: Bool
    let recycle: String
    let recycleEnabled: Bool
    let recycleVisible: Bool
}

struct SettingsView: Decodable {
    let title, foldersLabel: String
    let folders: [String]
    let add, remove, error, startupLabel: String
    let startup: Bool
    let languages: [String]
    let language: Int
    let note, save, cancel: String
}

struct HistoryView: Decodable {
    let title, empty: String
    let columns: [String]
    let rows: [[String]]
}

private var onEvent: (@convention(c) (UnsafePointer<CChar>) -> Void)?
private var onWake: (@convention(c) () -> Void)?

private func send(_ type: String, _ values: [String: Any] = [:]) {
    var message = values
    message["type"] = type
    guard let data = try? JSONSerialization.data(withJSONObject: message),
          let text = String(data: data, encoding: .utf8) else { return }
    text.withCString { onEvent?($0) }
}

private func label(_ text: String, width: CGFloat? = nil, color: NSColor = .labelColor) -> NSTextField {
    let field = width == nil ? NSTextField(labelWithString: text) : NSTextField(wrappingLabelWithString: text)
    field.textColor = color
    field.isSelectable = false
    if let width {
        field.preferredMaxLayoutWidth = width
        field.widthAnchor.constraint(lessThanOrEqualToConstant: width).isActive = true
    }
    return field
}

private func stack(_ views: [NSView], vertical: Bool = true, spacing: CGFloat = 8) -> NSStackView {
    let stack = NSStackView(views: views)
    stack.orientation = vertical ? .vertical : .horizontal
    stack.alignment = vertical ? .leading : .centerY
    stack.spacing = spacing
    return stack
}

/// Buttons at the right edge of the content, which is as wide as its widest view.
private func alignRight(_ row: NSStackView, in content: NSStackView) {
    let space = NSView()
    space.setContentHuggingPriority(.init(1), for: .horizontal)
    row.insertArrangedSubview(space, at: 0)
    row.widthAnchor.constraint(equalTo: content.widthAnchor).isActive = true
}

private func fill(_ window: NSWindow, _ content: NSView, inset: CGFloat = 18) {
    let host = NSView()
    content.translatesAutoresizingMaskIntoConstraints = false
    host.addSubview(content)
    NSLayoutConstraint.activate([
        content.leadingAnchor.constraint(equalTo: host.leadingAnchor, constant: inset),
        content.trailingAnchor.constraint(equalTo: host.trailingAnchor, constant: -inset),
        content.topAnchor.constraint(equalTo: host.topAnchor, constant: inset),
        content.bottomAnchor.constraint(equalTo: host.bottomAnchor, constant: -inset),
    ])
    window.contentView = host
}

/// One suggestion in the corner of the screen. Never takes the focus by itself.
private final class CardPanel: NSPanel, NSWindowDelegate {
    init() {
        super.init(contentRect: .zero, styleMask: [.titled, .closable, .nonactivatingPanel], backing: .buffered, defer: true)
        level = .floating
        title = "AfterClean"
        hidesOnDeactivate = false
        isReleasedWhenClosed = false
        becomesKeyOnlyIfNeeded = true
        collectionBehavior = [.canJoinAllSpaces, .fullScreenAuxiliary]
        delegate = self
    }

    func update(_ view: CardView) {
        let title = label(view.title, width: 400)
        title.font = .boldSystemFont(ofSize: NSFont.systemFontSize + 1)
        let grid = NSGridView(views: view.lines.map { line in
            let value = label(line[1])
            value.lineBreakMode = .byTruncatingMiddle
            value.toolTip = line[1]
            value.setContentCompressionResistancePriority(.defaultLow, for: .horizontal)
            value.widthAnchor.constraint(equalToConstant: 290).isActive = true
            return [label(line[0], color: .secondaryLabelColor), value]
        })
        grid.rowSpacing = 5
        grid.columnSpacing = 12

        // No key equivalents: a key must never move a file.
        let keep = NSButton(title: view.keep, target: self, action: #selector(keepFile))
        keep.isEnabled = view.keepEnabled
        let recycle = NSButton(title: view.recycle, target: self, action: #selector(recycleFile))
        recycle.isEnabled = view.recycleEnabled
        recycle.isHidden = !view.recycleVisible
        standardWindowButton(.closeButton)?.isEnabled = view.keepEnabled

        var views: [NSView] = [title, grid]
        if !view.status.isEmpty { views.append(label(view.status, width: 400)) }
        let buttons = stack([keep, recycle], vertical: false)
        views.append(buttons)
        let content = stack(views, spacing: 12)
        alignRight(buttons, in: content)
        fill(self, content, inset: 16)

        contentView?.layoutSubtreeIfNeeded()
        setContentSize(contentView!.fittingSize)
        if let area = (NSScreen.screens.first ?? NSScreen.main)?.visibleFrame {
            setFrameTopLeftPoint(NSPoint(x: area.maxX - frame.width - 12, y: area.maxY - 12))
        }
        if !isVisible { orderFrontRegardless() }
    }

    func windowShouldClose(_ sender: NSWindow) -> Bool {
        send("keep")
        return false // The app closes the card itself.
    }

    @objc private func keepFile() { send("keep") }
    @objc private func recycleFile() { send("recycle") }
}

private final class SettingsWindow: NSWindow, NSWindowDelegate, NSTableViewDataSource, NSTableViewDelegate {
    private let table = NSTableView()
    private let startup = NSButton(checkboxWithTitle: "", target: nil, action: nil)
    private let languages = NSPopUpButton()
    private var folders: [String] = []

    init() {
        super.init(contentRect: .zero, styleMask: [.titled, .closable], backing: .buffered, defer: true)
        isReleasedWhenClosed = false
        delegate = self
        table.addTableColumn(NSTableColumn(identifier: .init("folder")))
        table.headerView = nil
        table.dataSource = self
        table.delegate = self
    }

    func update(_ view: SettingsView) {
        title = view.title
        folders = view.folders
        table.reloadData()
        let scroll = NSScrollView()
        scroll.documentView = table
        scroll.hasVerticalScroller = true
        scroll.borderType = .bezelBorder
        scroll.widthAnchor.constraint(equalToConstant: 440).isActive = true
        scroll.heightAnchor.constraint(equalToConstant: 100).isActive = true

        startup.title = view.startupLabel
        startup.state = view.startup ? .on : .off
        languages.removeAllItems()
        languages.addItems(withTitles: view.languages)
        languages.selectItem(at: view.language)

        let save = NSButton(title: view.save, target: self, action: #selector(saveAll))
        save.keyEquivalent = "\r"
        let cancel = NSButton(title: view.cancel, target: self, action: #selector(cancelAll))
        cancel.keyEquivalent = "\u{1b}"
        var views: [NSView] = [
            label(view.foldersLabel), scroll,
            stack([
                NSButton(title: view.add, target: self, action: #selector(addFolder)),
                NSButton(title: view.remove, target: self, action: #selector(removeFolder)),
            ], vertical: false),
        ]
        if !view.error.isEmpty { views.append(label(view.error, width: 440, color: .systemRed)) }
        let buttons = stack([cancel, save], vertical: false)
        views += [
            startup,
            stack([label("언어 / Language"), languages], vertical: false),
            label(view.note, width: 440, color: .secondaryLabelColor),
            buttons,
        ]
        let content = stack(views, spacing: 12)
        alignRight(buttons, in: content)
        fill(self, content)
        contentView?.layoutSubtreeIfNeeded()
        setContentSize(contentView!.fittingSize)
        if !isVisible { center() }
        NSApp.activate(ignoringOtherApps: true)
        makeKeyAndOrderFront(nil)
    }

    private var choices: [String: Any] {
        ["startup": startup.state == .on, "language": languages.indexOfSelectedItem]
    }

    @objc private func addFolder() {
        let panel = NSOpenPanel()
        panel.canChooseFiles = false
        panel.canChooseDirectories = true
        panel.beginSheetModal(for: self) { [self] response in
            if response == .OK, let path = panel.url?.path {
                send("addFolder", choices.merging(["path": path]) { $1 })
            }
        }
    }

    @objc private func removeFolder() {
        if table.selectedRow >= 0 {
            send("removeFolder", choices.merging(["index": table.selectedRow]) { $1 })
        }
    }

    @objc private func saveAll() { send("save", choices) }
    @objc private func cancelAll() { close() }

    func windowWillClose(_ notification: Notification) { send("settingsClosed") }
    func numberOfRows(in tableView: NSTableView) -> Int { folders.count }
    func tableView(_ tableView: NSTableView, viewFor column: NSTableColumn?, row: Int) -> NSView? {
        let field = label(folders[row])
        field.lineBreakMode = .byTruncatingMiddle
        field.toolTip = folders[row]
        return field
    }
}

/// Recent results, including the files that were left alone and why.
private final class HistoryWindow: NSWindow, NSWindowDelegate, NSTableViewDataSource, NSTableViewDelegate {
    private let table = NSTableView()
    private var rows: [[String]] = []

    init() {
        super.init(
            contentRect: NSRect(x: 0, y: 0, width: 900, height: 360),
            styleMask: [.titled, .closable, .resizable], backing: .buffered, defer: true)
        isReleasedWhenClosed = false
        delegate = self
        table.dataSource = self
        table.delegate = self
        table.usesAlternatingRowBackgroundColors = true
        let scroll = NSScrollView()
        scroll.documentView = table
        scroll.hasVerticalScroller = true
        contentView = scroll
        for (index, width) in [130, 220, 150, 370].enumerated() {
            let column = NSTableColumn(identifier: .init(String(index)))
            column.width = CGFloat(width)
            table.addTableColumn(column)
        }
        center()
    }

    func update(_ view: HistoryView) {
        title = view.title
        rows = view.rows.isEmpty ? [["", view.empty, "", ""]] : view.rows
        for (column, name) in zip(table.tableColumns, view.columns) { column.title = name }
        table.reloadData()
        NSApp.activate(ignoringOtherApps: true)
        makeKeyAndOrderFront(nil)
    }

    func windowWillClose(_ notification: Notification) { send("historyClosed") }
    func numberOfRows(in tableView: NSTableView) -> Int { rows.count }
    func tableView(_ tableView: NSTableView, viewFor column: NSTableColumn?, row: Int) -> NSView? {
        guard let column, let index = Int(column.identifier.rawValue) else { return nil }
        let field = label(rows[row][index])
        field.lineBreakMode = .byTruncatingTail
        field.toolTip = rows[row][index]
        return field
    }
}

private final class AppDelegate: NSObject, NSApplicationDelegate, NSMenuDelegate {
    private var item: NSStatusItem?
    private let menu = NSMenu()
    private var timer: Timer?
    private lazy var card = CardPanel()
    private lazy var settings = SettingsWindow()
    private lazy var history = HistoryWindow()

    func applicationDidFinishLaunching(_ notification: Notification) {
        let item = NSStatusBar.system.statusItem(withLength: NSStatusItem.squareLength)
        item.button?.image = NSImage(systemSymbolName: "archivebox", accessibilityDescription: "AfterClean")
        menu.delegate = self
        menu.autoenablesItems = false
        item.menu = menu
        self.item = item
        send("ready")
    }

    /// Opening the app again while it runs, for example if the menu bar has no room for the icon.
    func applicationShouldHandleReopen(_ sender: NSApplication, hasVisibleWindows: Bool) -> Bool {
        send("settings")
        return false
    }

    func applicationShouldTerminate(_ sender: NSApplication) -> NSApplication.TerminateReply {
        // Not from within this call: the answer must come after the reply below.
        DispatchQueue.main.async { send("quit") }
        return .terminateLater
    }

    func menuNeedsUpdate(_ menu: NSMenu) { send("menu") }

    @objc private func choose(_ sender: NSMenuItem) {
        guard let type = sender.representedObject as? String else { return }
        if type == "quit" { NSApp.terminate(nil) } else { send(type) }
    }

    func show(_ window: String, _ json: Data) {
        func read<T: Decodable>(_ type: T.Type) -> T? { try? JSONDecoder().decode(type, from: json) }
        switch window {
        case "menu":
            guard let view = read(MenuView.self) else { return }
            menu.removeAllItems()
            let status = menu.addItem(withTitle: view.status, action: nil, keyEquivalent: "")
            status.isEnabled = false
            menu.addItem(.separator())
            for entry in view.items {
                if entry.type == "quit" { menu.addItem(.separator()) }
                let row = menu.addItem(withTitle: entry.title, action: #selector(choose), keyEquivalent: "")
                row.target = self
                row.representedObject = entry.type
                row.isEnabled = entry.enabled
            }
            item?.button?.toolTip = "AfterClean - \(view.status)"
        case "card":
            timer?.invalidate()
            timer = nil
            guard let view = read(CardView.self) else { return card.orderOut(nil) }
            card.update(view)
            let timer = Timer(timeInterval: 1, repeats: true) { _ in send("tick") }
            RunLoop.main.add(timer, forMode: .common)
            self.timer = timer
        case "settings":
            if let view = read(SettingsView.self) { settings.update(view) } else { settings.close() }
        case "history":
            if let view = read(HistoryView.self) { history.update(view) }
        case "alert":
            if let text = read(String.self) { DispatchQueue.main.async { showAlert(text) } }
        default:
            break
        }
    }
}

private func showAlert(_ text: String) {
    let alert = NSAlert()
    alert.messageText = "AfterClean"
    alert.informativeText = text
    NSApp.activate(ignoringOtherApps: true)
    alert.runModal()
}

private func onMain(_ work: @escaping () -> Void) {
    if Thread.isMainThread { work() } else { DispatchQueue.main.async(execute: work) }
}

private let delegate = AppDelegate()

@_cdecl("ac_run")
public func acRun(
    _ event: @escaping @convention(c) (UnsafePointer<CChar>) -> Void, _ wake: @escaping @convention(c) () -> Void
) {
    onEvent = event
    onWake = wake
    let app = NSApplication.shared
    app.setActivationPolicy(.accessory)
    app.delegate = delegate
    app.run()
}

@_cdecl("ac_wake")
public func acWake() {
    // Also while a menu or an alert is open.
    CFRunLoopPerformBlock(CFRunLoopGetMain(), CFRunLoopMode.commonModes.rawValue) { onWake?() }
    CFRunLoopWakeUp(CFRunLoopGetMain())
}

@_cdecl("ac_show")
public func acShow(_ window: UnsafePointer<CChar>, _ json: UnsafePointer<CChar>) {
    let name = String(cString: window)
    let data = Data(String(cString: json).utf8)
    onMain { delegate.show(name, data) }
}

@_cdecl("ac_alert")
public func acAlert(_ text: UnsafePointer<CChar>) {
    _ = NSApplication.shared
    NSApp.setActivationPolicy(.accessory)
    showAlert(String(cString: text))
}

/// Ends the process after the app has finished its work.
@_cdecl("ac_quit")
public func acQuit() {
    onMain { NSApp.reply(toApplicationShouldTerminate: true) }
}

/// Moves to the Trash or leaves the file in place. There is no other way of removing a file here.
@_cdecl("ac_trash")
public func acTrash(_ path: UnsafePointer<CChar>) -> Int32 {
    do {
        try FileManager.default.trashItem(at: URL(fileURLWithPath: String(cString: path)), resultingItemURL: nil)
        return 1
    } catch {
        return 0
    }
}

/// Automatic start at login: 1 on, 0 off, anything else only asks. Returns the state afterwards.
@_cdecl("ac_login")
public func acLogin(_ change: Int32) -> Int32 {
    let service = SMAppService.mainApp
    if change == 1 { try? service.register() }
    if change == 0 { try? service.unregister() }
    return service.status == .enabled ? 1 : 0
}

@_cdecl("ac_language")
public func acLanguage(_ buffer: UnsafeMutablePointer<CChar>, _ size: Int32) {
    strlcpy(buffer, Locale.preferredLanguages.first ?? "en", Int(size))
}
