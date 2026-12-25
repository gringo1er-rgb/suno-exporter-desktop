#!/usr/bin/env bash
# Assemble et signe sur macOS une publication .NET autonome mono-fichier.
set -euo pipefail
here="$(cd "$(dirname "$0")" && pwd)"
root="$(dirname "$here")"
[[ "$(uname -s)" == Darwin ]] || { echo 'Le paquet final doit être signé sur macOS.' >&2; exit 1; }
pub="${PUBLISH_DIR:-$root/publish/osx-arm64}"
: "${FFMPEG_MAC_BIN:?Indiquez le binaire ffmpeg pour macOS arm64.}"
[[ -f "$pub/SunoExporter" && -x "$FFMPEG_MAC_BIN" ]] || { echo 'Publication .NET ou binaire ffmpeg introuvable.' >&2; exit 1; }
shopt -s nullglob
managed=("$pub/"*.dll)
if (( ${#managed[@]} )); then
  echo 'Publication attendue : dotnet publish avec -p:PublishSingleFile=true.' >&2
  exit 1
fi

out="${OUT_DIR:-$root/out}"
mkdir -p "$out"
stage="$(mktemp -d "$out/.macos-build.XXXXXXXX")"
trap 'rm -rf "$stage"' EXIT
app="$stage/SunoExporter.app"
mkdir -p "$app/Contents/MacOS" "$app/Contents/Resources"
cp "$pub/SunoExporter" "$pub/"*.dylib "$app/Contents/MacOS/"
cp "$FFMPEG_MAC_BIN" "$app/Contents/MacOS/ffmpeg"
chmod +x "$app/Contents/MacOS/SunoExporter" "$app/Contents/MacOS/ffmpeg"
if [[ -f "$root/assets/AppIcon.icns" ]]; then
  cp "$root/assets/AppIcon.icns" "$app/Contents/Resources/AppIcon.icns"
fi

cat > "$app/Contents/Info.plist" <<'EOF'
<?xml version="1.0" encoding="UTF-8"?>
<!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
<plist version="1.0"><dict>
  <key>CFBundleExecutable</key><string>SunoExporter</string>
  <key>CFBundleIdentifier</key><string>fr.delaguila.sunoexporter.desktop</string>
  <key>CFBundleName</key><string>Suno Exporter</string>
  <key>CFBundleDisplayName</key><string>Suno Exporter</string>
  <key>CFBundleIconFile</key><string>AppIcon</string>
  <key>CFBundlePackageType</key><string>APPL</string>
  <key>CFBundleShortVersionString</key><string>2.0.0</string>
  <key>CFBundleVersion</key><string>20</string>
  <key>LSMinimumSystemVersion</key><string>12.0</string>
  <key>NSHighResolutionCapable</key><true/>
</dict></plist>
EOF

# Signature ad hoc propre de chaque composant natif puis du bundle complet.
for bin in "$app/Contents/MacOS/"*.dylib "$app/Contents/MacOS/ffmpeg" "$app/Contents/MacOS/SunoExporter"; do
  /usr/bin/codesign --force --sign - "$bin"
done
/usr/bin/codesign --force --sign - "$app"
/usr/bin/codesign --verify --deep --strict "$app"
/usr/bin/plutil -lint "$app/Contents/Info.plist"
name="SunoExporter-2.0.0-macos-arm64.zip"
/usr/bin/ditto -c -k --keepParent "$app" "$stage/$name"
mv -f "$stage/$name" "$out/$name"
printf '%s\n' "$out/$name"
