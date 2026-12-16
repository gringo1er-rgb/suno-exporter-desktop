import Cocoa
import WebKit

@MainActor final class LoginWindow: NSObject, NSApplicationDelegate, NSWindowDelegate, WKNavigationDelegate, WKUIDelegate {
    private var window: NSWindow!
    private var web: WKWebView!
    private let origin = NSTextField(labelWithString: "suno.com")
    private let status = NSTextField(wrappingLabelWithString: "Connecte-toi sur Suno, puis clique sur « Utiliser cette session ».")
    private let loginURL = URL(string: "https://suno.com/sign-in")!
    private let smokePage = CommandLine.arguments.dropFirst().contains("--smoke-page")
    private var loadedSunoResponse = false

    func applicationDidFinishLaunching(_ notification: Notification) {
        let config = WKWebViewConfiguration()
        config.websiteDataStore = .nonPersistent()
        web = WKWebView(frame: .zero, configuration: config)
        web.navigationDelegate = self
        web.uiDelegate = self
        window = NSWindow(contentRect: NSRect(x: 0, y: 0, width: 850, height: 680),
                          styleMask: [.titled, .closable, .resizable], backing: .buffered, defer: false)
        window.title = "Connexion à Suno — Suno Exporter"
        window.minSize = NSSize(width: 580, height: 480)
        window.delegate = self
        let content = NSView()
        window.contentView = content
        let use = NSButton(title: "Utiliser cette session", target: self, action: #selector(useSession))
        let cancel = NSButton(title: "Annuler", target: self, action: #selector(cancelLogin))
        let toolbar = NSStackView(views: [origin, NSView(), cancel, use])
        toolbar.spacing = 12
        for view in [toolbar, status, web!] as [NSView] {
            view.translatesAutoresizingMaskIntoConstraints = false
            content.addSubview(view)
        }
        NSLayoutConstraint.activate([
            toolbar.topAnchor.constraint(equalTo: content.topAnchor, constant: 12),
            toolbar.leadingAnchor.constraint(equalTo: content.leadingAnchor, constant: 12),
            toolbar.trailingAnchor.constraint(equalTo: content.trailingAnchor, constant: -12),
            status.topAnchor.constraint(equalTo: toolbar.bottomAnchor, constant: 8),
            status.leadingAnchor.constraint(equalTo: toolbar.leadingAnchor),
            status.trailingAnchor.constraint(equalTo: toolbar.trailingAnchor),
            web.topAnchor.constraint(equalTo: status.bottomAnchor, constant: 8),
            web.leadingAnchor.constraint(equalTo: content.leadingAnchor),
            web.trailingAnchor.constraint(equalTo: content.trailingAnchor),
            web.bottomAnchor.constraint(equalTo: content.bottomAnchor),
        ])
        window.center()
        window.makeKeyAndOrderFront(nil)
        NSApp.activate(ignoringOtherApps: true)
        web.load(URLRequest(url: loginURL))
    }

    private func allowed(_ url: URL?) -> Bool {
        guard let url, url.scheme == "https", let host = url.host else { return false }
        return host == "suno.com" || host.hasSuffix(".suno.com") ||
            ["accounts.google.com", "appleid.apple.com", "login.live.com", "login.microsoftonline.com", "discord.com"].contains(host)
    }

    func webView(_ webView: WKWebView, decidePolicyFor action: WKNavigationAction,
                 decisionHandler: @escaping (WKNavigationActionPolicy) -> Void) {
        guard action.targetFrame?.isMainFrame != false else { decisionHandler(.allow); return }
        let url = action.request.url
        if allowed(url) {
            origin.stringValue = "Site : \(url?.host ?? "")"
            decisionHandler(.allow)
        } else {
            status.stringValue = "Ce site ne peut pas s’ouvrir dans cette fenêtre. Tu peux utiliser le navigateur habituel."
            decisionHandler(.cancel)
        }
    }

    func webView(_ webView: WKWebView, createWebViewWith configuration: WKWebViewConfiguration,
                 for action: WKNavigationAction, windowFeatures: WKWindowFeatures) -> WKWebView? {
        if action.targetFrame == nil && allowed(action.request.url) { webView.load(action.request) }
        return nil
    }

    func webView(_ webView: WKWebView, decidePolicyFor response: WKNavigationResponse,
                 decisionHandler: @escaping (WKNavigationResponsePolicy) -> Void) {
        if response.isForMainFrame, let http = response.response as? HTTPURLResponse {
            let host = http.url?.host ?? ""
            loadedSunoResponse = (host == "suno.com" || host == "www.suno.com") && (200...299).contains(http.statusCode)
            if http.statusCode >= 400 { status.stringValue = "Le site a refusé la connexion intégrée. Essaie dans ton navigateur habituel." }
        }
        decisionHandler(.allow)
    }

    func webView(_ webView: WKWebView, didFinish navigation: WKNavigation!) {
        if smokePage && loadedSunoResponse {
            FileHandle.standardError.write(Data("Suno WebKit: page officielle chargée.\n".utf8))
            NSApp.terminate(nil)
        }
    }

    func webView(_ webView: WKWebView, didFailProvisionalNavigation navigation: WKNavigation!, withError error: Error) {
        if (error as NSError).code != NSURLErrorCancelled {
            status.stringValue = "Impossible d’ouvrir Suno dans cette fenêtre. Essaie dans ton navigateur habituel."
        }
    }

    @objc private func useSession() {
        web.configuration.websiteDataStore.httpCookieStore.getAllCookies { [weak self] cookies in
            guard let self else { return }
            guard let value = firstPartySession(cookies, at: self.web.url) else {
                self.status.stringValue = "Aucune session Suno trouvée. Termine la connexion sur suno.com, puis réessaie."
                return
            }
            // stdout est un canal privé vers le processus parent, pas un journal.
            let pipe = FileHandle.standardOutput
            pipe.write(Data(value.utf8))
            NSApp.terminate(nil)
        }
    }

    @objc private func cancelLogin() { NSApp.terminate(nil) }
    func windowWillClose(_ notification: Notification) { NSApp.terminate(nil) }
}

// Ne jamais produire de session dans un terminal ouvert par l'utilisateur.
var output = stat()
guard fstat(STDOUT_FILENO, &output) == 0, output.st_mode & S_IFMT == S_IFIFO else { exit(2) }
MainActor.assumeIsolated {
    let app = NSApplication.shared
    let delegate = LoginWindow()
    app.delegate = delegate
    app.setActivationPolicy(.regular)
    withExtendedLifetime(delegate) { app.run() }
}
