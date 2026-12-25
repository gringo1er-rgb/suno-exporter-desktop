#!/usr/bin/env bash
# Assemble les paquets Linux RISC-V 64 (.deb + .tar.gz) depuis une publication
# framework-dependent (.NET 10 + Avalonia 12.2.2 avec libSkiaSharp.so / libHarfBuzzSharp.so riscv64).
set -euo pipefail
here="$(cd "$(dirname "$0")" && pwd)"
root="$(dirname "$here")"
pub="${PUBLISH_DIR:-$root/publish/linux-riscv64}"
ver="${VER:-2.0.1}"
rev="${REV:-1}"
[[ -f "$pub/SunoExporter.dll" ]] || { echo "Publication manquante : $pub/SunoExporter.dll" >&2; exit 1; }
[[ -f "$pub/runtimes/linux-riscv64/native/libSkiaSharp.so" ]] || { echo "libSkiaSharp.so (linux-riscv64) introuvable." >&2; exit 1; }
[[ -f "$pub/runtimes/linux-riscv64/native/libHarfBuzzSharp.so" ]] || { echo "libHarfBuzzSharp.so (linux-riscv64) introuvable." >&2; exit 1; }

stage="$(mktemp -d)"
trap 'rm -rf "$stage"' EXIT

# Copie nettoyée : ne garde que les runtimes RISC-V (glibc + musl) et unix.
appfiles="$stage/app"
mkdir -p "$appfiles"
cp -a "$pub"/. "$appfiles/"
if [[ -d "$appfiles/runtimes" ]]; then
  for rt in "$appfiles/runtimes"/*; do
    base="$(basename "$rt")"
    case "$base" in
      linux-riscv64|linux-musl-riscv64|unix) ;;
      *) rm -rf "$rt" ;;
    esac
  done
fi

make_launcher() {
  local target="$1"
  local appdir="$2"
  cat > "$target" <<EOF
#!/bin/sh
set -e
DOTNET_BIN=""
if command -v dotnet >/dev/null 2>&1; then
  DOTNET_BIN="\$(command -v dotnet)"
elif [ -n "\${DOTNET_ROOT:-}" ] && [ -x "\$DOTNET_ROOT/dotnet" ]; then
  DOTNET_BIN="\$DOTNET_ROOT/dotnet"
elif [ -x "\$HOME/.dotnet/dotnet" ]; then
  DOTNET_BIN="\$HOME/.dotnet/dotnet"
elif [ -x "/usr/local/share/dotnet/dotnet" ]; then
  DOTNET_BIN="/usr/local/share/dotnet/dotnet"
fi
if [ -z "\$DOTNET_BIN" ]; then
  echo "Erreur : runtime .NET 10 pour linux-riscv64 introuvable." >&2
  echo "Installez dotnet-runtime-10.0 (apt) ou le runtime .NET 10 linux-riscv64 dans ~/.dotnet." >&2
  exit 1
fi
exec "\$DOTNET_BIN" "${appdir}/SunoExporter.dll" "\$@"
EOF
  chmod 755 "$target"
}

# 1) Paquet Debian/Ubuntu riscv64 (.deb)
debstage="$stage/deb"
mkdir -p "$debstage/DEBIAN" "$debstage/opt/suno-exporter" \
         "$debstage/usr/bin" "$debstage/usr/share/applications" \
         "$debstage/usr/share/icons/hicolor/scalable/apps"
cp -a "$appfiles"/. "$debstage/opt/suno-exporter/"
make_launcher "$debstage/usr/bin/suno-exporter" "/opt/suno-exporter"
cp "$here/suno-exporter.desktop" "$debstage/usr/share/applications/"
cp "$here/icon.svg" "$debstage/usr/share/icons/hicolor/scalable/apps/suno-exporter.svg"

cat > "$debstage/DEBIAN/control" <<EOF
Package: suno-exporter
Version: ${ver}-${rev}
Section: sound
Priority: optional
Architecture: riscv64
Depends: ffmpeg, libfontconfig1, libx11-6
Recommends: dotnet-runtime-10.0
Maintainer: Hervé Del Aguila <gringo1er@gmail.com>
Installed-Size: $(du -sk "$debstage/opt/suno-exporter" | cut -f1)
Description: Exportateur Suno pour RISC-V 64 (bibliothèque, M4A, MP3)
 Exporte les musiques Suno (décryptage Mango, sidecar TXT) et les
 convertit en MP3 taggés (ID3v2.3, paroles, pochette), avec interface
 graphique Avalonia 12 native linux-riscv64 (libSkiaSharp + libHarfBuzzSharp).
 Nécessite le runtime .NET 10 pour linux-riscv64 (apt ou ~/.dotnet).
EOF

mkdir -p "$root/out"
debout="$root/out/suno-exporter_${ver}_${rev}_riscv64.deb"
dpkg-deb --build --root-owner-group "$debstage" "$debout"

# 2) Archive portable (.tar.gz) pour toute distribution Linux RISC-V
tarstage="$stage/tar/suno-exporter-${ver}-linux-riscv64"
mkdir -p "$tarstage"
cp -a "$appfiles"/. "$tarstage/"
make_launcher "$tarstage/suno-exporter" '$(cd "$(dirname "$0")" && pwd)'
cp "$here/icon.svg" "$tarstage/suno-exporter.svg"
cp "$here/suno-exporter.desktop" "$tarstage/suno-exporter.desktop"

tarout="$root/out/SunoExporter-${ver}-linux-riscv64.tar.gz"
tar -C "$stage/tar" -czf "$tarout" "suno-exporter-${ver}-linux-riscv64"

ls -lh "$debout" "$tarout"
