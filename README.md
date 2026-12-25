# Suno Exporter (Desktop)

Application desktop moderne pour **macOS (Apple Silicon)**, **Windows (x64)**, **Ubuntu/Debian (amd64)** et **Linux RISC-V 64 (`riscv64`)** — basée sur **Avalonia 12.2 · .NET 10 LTS**, parité complète avec [Suno Exporter Android v2.0](https://github.com/gringo1er-rgb/suno-exporter), interface en français.

## Nouveautés v2.0

- **Interface Studio Sombre / Clair / Système** : thème aligné sur la version Android 2.0, intégration barre de titre macOS, bascule rapide Sombre/Clair et nouvelle icône (`AppIcon.icns` / `icon.svg`).
- **Bibliothèque enrichie** : pochettes d'album chargées en cache, badges de modèle, fiche détaillée par piste (tags, prompt, paroles, écoute/export direct).
- **Mini-lecteur persistant** : aperçu audio des pistes Suno et des fichiers locaux (M4A/WAV/MP3) avec arrêt automatique à la fin du morceau.
- **Suivi global annulable** : bannière de progression visible depuis tous les onglets avec bouton **Annuler**.
- **Fichiers modernisés** : filtres rapides (Tous, À convertir, MP3, Paroles), badge de sources en attente sur l'onglet, visionneuse intégrée des `.txt`/`.lrc`, suppression confirmée et ouverture directe du dossier.
- **Support RISC-V 64 (`linux-riscv64`)** : interface graphique native Avalonia 12 avec bibliothèques `libSkiaSharp.so` et `libHarfBuzzSharp.so` compilées pour `riscv64` (glibc et musl), packagée en `.deb` et `.tar.gz`.
- **Socle actualisé** : .NET 10 LTS, Avalonia 12.2.2, macOS 12+ (Apple Silicon), Windows 10/11 x64, Ubuntu/Debian amd64 et Linux RISC-V 64.

## Fonctions

- **Connexion compte Suno** : **Se connecter dans le navigateur** (onglet Compte & Réglages) lance Chrome/Edge/Chromium dans un profil dédié ; l'utilisateur se connecte normalement (Google, 2FA, passkeys) et l'application récupère la session seule. Import manuel du cookie `__session` en repli.
- **Bibliothèque** : chargement progressif par espace de travail, recherche, sélection multiple, aperçu audio et détails.
- **Export M4A + TXT** : droits Mango (`POST /api/mango/rights`), KEK = SHA-256 du JWT (repli `glt`), AES-GCM + AES-CTR ; paroles et horodatages (`aligned_lyrics/v3` + repli page publique).
- **Conversion MP3** : ffmpeg (`libmp3lame` VBR q2, trame Xing), ID3v2.3 complet (titre, artiste, album, genre, année, paroles `USLT`/`SYLT`, pochette) et nettoyage automatique des sources (optionnel).

## Prérequis par plateforme

- **macOS (Apple Silicon)** : autonome (ffmpeg intégré dans le `.app`).
- **Windows (x64)** : autonome (ffmpeg intégré dans l'installeur NSIS).
- **Ubuntu/Debian (amd64)** : `ffmpeg`, `libfontconfig1`, `libx11-6` (déclarés dans le `.deb`).
- **Linux RISC-V 64 (`riscv64`)** : `ffmpeg`, `libfontconfig1`, `libx11-6` + runtime **.NET 10 pour `linux-riscv64`** (via `apt install dotnet-runtime-10.0` ou binaire `dotnet` dans `~/.dotnet`). Le lanceur détecte automatiquement `dotnet`.

## Construction

Nécessite le SDK **.NET 10**, `dpkg-deb`, `makensis` et `unzip`.

```bash
dotnet run --project tests/Tests.csproj

# Ubuntu amd64
dotnet publish -c Release -r linux-x64 --self-contained true \
  -p:PublishSingleFile=true -p:DebugType=none -o publish/linux-x64
bash packaging/build-deb.sh

# Windows x64
dotnet publish -c Release -r win-x64 --self-contained true \
  -p:PublishSingleFile=true -p:DebugType=none -o publish/win-x64
FFMPEG_WIN_ZIP=/tmp/ffbin/ffmpeg-win.zip bash packaging/build-win.sh

# Linux RISC-V 64 (.deb + .tar.gz)
dotnet publish -c Release --self-contained false \
  -p:DebugType=none -p:UseAppHost=false -o publish/linux-riscv64
bash packaging/build-riscv.sh

# macOS Apple Silicon
dotnet publish -c Release -r osx-arm64 --self-contained true \
  -p:PublishSingleFile=true -p:DebugType=none -o publish/osx-arm64
FFMPEG_MAC_BIN=/chemin/vers/ffmpeg-arm64 bash packaging/build-mac.sh
```

## macOS : première ouverture

Téléchargez la [version macOS Apple Silicon](https://github.com/gringo1er-rgb/suno-exporter-desktop/releases/latest) et remplacez l'ancienne app dans Applications. Le paquet est signé ad hoc mais n'est pas notarié par Apple. Si macOS demande une confirmation, tentez l'ouverture, fermez l'alerte, puis allez dans **Réglages Système → Confidentialité et sécurité → Ouvrir quand même**.

## Licence

MIT (code de l'app). ffmpeg est un logiciel tiers (LGPL/GPL selon build) téléchargé séparément.
