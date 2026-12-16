import CoreGraphics
import Foundation

let login = Process()
login.executableURL = URL(fileURLWithPath: CommandLine.arguments[1])
let session = Pipe()
login.standardOutput = session
try login.run()
let pid = Int(login.processIdentifier)
defer { if login.isRunning { login.terminate() } }
for _ in 0..<32 {
    if !login.isRunning { fatalError("SunoLogin exited with status \(login.terminationStatus)") }
    let windows = CGWindowListCopyWindowInfo([.optionAll, .excludeDesktopElements], kCGNullWindowID) as? [[String: Any]] ?? []
    if windows.contains(where: { entry in
        guard let bounds = entry[kCGWindowBounds as String] as? [String: NSNumber] else { return false }
        return entry[kCGWindowOwnerPID as String] as? Int == pid
            && entry[kCGWindowLayer as String] as? Int == 0
            && bounds["Width", default: 0].intValue >= 580
            && bounds["Height", default: 0].intValue >= 480
    }) {
        print("SunoLogin: fenêtre de connexion WebKit ouverte depuis le paquet signé.")
        login.terminate()
        login.waitUntilExit()
        exit(0)
    }
    Thread.sleep(forTimeInterval: 0.5)
}
login.terminate()
login.waitUntilExit()
fatalError("SunoLogin n’a pas ouvert de fenêtre")
