#!/usr/bin/env bash
# Assemble le paquet macOS (arm64) : SunoExporter.app + ffmpeg, zippé.
# Non signé : au premier lancement, clic droit → Ouvrir (Gatekeeper).
set -euo pipefail
here="$(cd "$(dirname "$0")" && pwd)"
root="$(dirname "$here")"
pub="$root/publish/osx-arm64"
ffbin="${FFMPEG_MAC_BIN:-/tmp/ffbin/ffmpeg-mac-arm64}"
app="$root/out/SunoExporter.app"
rm -rf "$app"; mkdir -p "$app/Contents/MacOS" "$app/Contents/Resources"

cp -a "$pub"/. "$app/Contents/MacOS/"
if [[ -f "$root/assets/AppIcon.icns" ]]; then cp "$root/assets/AppIcon.icns" "$app/Contents/Resources/"; fi
if [[ -f "$ffbin" ]]; then
  cp "$ffbin" "$app/Contents/MacOS/ffmpeg"
  chmod +x "$app/Contents/MacOS/ffmpeg"
fi
chmod +x "$app/Contents/MacOS/SunoExporter"

cat > "$app/Contents/Info.plist" <<'EOF'
<?xml version="1.0" encoding="UTF-8"?>
<!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
<plist version="1.0"><dict>
  <key>CFBundleExecutable</key><string>SunoExporter</string>
  <key>CFBundleIdentifier</key><string>fr.delaguila.sunoexporter.desktop</string>
  <key>CFBundleName</key><string>Suno Exporter</string>
  <key>CFBundleDisplayName</key><string>Suno Exporter</string>
  <key>CFBundlePackageType</key><string>APPL</string>
  <key>CFBundleShortVersionString</key><string>1.0.0</string>
  <key>CFBundleVersion</key><string>1</string>
  <key>LSMinimumSystemVersion</key><string>11.0</string>
  <key>NSHighResolutionCapable</key><true/>
</dict></plist>
EOF

cd "$root/out" && zip -qry SunoExporter-1.0.0-macos-arm64.zip SunoExporter.app
ls -la SunoExporter-1.0.0-macos-arm64.zip
