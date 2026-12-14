# ThixGit – Logo

**Noch offen.** Das Logo von ThixGit wird mit dem Icon-System von Matthix.Apps gebaut (`docs/ICONS.md`, `tools/icon-system/render.mjs`
dort) – kein eigener Generator in diesem Repository.

Bis dahin sind die Dateien in `src/ThixGit/Assets` (`thixgit.ico`, `logo-256.png`, `logo-64.png`, `tray-windows.ico`, `tray-macos.png`)
**Platzhalter**, damit der Build läuft; der Akzent `#0F766E` (`App.Accent`) ebenso.

Was das Logo liefern muss (Detailstufen wie bei allen Thix-Apps):

| Datei | Detailstufe | Einsatz |
|---|---|---|
| `logo-icon.svg` | voll (ab 48 px) | App-Icon (Windows-.ico ab 48 px, macOS-.icns), Fenster, Über-Seite |
| `logo-small.svg` | reduziert (16–32 px) | Favicon, kleine .ico-Größen, Infobereich |
| `logo-tray.svg` | einfarbig, ohne Kachel | macOS-Menüleiste (Template-Bild) |
| `logo-cloud.svg` | randlose Kachel | Startbildschirme und MatCloud (auch „maskable“) |
| `logo-full.svg` | Icon und Wortmarke „Thix**Git**“ | README, Kopfzeilen |

`scripts/package-macos.sh` erwartet `branding/png/thixgit-mac-{16,32,64,128,256,512,1024}.png` (mit dem Rand, den Apple um die Kachel
verlangt) für das `.icns` – ohne sie scheitert der macOS-Job der CI.
