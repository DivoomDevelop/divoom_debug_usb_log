import AppKit
import CryptoKit

struct Update {
    static let repo = "DivoomDevelop/divoom_debug_usb_log"
    static let current = Bundle.main.object(forInfoDictionaryKey:"CFBundleShortVersionString") as! String
    #if arch(arm64)
    static let suffix = "-mac-arm64.dmg"
    #else
    static let suffix = "-mac-x64.dmg"
    #endif
    let version: String
    let preview: Bool
    let url: URL
    let size: Int
    let digest: String

    static func select(_ list: [[String:Any]], installed:String) -> Update? {
        var best:Update?
        let prefix = "Divoom-USB-Log-"
        for r in list {
            guard r["draft"] as? Bool == false, r["published_at"] is String,
                  let tag = r["tag_name"] as? String,
                  tag.range(of:"^[a-zA-Z0-9_-][a-zA-Z0-9_.-]*$",options:.regularExpression) != nil,
                  let assets = r["assets"] as? [[String:Any]] else { continue }
            for a in assets {
                guard let name = a["name"] as? String, name.hasPrefix(prefix), name.hasSuffix(suffix),
                      name.count > prefix.count + suffix.count,
                      a["state"] as? String == "uploaded", let size = a["size"] as? Int,
                      (1...67108864).contains(size), let digest = a["digest"] as? String,
                      digest.range(of:"^sha256:[0-9a-f]{64}$",options:.regularExpression) != nil else { continue }
                let version = String(name.dropFirst(prefix.count).dropLast(suffix.count))
                let link = "https://github.com/\(repo)/releases/download/\(tag)/\(name)"
                guard version.range(of:#"^(0|[1-9][0-9]{0,7})(\.(0|[1-9][0-9]{0,7})){2}$"#,options:.regularExpression) != nil,
                      version.compare(best?.version ?? installed, options:.numeric) == .orderedDescending,
                      a["browser_download_url"] as? String == link, let url = URL(string:link) else { continue }
                best = Update(version:version, preview:r["prerelease"] as? Bool == true,
                              url:url, size:size, digest:digest)
            }
        }
        return best
    }

    static func query() async throws -> Update? {
        let url = URL(string:"https://api.github.com/repos/\(repo)/releases?per_page=100")!
        var request = URLRequest(url:url,cachePolicy:.reloadIgnoringLocalCacheData,timeoutInterval:15)
        request.setValue("Divoom-USB-Log/\(current)", forHTTPHeaderField:"User-Agent")
        let (data,response) = try await URLSession.shared.data(for:request)
        guard (response as? HTTPURLResponse)?.statusCode == 200, response.url == url,
              let list = try JSONSerialization.jsonObject(with:data) as? [[String:Any]]
              else { throw URLError(.badServerResponse) }
        return select(list, installed:current)
    }

    func download() async throws -> URL {
        let (temp,response) = try await URLSession.shared.download(from:url)
        guard (response as? HTTPURLResponse)?.statusCode == 200, response.url?.scheme == "https",
              try temp.resourceValues(forKeys:[.fileSizeKey]).fileSize == size
              else { throw URLError(.badServerResponse) }
        let bytes = try Data(contentsOf:temp,options:.mappedIfSafe)
        let hash = SHA256.hash(data:bytes).map { String(format:"%02x",$0) }.joined()
        guard "sha256:" + hash == digest else { throw URLError(.cannotDecodeContentData) }
        let dir = FileManager.default.temporaryDirectory.appendingPathComponent(UUID().uuidString)
        try FileManager.default.createDirectory(at:dir,withIntermediateDirectories:false)
        let file = dir.appendingPathComponent(url.lastPathComponent)
        try FileManager.default.moveItem(at:temp,to:file)
        return file
    }

    static func test() {
        let name = "Divoom-USB-Log-1.10.0\(suffix)"
        let asset:[String:Any] = ["name":name,"state":"uploaded","size":1,
            "digest":"sha256:" + String(repeating:"a",count:64),
            "browser_download_url":"https://github.com/\(repo)/releases/download/v1.10.0/\(name)"]
        var row:[String:Any] = ["draft":false,"published_at":"test","tag_name":"v1.10.0","assets":[asset]]
        precondition(select([row],installed:"1.9.0")?.version == "1.10.0")
        precondition(select([row],installed:"1.10.0") == nil)
        row["draft"] = true
        precondition(select([row],installed:"1.9.0") == nil)
    }
}

extension Viewer {
    @objc func manualCheck() { checkUpdates(manual:true) }

    func checkUpdates(manual:Bool) {
        guard updateButton.isEnabled else { return }
        updateButton.isEnabled = false
        Task { @MainActor in
            defer {
                updateButton.isEnabled = true
                updateButton.title = offer.map { "更新 " + $0.version } ?? "检查更新"
            }
            do {
                if offer == nil {
                    updateButton.title = "检查中…"
                    offer = try await Update.query()
                }
                guard manual else { return }
                let prompt = NSAlert()
                guard let update = offer else {
                    prompt.messageText = "当前已是最新版本 " + Update.current
                    prompt.runModal()
                    return
                }
                prompt.messageText = "Divoom USB Log " + update.version + (update.preview ? "（测试版）" : "")
                prompt.informativeText = "下载并校验本机适用的 DMG。请先保存日志，然后退出应用并拖到 Applications 替换旧版。"
                prompt.addButton(withTitle:"下载更新")
                prompt.addButton(withTitle:"稍后")
                guard prompt.runModal() == .alertFirstButtonReturn else { return }
                updateButton.title = "下载中…"
                let file = try await update.download()
                if !NSWorkspace.shared.open(file) { NSWorkspace.shared.activateFileViewerSelecting([file]) }
            } catch {
                offer = nil
                if manual { NSAlert(error:error).runModal() }
            }
        }
    }
}
