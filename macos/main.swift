import AppKit

struct Board: Equatable {
    let model: String
    let transport: String
    let serial: String
    var label: String { "\(model)    USB #\(transport)    \(serial)" }

    init?(_ line: Substring) {
        let fields = line.split(whereSeparator: { $0.isWhitespace }).map(String.init)
        guard fields.count >= 6, fields[1] == "device", fields.contains("product:Divoom"),
              fields.contains("device:divoom_log_v1"),
              let m = fields.first(where: { $0.hasPrefix("model:") }),
              let id = fields.first(where: { $0.hasPrefix("transport_id:") }),
              let number = UInt64(id.dropFirst(13)), number > 0 else { return nil }
        model = String(m.dropFirst(6))
        transport = String(number)
        serial = fields[0]
    }
}

let bridge = Bundle.main.executableURL!.deletingLastPathComponent().appendingPathComponent("divoom-adb")

func discover() throws -> [Board] {
    let child = Process(), pipe = Pipe()
    child.executableURL = bridge
    child.arguments = ["devices", "-l"]
    child.standardOutput = pipe
    try child.run()
    let data = pipe.fileHandleForReading.readDataToEndOfFile()
    child.waitUntilExit()
    guard child.terminationStatus == 0 else { throw CocoaError(.fileReadUnknown) }
    return String(decoding: data, as: UTF8.self).split(separator: "\n")
        .compactMap(Board.init).sorted { $0.transport < $1.transport }
}

final class Viewer: NSObject, NSApplicationDelegate {
    let window = NSWindow(contentRect: NSRect(x:0, y:0, width:1024, height:640),
        styleMask:[.titled, .closable, .miniaturizable, .resizable], backing:.buffered, defer:false)
    let log = NSTextView()
    let devices = NSPopUpButton()
    let search = NSSearchField()
    let pause = NSButton()
    let updateButton = NSButton()
    let autoSave = NSButton()
    let storage = NSTextField(labelWithString:"")
    var history = SessionLog(nil)
    var lastModel = ""
    let readers = DispatchGroup()
    var offer: Update?
    let state = NSTextField(labelWithString: "正在查找 USB 设备…")
    let size = NSTextField(labelWithString: "")
    var boards = [Board]()
    var chosen: String?
    var active: String?
    var last: String?
    var process: Process?
    var input: Pipe?
    var scanning = false, paused = false, ready = false
    var received = 0
    var pending = Data()
    var waiting = ""
    var retry = Date.distantPast
    let ansi = try! NSRegularExpression(pattern: "\u{1b}\\[[0-?]*[ -/]*[@-~]")

