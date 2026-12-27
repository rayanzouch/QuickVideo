import Cocoa

@MainActor final class Controller: NSObject, NSApplicationDelegate {
    private let prefs = UserDefaults.standard
    private let shortcut = HotKey()
    private var item: NSStatusItem!
    private var policy: Policy!
    private var state = "idle"
    private var session: Session?
    private var deadline: Timer?
    private var quitting = false
    private var last: URL?
    private var folder: URL {
        prefs.url(forKey: "folder") ?? FileManager.default.urls(for: .moviesDirectory,
            in: .userDomainMask)[0].appendingPathComponent("QuickVideo", isDirectory: true)
    }
    private var fps: Int {
        let saved = prefs.integer(forKey: "fps")
        return policy.frameRates.contains(saved) ? saved : policy.defaults.fps
    }
    private var limit: Int { min(policy.maxSeconds, max(0, prefs.integer(forKey: "seconds"))) }

    func applicationDidFinishLaunching(_ notification: Notification) {
        do {
            guard let url = Bundle.main.url(forResource: "policy", withExtension: "json")
            else { throw CocoaError(.fileNoSuchFile) }
            policy = try Policy.read(url)
        } catch { warn(error.localizedDescription); NSApp.terminate(nil); return }
        item = NSStatusBar.system.statusItem(withLength: NSStatusItem.variableLength)
        shortcut.pressed = { [weak self] in self?.toggle() }
        let bound = shortcut.bind(prefs.integer(forKey: "shortcut"))
        refresh()
        if !bound { warn("Raccourci indisponible. Choisis-en un autre dans le menu QuickVideo.") }
    }

    private func warn(_ text: String) {
        NSApp.activate(ignoringOtherApps: true)
        let alert = NSAlert()
        alert.messageText = "QuickVideo"
        alert.informativeText = text
        alert.runModal()
    }
    private func entry(_ menu: NSMenu, _ text: String, _ action: Selector?, tag: Int = 0,
                       checked: Bool = false, enabled: Bool = true) {
        let row = NSMenuItem(title: text, action: action, keyEquivalent: "")
        row.target = self
        row.tag = tag
        row.state = checked ? .on : .off
        row.isEnabled = enabled && action != nil
        menu.addItem(row)
    }
    private func submenu(_ menu: NSMenu, _ text: String) -> NSMenu {
        let sub = NSMenu()
        sub.autoenablesItems = false
        let row = NSMenuItem(title: text, action: nil, keyEquivalent: "")
        row.submenu = sub
        row.isEnabled = state == "idle"
        menu.addItem(row)
        return sub
    }

