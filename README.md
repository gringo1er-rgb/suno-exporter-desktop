# Suno Exporter (Desktop)

Portage Windows / macOS / Ubuntu de l'app Android [Suno Exporter](https://github.com/gringo1er-rgb/suno-exporter) — mêmes fonctions, mêmes règles de déchiffrement, interface en français.

## Fonctions (reprises de l'Android, toutes validées)

- **Connexion compte Suno** : **Se connecter dans le navigateur** (onglet Compte) lance Chrome/Edge/Chromium dans un profil temporaire isolé ; l’utilisateur se connecte normalement (Google, 2FA, passkeys, confirmation téléphone) et l’application récupère la session seule, sans copie de cookie. L’import manuel du cookie `__session` reste le repli si aucun navigateur n’est trouvé ou si la fenêtre ne se ferme pas. Ne partagez jamais le cookie `__session`.
- **Bibliothèque** : affichage dès les premières pages, puis chargement progressif des autres titres, recherche et sélection multiple (Tout / Rien). Si une page échoue, les titres déjà chargés restent visibles.
- **Fichiers** : affiche les sources M4A/WAV, les métadonnées TXT et les MP3 du dossier sélectionné. Boutons **Actualiser** et **Choisir le dossier…** dans l’onglet.
- **Aperçu audio avant export** : bouton ▶ sur chaque piste (télécharge, déchiffre en cache, lit ; re-taper = stop).
- **Export M4A + TXT** : droits Mango (`POST /api/mango/rights`), KEK = SHA-256 du JWT (repli `glt`), enveloppes AES-GCM, média AES-CTR ; sidecar TXT complet (artiste, tags, modèle, durée, paroles, prompt, URL de pochette).
- **Nom des fichiers au choix** : Titre - Artiste / Titre seul / Artiste - Titre.
- **Dossier de destination au choix** (par défaut `~/Downloads/SunoExport`).
- **Conversion MP3** : ffmpeg (libmp3lame VBR q2, trame Xing), ID3v2.3 (titre, artiste, album, genre, année, paroles et pochette).
- **Paroles synchronisées** : le TXT contient `lyrics:` et, si des repères sont fournis, `lyrics_timed:` au format `[mm:ss.mmm]texte`. Le MP3 contient le texte (`USLT`) et les repères en millisecondes (`SYLT`, affichage selon le lecteur). Les repères proviennent des métadonnées déjà disponibles ou d’un `.lrc` du même nom placé dans le dossier avant export ou conversion. Sans source horodatée, aucun repère n’est inventé. Décochez la suppression des sources après conversion pour garder aussi le TXT.
- **Nettoyage automatique** : les `.m4a`/`.txt` sont supprimés quand le MP3 est créé sans erreur (case décochable dans Compte).
- **Alerte de fin** : notification système + boîte de dialogue résumant erreurs éventuelles.
- **Clic sur un MP3** : ouvre son dossier dans l'explorateur du système.

## Prérequis d'exécution

- **Ubuntu/Debian** : `ffmpeg` (le paquet `.deb` le déclare en dépendance).
- **Windows** : ffmpeg inclus dans l'installeur.
- **macOS** : ffmpeg inclus dans le `.app` (puce Apple Silicon).

## Construction

Nécessite le SDK .NET 8, `dpkg-deb`, `nsis` (`sudo apt install nsis`) et `unzip`.

```bash
dotnet publish -c Release -r linux-x64 --self-contained true -o publish/linux-x64
dotnet publish -c Release -r win-x64   --self-contained true -o publish/win-x64

bash packaging/build-deb.sh          # out/suno-exporter_1.3.8_1_amd64.deb
FFMPEG_WIN_ZIP=/tmp/ffbin/ffmpeg-win.zip bash packaging/build-win.sh  # out/SunoExporter-1.3.8-win64-setup.exe
```

Pour le Mac, publiez dans un dossier vide :

```bash
dotnet publish -c Release -r osx-arm64 --self-contained true \
  -p:PublishSingleFile=true -p:DebugType=none -o publish/osx-arm64
```

Assemblez et signez sur un Mac (transférez `publish/osx-arm64` si la compilation a été faite ailleurs) :

```bash
FFMPEG_MAC_BIN=/chemin/vers/ffmpeg-arm64 bash packaging/build-mac.sh
mkdir -p out/macos-smoke
ditto -x -k out/SunoExporter-1.3.8-macos-arm64.zip out/macos-smoke
bash tests/smoke-macos.sh out/macos-smoke/SunoExporter.app
```

Le test de lancement exige une session graphique macOS ouverte.

Tests du cœur : `dotnet run --project tests/Tests.csproj`.

Régression de la liste d’espaces : `dotnet run --project tests/ui/WorkspaceSmoke.csproj` (session graphique, ou `xvfb-run -a` sur Linux). Ajoutez `-- --export-only` pour tester le clic Exporter et la reconstruction de la liste après un export refusé faute de session. Les deux tests utilisent des titres de test et n’accèdent pas à un compte Suno.

## macOS : première ouverture

Téléchargez la [version macOS Apple Silicon](https://github.com/gringo1er-rgb/suno-exporter-desktop/releases/latest) et remplacez l'ancienne app dans Applications. Le paquet est signé ad hoc mais n'est pas notarié par Apple. Si macOS demande une confirmation, tentez l'ouverture, fermez l'alerte, puis allez dans **Réglages Système → Confidentialité et sécurité → Ouvrir quand même** et confirmez. Voir [l'aide Apple](https://support.apple.com/fr-fr/102445).

## Licence

MIT (code de l'app). ffmpeg est un logiciel tiers (LGPL/GPL selon build) téléchargé séparément.
