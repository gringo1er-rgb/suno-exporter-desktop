#!/usr/bin/env bash
# Run from a logged-in macOS desktop. Pass an extracted SunoExporter.app.
set -euo pipefail
app="$(cd "$1" && pwd -P)"
exe="$app/Contents/MacOS/SunoExporter"

# Launch via LaunchServices, the same route as double-clicking in Finder.
/usr/bin/open -n -g -a "$app"
find_pid() {
  local all
  all=$(/bin/ps -axo pid=,command= | /usr/bin/awk -v path="$exe" 'index($0, path) && substr($0, index($0, $2)) == path { print $1 }')
  printf '%s\n' "${all%%$'\n'*}"
}
pid=''
for ((i = 0; i < 10; i++)); do
  pid=$(find_pid)
  [[ -n "$pid" ]] && break
  sleep 1
done
[[ -n "$pid" ]] || { echo 'Suno Exporter exited before creating a window.' >&2; exit 1; }
trap 'kill "$pid" 2>/dev/null || true' EXIT
/usr/bin/swift - "$pid" <<'SWIFT'
import CoreGraphics
import Foundation

let pid = Int(CommandLine.arguments[1])!
for _ in 0..<20 {
    let windows = CGWindowListCopyWindowInfo([.optionAll, .excludeDesktopElements], kCGNullWindowID) as? [[String: Any]] ?? []
    if let window = windows.first(where: { entry in
        guard let bounds = entry[kCGWindowBounds as String] as? [String: NSNumber] else { return false }
        return entry[kCGWindowOwnerPID as String] as? Int == pid
            && entry[kCGWindowLayer as String] as? Int == 0
            && bounds["Width", default: 0].intValue >= 720
            && bounds["Height", default: 0].intValue >= 480
    }) {
        print("Suno Exporter window verified (PID \(pid)): \(window[kCGWindowBounds as String]!)")
        exit(0)
    }
    Thread.sleep(forTimeInterval: 0.5)
}
fputs("No Suno Exporter window was created.\n", stderr)
exit(1)
SWIFT
/usr/bin/codesign --verify --deep --strict "$app"
"$app/Contents/MacOS/ffmpeg" -nostdin -v error -f lavfi -i 'sine=duration=0.1' -c:a libmp3lame -f mp3 -y /dev/null
