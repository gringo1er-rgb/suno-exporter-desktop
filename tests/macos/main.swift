import Foundation

let now = Date(timeIntervalSince1970: 1_800_000_000)
func cookie(_ domain: String, _ value: String, name: String = "__session", secure: Bool = true,
            path: String = "/", expiry: Date? = nil) -> HTTPCookie {
    var props: [HTTPCookiePropertyKey: Any] = [.domain: domain, .path: path, .name: name, .value: value]
    if secure { props[.secure] = "TRUE" }
    if let expiry { props[.expires] = expiry }
    return HTTPCookie(properties: props)!
}
let suno = URL(string: "https://suno.com/library")!
let fake = [cookie("suno.com.example.test", "wrong-origin"), cookie("accounts.google.com", "third-party"),
            cookie("suno.com", "wrong-name", name: "other"), cookie("suno.com", "insecure", secure: false),
            cookie("suno.com", "wrong-path", path: "/sign-in"),
            cookie("suno.com", "expired", expiry: now.addingTimeInterval(-1))]
precondition(firstPartySession(fake, at: suno, now: now) == nil)
let cookies = fake + [cookie(".suno.com", "fixture-session", expiry: now.addingTimeInterval(60))]
precondition(firstPartySession(cookies, at: suno, now: now) == "fixture-session")
for addr in ["https://accounts.google.com/", "https://suno.com.example.test/", "http://suno.com/"] {
    precondition(firstPartySession(cookies, at: URL(string: addr), now: now) == nil)
}
print("OK — le filtre n’accepte que la session HTTPS valide de Suno")
