import Foundation

// Called only on the private, nonpersistent store of the current sign-in window.
func firstPartySession(_ cookies: [HTTPCookie], at currentURL: URL?, now: Date = Date()) -> String? {
    guard currentURL?.scheme == "https", let host = currentURL?.host,
          host == "suno.com" || host == "www.suno.com" else { return nil }
    return cookies.first(where: { cookie in
        cookie.name == "__session" && cookie.isSecure && cookie.path == "/" &&
        (cookie.domain == "suno.com" || cookie.domain == ".suno.com") &&
        (cookie.expiresDate.map { $0 > now } ?? true) && !cookie.value.isEmpty
    })?.value
}