    func applicationDidFinishLaunching(_ note: Notification) {
        let main = NSMenu()
        let appMenu = NSMenu()
        main.addItem(withTitle: "Divoom USB Log", action:nil, keyEquivalent:"").submenu = appMenu
        appMenu.addItem(withTitle:"退出", action:#selector(NSApplication.terminate(_:)), keyEquivalent:"q")
        let edit = NSMenu(title:"编辑")
        main.addItem(withTitle:"编辑", action:nil, keyEquivalent:"").submenu = edit
        for (name, selector, key) in [("全选","selectAll:","a"),("复制","copy:","c"),("粘贴","paste:","v")] {
            edit.addItem(withTitle:name, action:Selector(selector), keyEquivalent:key)
        }
        edit.addItem(withTitle:"查找", action:#selector(focusSearch), keyEquivalent:"f").target = self
        NSApp.mainMenu = main
        window.title = "Divoom USB Log  " + Update.current
        window.isReleasedWhenClosed = false
        window.minSize = NSSize(width:900,height:390)
        let title = NSTextField(labelWithString:"Divoom  /  USB 日志")
        title.font = .boldSystemFont(ofSize:17)
        search.placeholderString = "搜索日志"
        search.target = self
        search.action = #selector(findNext)
        search.sendsWholeSearchString = true
        search.widthAnchor.constraint(equalToConstant:180).isActive = true
        pause.title = "暂停显示"
        pause.bezelStyle = .rounded
        pause.target = self
        pause.action = #selector(toggle)
        updateButton.title = "检查更新"
        updateButton.bezelStyle = .rounded
        updateButton.target = self
        updateButton.action = #selector(manualCheck)
        let bar = NSStackView(views:[title,NSView(),search,
            NSButton(title:"查找",target:self,action:#selector(findNext)),pause,
            NSButton(title:"清屏",target:self,action:#selector(clear)),
            NSButton(title:"手动保存",target:self,action:#selector(save)),updateButton])
        devices.target = self
        devices.action = #selector(selectBoard)
        devices.isHidden = true
        let scroll = NSScrollView()
        scroll.hasVerticalScroller = true
        scroll.hasHorizontalScroller = true
        log.isEditable = false
        log.isRichText = false
        log.isSelectable = true
        log.allowsUndo = false
        log.backgroundColor = NSColor(calibratedRed:0.06,green:0.09,blue:0.13,alpha:1)
        log.textContainerInset = NSSize(width:12,height:10)
        log.autoresizingMask = [.width]
        log.isVerticallyResizable = true
        log.isHorizontallyResizable = true
        log.maxSize = NSSize(width:CGFloat.greatestFiniteMagnitude, height:CGFloat.greatestFiniteMagnitude)
        log.textContainer?.containerSize = log.maxSize
        log.textContainer?.widthTracksTextView = false
        scroll.documentView = log
        let footer = NSStackView(views:[state,NSView(),size])
        autoSave.bezelStyle = .rounded
        autoSave.target = self
        autoSave.action = #selector(toggleSaving)
        storage.lineBreakMode = .byTruncatingMiddle
        storage.setContentCompressionResistancePriority(.defaultLow, for:.horizontal)
        let saveBar = NSStackView(views:[storage,NSView(),autoSave])
        let column = NSStackView(views:[bar,devices,scroll,saveBar,footer])
        column.orientation = .vertical
        column.alignment = .leading
        column.spacing = 10
        column.translatesAutoresizingMaskIntoConstraints = false
        let root = window.contentView!
        root.addSubview(column)
        for v in [bar,scroll,saveBar,footer] { v.widthAnchor.constraint(equalTo:column.widthAnchor).isActive = true }
        NSLayoutConstraint.activate([
            column.leadingAnchor.constraint(equalTo:root.leadingAnchor,constant:14),
            column.trailingAnchor.constraint(equalTo:root.trailingAnchor,constant:-14),
            column.topAnchor.constraint(equalTo:root.topAnchor,constant:12),
            column.bottomAnchor.constraint(equalTo:root.bottomAnchor,constant:-12)])
        window.center()
        window.makeKeyAndOrderFront(nil)
        NSApp.activate(ignoringOtherApps:true)
        storageStatus()
        chooseFolder()
        Timer.scheduledTimer(withTimeInterval:1.2,repeats:true) { [weak self] _ in
            self?.storageStatus()
            self?.scan()
        }
        scan()
        checkUpdates(manual:false)
    }

    func applicationShouldTerminateAfterLastWindowClosed(_ sender:NSApplication) -> Bool { true }
    func applicationWillTerminate(_ note:Notification) { stop() }

    func scan() {
        guard !scanning else { return }
        scanning = true
        DispatchQueue.global().async {
            let list = try? discover()
            DispatchQueue.main.async {
                self.scanning = false
                if let list = list { self.refresh(list) }
                else if self.process == nil { self.state.stringValue = "USB 枚举失败，正在重试" }
            }
        }
    }

    func refresh(_ list:[Board]) {
        let changed = boards != list
        if changed {
            boards = list
            devices.removeAllItems()
            devices.addItem(withTitle:"请选择 Divoom 设备")
            devices.addItems(withTitles:list.map { $0.label })
            devices.isHidden = list.count < 2
            if let idx = list.firstIndex(where:{$0.transport == chosen}) { devices.selectItem(at:idx+1) }
            else { chosen = nil }
        }
        let next = list.count == 1 ? list.first : list.first(where:{$0.transport == chosen})
        if active != next?.transport { stop() }
        guard let b = next else {
            state.stringValue = list.isEmpty ? "等待 Divoom 设备，请使用 USB 数据线并退出 U 盘模式" : "请选择设备"
            return
        }
        if changed && list.count == 1 { state.stringValue = "已发现 \(b.model)，正在确认连接…"; return }
        if process == nil && Date() >= retry { start(b) }
    }

    @objc func selectBoard() {
        let i = devices.indexOfSelectedItem
        chosen = i > 0 ? boards[i-1].transport : nil
        retry = .distantPast
        refresh(boards)
    }

    func stop() {
        let child = process
        process = nil
        input?.fileHandleForWriting.closeFile()
        input = nil
        active = nil
        pending.removeAll()
        if !waiting.isEmpty { append(waiting); waiting = "" }
        size.stringValue = ""
        if let p = child, readers.wait(timeout:.now()+0.6) == .timedOut {
            if p.isRunning { p.terminate() }
            readers.wait()
        }
        storageStatus()
    }

    func fail(_ text:String) {
        stop()
        state.stringValue = text
        retry = Date().addingTimeInterval(3)
    }

    func start(_ b:Board) {
        if last != b.transport || lastModel != b.model {
            clear()
            history = SessionLog(history.status.folder)
        }
        lastModel = b.model
        last = b.transport
        if paused { toggle() }
        let child = Process(), pipe = Pipe(), stdin = Pipe()
        child.executableURL = bridge
        child.arguments = ["-t",b.transport,"shell","-n","divoom_log"]
        child.standardOutput = pipe
        child.standardInput = stdin
        do { try child.run() } catch { fail("无法启动 USB 组件"); return }
        input = stdin
        process = child
        active = b.transport
        received = 0
        ready = false
        state.stringValue = "正在连接  ·  \(b.label)"
        DispatchQueue.main.asyncAfter(deadline:.now()+6) {
            if self.process === child && !self.ready { self.fail("日志握手超时，正在重试") }
        }
        let session = history
        DispatchQueue.global().async(group:readers) {
            var header = Data(), connected = false
            var failure = "日志握手失败"
            while true {
                var data = pipe.fileHandleForReading.availableData
                if data.isEmpty { break }
                if !connected {
                    header.append(data)
                    guard let i = header.firstIndex(of:10) else {
                        if header.count > 128 { break }
                        continue
                    }
                    let line = String(decoding:header[..<i],as:UTF8.self).trimmingCharacters(in:.whitespacesAndNewlines)
                    guard line == "DIVOOM_LOG/1 \(b.model)" else {
                        if line == "DIVOOM_LOG/1 BUSY" { failure = "日志通道已占用" }
                        break
                    }
                    session.begin(b.model)
                    connected = true
                    failure = "连接已断开，正在重试"
                    data = Data(header.dropFirst(i+1))
                }
                session.write(data)
                DispatchQueue.main.async { [data] in
                    if self.process === child { self.consume(data,b) }
                }
            }
            session.end()
            DispatchQueue.main.async { [failure] in
                if self.process === child { self.fail(failure) }
            }
        }
    }

    func consume(_ chunk:Data,_ b:Board) {
        pending.append(chunk)
        if !ready {
            ready = true
            storageStatus()
            state.stringValue = "已连接  ·  \(b.label)"
            append("── \(b.label) ──\n")
        }
        guard let end = pending.lastIndex(of:10).map({$0+1}) ?? (pending.count > 16384 ? pending.endIndex : nil) else { return }
        let data = pending[..<end]
        received += data.count
        let raw = String(decoding:data,as:UTF8.self).replacingOccurrences(of:"\r",with:"")
        pending.removeSubrange(..<end)
        let text = ansi.stringByReplacingMatches(in:raw,range:NSRange(location:0,length:raw.utf16.count),withTemplate:"")
        size.stringValue = "\(received) B    UTF-8"
        if paused {
            if waiting.utf8.count+text.utf8.count > 524288 { waiting = "[USB LOG] 显示缓冲区已满，略过部分日志\n" }
            waiting += text
        } else { append(text) }
    }

    func append(_ text:String) {
        guard let store = log.textStorage else { return }
        store.append(NSAttributedString(string:text,attributes:[
            .foregroundColor:NSColor(white:0.91,alpha:1), .font:NSFont.monospacedSystemFont(ofSize:13,weight:.regular)]))
        if store.length > 1048576 {
            store.deleteCharacters(in:NSRange(location:0,length:store.length-786432))
        }
        log.scrollToEndOfDocument(nil)
    }
    @objc func toggle() {
        paused.toggle()
        pause.title = paused ? "继续显示" : "暂停显示"
        if !paused { append(waiting); waiting = "" }
    }
    @objc func clear() { log.string = ""; waiting = "" }
    @objc func focusSearch() { window.makeFirstResponder(search) }
    @objc func findNext() {
        let q = search.stringValue
        if q.isEmpty { focusSearch(); return }
        if !paused { toggle() }
        let txt = log.string as NSString
        let start = NSMaxRange(log.selectedRange())
        var r = txt.range(of:q, options:.caseInsensitive,range:NSRange(location:start,length:txt.length-start))
        if r.location == NSNotFound { r = txt.range(of:q,options:.caseInsensitive) }
        if r.location == NSNotFound { NSSound.beep(); return }
        log.setSelectedRange(r)
        log.scrollRangeToVisible(r)
        window.makeFirstResponder(log)
    }
    func storageStatus() {
        let s = history.status
        autoSave.title = s.folder == nil ? "自动保存" : "停止自动保存"
        var text = "未开启自动保存 · 可手动保存最近 10 MiB"
        if let error = s.error { text = "自动保存失败 · " + error }
        else if let url = s.path { text = "正在保存 · " + url.path }
        else if let dir = s.folder { text = "等待连接 · 自动保存至 " + dir.path }
        storage.textColor = s.error == nil ? .secondaryLabelColor : .systemRed
        storage.stringValue = text + (s.truncated ? "  ·  缓冲已滚动" : "")
        storage.toolTip = storage.stringValue
    }

    func chooseFolder() {
        let picker = NSOpenPanel()
        picker.canChooseDirectories = true
        picker.canChooseFiles = false
        picker.canCreateDirectories = true
        picker.prompt = "自动保存"
        picker.message = "选择日志目录。取消后可手动保存最近 10 MiB。"
        picker.directoryURL = UserDefaults.standard.url(forKey:"LogFolder")
        if picker.runModal() == .OK, let url = picker.url {
            history.setFolder(url)
            UserDefaults.standard.set(url,forKey:"LogFolder")
        }
        storageStatus()
    }

    @objc func toggleSaving() {
        if history.status.folder == nil { chooseFolder() }
        else { history.setFolder(nil); storageStatus() }
    }

    @objc func save() {
        let panel = NSSavePanel(), snapshot = history.snapshot()
        guard !snapshot.isEmpty else {
            let alert = NSAlert()
            alert.messageText = "还没有可保存的日志。"
            alert.runModal()
            return
        }
        panel.nameFieldStringValue = SessionLog.name(lastModel,Date())
        panel.directoryURL = history.status.folder
        if panel.runModal() == .OK, let url = panel.url {
            if url.standardizedFileURL == history.status.path?.standardizedFileURL {
                let alert = NSAlert()
                alert.messageText = "正在写入此文件，请另选文件名。"
                alert.runModal()
                return
            }
            do { try snapshot.write(to:url,options:.atomic) }
            catch { NSAlert(error:error).runModal() }
        }
    }
}

if CommandLine.arguments.contains("--smoke-test") {
    let row:Substring = "same device product:Divoom model:TimesGate device:divoom_log_v1 transport_id:12"
    precondition(Board(row)?.model == "TimesGate")
    precondition(Board("same offline product:Divoom model:Other device:divoom_log_v1 transport_id:12") == nil)
    Update.test()
    let dir = FileManager.default.temporaryDirectory.appendingPathComponent(UUID().uuidString)
    try FileManager.default.createDirectory(at:dir,withIntermediateDirectories:false)
    let session = SessionLog(nil)
    let when = Calendar(identifier:.gregorian).date(from:DateComponents(year:2026,month:12,day:21,hour:9,minute:29,second:59))!
    precondition(SessionLog.name("Pixoo16",when) == "pixoo16_2026-12-21_9_29_59.log")
    var bytes = Data("中文".utf8)
    bytes.append(Data(repeating:97,count:SessionLog.limit-bytes.count))
    session.begin("AstroToo",when)
    session.write(bytes)
    precondition(session.snapshot() == bytes && !session.status.truncated)
    session.write(Data([98]))
    let expected = Data(bytes.dropFirst(3)) + Data([98])
    precondition(session.snapshot() == expected && session.status.truncated)
    session.setFolder(dir)
    let path = session.status.path!
    session.write(bytes)
    session.setFolder(nil)
    session.write(Data([99]))
    let saved = try Data(contentsOf:path)
    precondition(saved == expected + bytes)
    session.end()
    precondition(session.snapshot() == Data(bytes.dropFirst(3)) + Data([99]))
    session.setFolder(dir)
    for suffix in ["","_1"] {
        session.begin("Pixoo16",when)
        precondition(session.status.path?.lastPathComponent == "pixoo16_2026-12-21_9_29_59" + suffix + ".log")
        session.end()
    }
    try FileManager.default.removeItem(at:dir)
    session.begin("AstroToo")
    precondition(session.status.error != nil && session.status.folder == nil)
    print("PASS 10 MiB rollover, UTF-8, backfill, streaming, stop, reconnect, collision and failure")
    _ = try discover()
    print("Divoom USB Log: packaged bridge OK")
    exit(0)
}
let app = NSApplication.shared
let viewer = Viewer()
app.setActivationPolicy(.regular)
app.delegate = viewer
app.run()
