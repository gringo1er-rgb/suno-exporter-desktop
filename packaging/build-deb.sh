#!/usr/bin/env bash
# Construit le paquet .deb Ubuntu/Debian (x86_64) depuis publish/linux-x64.
set -euo pipefail
here="$(cd "$(dirname "$0")" && pwd)"
root="$(dirname "$here")"
pub="$root/publish/linux-x64"
ver="${VER:-1.3.3}"
rev="${REV:-1}"
stage=$(mktemp -d)
trap 'rm -rf "$stage"' exit

mkdir -p "$stage/DEBIAN" "$stage/opt/suno-exporter" \
         "$stage/usr/bin" "$stage/usr/share/applications" \
         "$stage/usr/share/icons/hicolor/scalable/apps"

cp -a "$pub"/. "$stage/opt/suno-exporter/"
chmod +x "$stage/opt/suno-exporter/SunoExporter"
# ffmpeg : pris depuis le système (Depends) ou copié à côté si fourni.
if [[ -n "${FFMPEG_BIN:-}" ]]; then cp "$FFMPEG_BIN" "$stage/opt/suno-exporter/ffmpeg"; chmod +x "$stage/opt/suno-exporter/ffmpeg"; fi

printf '#!/bin/sh\nexec /opt/suno-exporter/SunoExporter "$@"\n' > "$stage/usr/bin/suno-exporter"
chmod 755 "$stage/usr/bin/suno-exporter"
cp "$here/suno-exporter.desktop" "$stage/usr/share/applications/"
cp "$here/icon.svg" "$stage/usr/share/icons/hicolor/scalable/apps/suno-exporter.svg"

cat > "$stage/DEBIAN/control" <<EOF
Package: suno-exporter
Version: ${ver}-${rev}
Section: sound
Priority: optional
Architecture: amd64
Depends: ffmpeg
Maintainer: Hervé Del Aguila <gringo1er@gmail.com>
Installed-Size: $(du -sk "$stage/opt/suno-exporter" | cut -f1)
Description: Exportateur Suno (bibliothèque, M4A, MP3)
 Exporte les musiques Suno (décryptage Mango, sidecar TXT) et les
 convertit en MP3 taggés (ID3v2.3, paroles, pochette), avec aperçu
 audio, choix du dossier de destination et nettoyage automatique
 après conversion réussie.
EOF

out="$root/out/suno-exporter_${ver}_${rev}_amd64.deb"
mkdir -p "$root/out"
dpkg-deb --build --root-owner-group "$stage" "$out"
ls -la "$out"