    private func refresh(_ signal: String? = nil) {
        if let signal = signal { state = policy.next(state, signal) }
        let idle = state == "idle"
        let menu = NSMenu()
        menu.autoenablesItems = false
        let glyph = idle ? "record.circle" : "stop.circle.fill"
        item.button?.image = NSImage(systemSymbolName: glyph, accessibilityDescription: "QuickVideo")
        item.button?.contentTintColor = idle ? nil : .systemRed
        let title = ["idle": "Enregistrer", "starting": "Annuler le démarrage",
                     "recording": "Arrêter", "stopping": "Finalisation…"][state] ?? "QuickVideo"
        let keys = shortcut.current.map { HotKey.names[$0] } ?? ""
        item.button?.toolTip = "QuickVideo  ·  " + title + "  " + keys
        entry(menu, title + "      " + keys, #selector(toggle), enabled: state != "stopping")
        entry(menu, "Écran principal   ·   MP4   ·   Jusqu’à 1080p", nil)
        menu.addItem(.separator())
        entry(menu, "Son du Mac", #selector(flip(_:)), tag: 0, checked: prefs.bool(forKey: "audio"), enabled: idle)
        entry(menu, "Microphone", #selector(flip(_:)), tag: 1, checked: prefs.bool(forKey: "mic"), enabled: idle)
        let rates = submenu(menu, "Fluidité   ·   \(fps) i/s")
        for value in policy.frameRates {
            entry(rates, "\(value) i/s", #selector(rate(_:)), tag: value, checked: fps == value)
        }
        let keysMenu = submenu(menu, "Raccourci")
        for (i, label) in HotKey.names.enumerated() {
            entry(keysMenu, label, #selector(bind(_:)), tag: i, checked: shortcut.current == i)
        }
        entry(menu, limit == 0 ? "Arrêt manuel…" : "Durée max.   ·   \(limit) s…",
              #selector(duration), enabled: idle)
        menu.addItem(.separator())
        entry(menu, "Copier le fichier après l’arrêt", #selector(flip(_:)), tag: 2,
              checked: prefs.bool(forKey: "copy"), enabled: idle)
        entry(menu, "Choisir le dossier…", #selector(choose), enabled: idle)
        entry(menu, "Ouvrir les clips", #selector(openFolder))
        if last != nil { entry(menu, "Afficher le dernier clip", #selector(reveal)) }
        menu.addItem(.separator())
        entry(menu, "Quitter QuickVideo", #selector(quit))
        item.menu = menu
    }

    @objc private func flip(_ row: NSMenuItem) {
        let key = ["audio", "mic", "copy"][row.tag]
        prefs.set(!prefs.bool(forKey: key), forKey: key)
        refresh()
    }
    @objc private func rate(_ row: NSMenuItem) { prefs.set(row.tag, forKey: "fps"); refresh() }
    @objc private func bind(_ row: NSMenuItem) {
        if shortcut.bind(row.tag) { prefs.set(row.tag, forKey: "shortcut"); refresh() }
        else { warn("Raccourci déjà utilisé.") }
    }
    @objc private func duration() {
        let alert = NSAlert()
        alert.messageText = "Durée maximale en secondes"
        alert.informativeText = "0 pour arrêter uniquement avec le raccourci ou le menu."
        let field = NSTextField(string: String(limit))
        field.frame.size = NSSize(width: 200, height: 24)
        alert.accessoryView = field
        alert.addButton(withTitle: "Enregistrer")
        alert.addButton(withTitle: "Annuler")
        NSApp.activate(ignoringOtherApps: true)
        guard alert.runModal() == .alertFirstButtonReturn else { return }
        guard let value = Int(field.stringValue), (0...policy.maxSeconds).contains(value)
        else { warn("Entre une valeur de 0 à \(policy.maxSeconds)."); return }
        prefs.set(value, forKey: "seconds")
        refresh()
    }
    @objc private func choose() {
        let dialog = NSOpenPanel()
        dialog.canChooseDirectories = true
        dialog.canChooseFiles = false
        dialog.canCreateDirectories = true
        dialog.directoryURL = folder
        NSApp.activate(ignoringOtherApps: true)
        if dialog.runModal() == .OK, let url = dialog.url { prefs.set(url, forKey: "folder") }
    }
    @objc private func openFolder() {
        do {
            try FileManager.default.createDirectory(at: folder, withIntermediateDirectories: true)
            NSWorkspace.shared.open(folder)
        } catch { warn(error.localizedDescription) }
    }
    @objc private func reveal() {
        if let last = last { NSWorkspace.shared.activateFileViewerSelecting([last]) }
    }
    @objc private func toggle() {
        guard state != "stopping", !quitting else { return }
        refresh("toggle")
        if let session = session {
            deadline?.invalidate()
            session.stop()
            return
        }
        let opts = Options(folder: folder, fps: fps, audio: prefs.bool(forKey: "audio"),
                           mic: prefs.bool(forKey: "mic"))
        let capture = Session(opts, policy: policy)
        session = capture
        capture.onReady = { [weak self] in
            guard let self = self, self.state == "starting" else { return }
            self.refresh("ready")
            if self.limit > 0 {
                let timer = Timer(timeInterval: Double(self.limit), repeats: false) { [weak self] _ in
                    DispatchQueue.main.async { if self?.state == "recording" { self?.toggle() } }
                }
                RunLoop.main.add(timer, forMode: .common)
                self.deadline = timer
            }
        }
        capture.onEnd = { [weak self] result in self?.finish(result) }
        Task { await capture.start() }
    }
    private func finish(_ result: Result<URL?, Error>) {
        deadline?.invalidate()
        deadline = nil
        session = nil
        switch result {
        case .success(let url):
            if let url = url {
                last = url
                if prefs.bool(forKey: "copy") {
                    NSPasteboard.general.clearContents()
                    NSPasteboard.general.writeObjects([url as NSURL])
                }
            }
            refresh("done")
        case .failure(let error):
            refresh("failed")
            warn(error.localizedDescription)
        }
        if quitting { NSApp.reply(toApplicationShouldTerminate: true) }
    }
    @objc private func quit() { NSApp.terminate(nil) }
    func applicationShouldTerminate(_ sender: NSApplication) -> NSApplication.TerminateReply {
        guard let session = session else { return .terminateNow }
        quitting = true
        deadline?.invalidate()
        if state != "stopping" { refresh("toggle"); session.stop() }
        return .terminateLater
    }
}

let app = NSApplication.shared
let controller = Controller()
app.setActivationPolicy(.accessory)
app.delegate = controller
app.run()
