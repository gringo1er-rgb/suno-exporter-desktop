#!/usr/bin/env bash
# Construit l'installeur Windows (NSIS) depuis publish/win-x64 (+ ffmpeg.exe).
set -euo pipefail
here="$(cd "$(dirname "$0")" && pwd)"
root="$(dirname "$here")"
pub="$root/publish/win-x64"
ffz="${FFMPEG_WIN_ZIP:-/tmp/ffbin/ffmpeg-win.zip}"

[[ -d "$pub" ]] || { echo "publish manquant: $pub"; exit 1; }
[[ -f "$ffz" ]] || { echo "archive ffmpeg manquante: $ffz"; exit 1; }

tmp=$(mktemp -d); trap 'rm -rf "$tmp"' exit
unzip -q "$ffz" -d "$tmp"
find "$tmp" -name ffmpeg.exe -exec cp {} "$pub/" \;
find "$tmp" -name ffprobe.exe -exec cp {} "$pub/" \;

mkdir -p "$root/out"
cd "$root"
makensis -V2 -DPUBLISH="$pub" "$here/Setup.nsi"
# makensis écrit à côté du .nsi si -OUTPUTOUTFILE diffère ; déplacer si besoin.
if [[ -f "$root/SunoExporter-1.0.0-win64-setup.exe" ]]; then mv -f "$root/SunoExporter-1.0.0-win64-setup.exe" "$root/out/"; fi
if [[ -f "$here/SunoExporter-1.0.0-win64-setup.exe" ]]; then mv -f "$here/SunoExporter-1.0.0-win64-setup.exe" "$root/out/"; fi
ls -la "$root/out/SunoExporter-1.0.0-win64-setup.exe"
