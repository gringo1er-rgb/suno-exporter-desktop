#!/usr/bin/env bash
# Construit l'installeur Windows (NSIS) depuis publish/win-x64 (+ ffmpeg.exe).
set -euo pipefail
here="$(cd "$(dirname "$0")" && pwd)"
root="$(dirname "$here")"
pub="$root/publish/win-x64"
ffz="${FFMPEG_WIN_ZIP:-/tmp/ffbin/ffmpeg-win.zip}"

[[ -d "$pub" ]] || { echo "publish manquant: $pub"; exit 1; }
if [[ -f "$ffz" && ( -n "${FFMPEG_WIN_ZIP:-}" || ! -s "$pub/ffmpeg.exe" ) ]]; then
  tmp=$(mktemp -d); trap 'rm -rf "$tmp"' EXIT
  unzip -q "$ffz" -d "$tmp"
  find "$tmp" -name ffmpeg.exe -exec cp {} "$pub/" \;
  find "$tmp" -name ffprobe.exe -exec cp {} "$pub/" \;
fi
[[ -s "$pub/ffmpeg.exe" ]] || { echo "ffmpeg est absent : fournissez FFMPEG_WIN_ZIP." >&2; exit 1; }

mkdir -p "$root/out"
LC_ALL="${LC_ALL:-en_US.UTF-8}" makensis -V2 -INPUTCHARSET UTF8 -DPUBLISH="$pub" "$here/Setup.nsi"
name="SunoExporter-2.0.1-win64-setup.exe"
mv "$here/$name" "$root/out/$name"
printf '%s\n' "$root/out/$name"
