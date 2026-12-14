# ThixGit – Logo

Ein Commit-Graph wie in der App: der Hauptzweig (weiß, schwebend) mit drei Commits, unten zweigt ein Feature-Zweig (Weiß 0.72) mit zwei
Commits ab und kehrt oben im Merge-Commit – dem Ring – zurück. Seegrüne Kachel im Icon-System von Matthix.Apps (`docs/ICONS.md`,
Motiv `ThixGit` in `tools/icon-system/motifs/30-thix.mjs`). Anders als MatGit (Bronze, ein Ast, der abzweigt und nicht zurückkehrt).

| Farbe | Wert | Einsatz |
|---|---|---|
| Akzent | **#10B094** | App-Akzent (Seegrün); im OKLab-Abstand ≥ 0,10 zu allen Thix-/Desktop-Apps (am nächsten: ThixShot 0,116, ThixInstall und ThixGate 0,157) |
| Kachel-Verlauf | **#4BBC99 → #107A66** | Kachel (aus dem Akzent abgeleitet, `color.mjs`); Weiß auf #107A66 hat 5,25 : 1 |
| Papier | **#FFFFFF → #E1F5EF** | Hauptzweig und seine Commits |
| Tinte | **#015B4B** | Commits auf Weiß (Punkt, Ring), auf dem Feature-Zweig mit 72 % |
| Schatten | **#02372D** (40 %) | der eine Schatten unter dem Hauptzweig |

| Datei | Detailstufe | Einsatz |
|---|---|---|
| `icon.svg` | voll (ab 40 px): drei Commits auf dem Hauptzweig, zwei auf dem Feature-Zweig, Merge-Ring | App-Icon (Windows-.ico ab 40 px, macOS-.icns ab 64 px), Fenster, Über-Seite, MatCloud, MatLauncher |
| `icon-small.svg` | reduziert (16–32 px): dicke Linien, nur die beiden Enden des Hauptzweigs und ein Commit auf dem Feature-Zweig | Favicon, kleine .ico-Größen, Windows-Infobereich (`tray-windows.ico`) |
| `icon-bleed.svg` | voll, randlose Kachel | Startbildschirme und „maskable“: `png/thixgit-cloud-*.png` |
| `logo-tray.svg` | einfarbig, ohne Kachel: der Graph mit Merge-Ring | macOS-Menüleiste (Template-Bild, das System färbt es): `png/thixgit-tray-44.png`, `src/ThixGit/Assets/tray-macos.png` |
| `logo-full.svg` | Icon und Wortmarke „Thix**Git**“ | README, Kopfzeilen, Über-Seiten: `png/thixgit-full.png` |

`png/` enthält alle gerenderten Größen: `thixgit-{16…1024}.png` (Kachel, bis 32 px die kleine Variante), `thixgit-mac-*.png` (mit dem Rand,
den Apple um die Kachel verlangt; `scripts/package-macos.sh` baut daraus das `.icns`), `thixgit-cloud-{180,192,512}.png` (randlos, ohne Alpha).
`src/ThixGit/Assets/`: `thixgit.ico` (16, 20, 24, 32, 40, 48, 64, 256), `thixgit.icns`, `logo-256.png`, `logo-64.png`, `tray-windows.ico`
(16–48, kleine Variante), `tray-macos.png` (44 px, Template).

## Neu erzeugen

Das Icon wird nie hier gezeichnet: Motiv in Matthix.Apps ändern, dort bauen, hierher rendern (resvg, **nie Edge oder Chrome**):

```
cd ../Matthix.Apps
node tools/icon-system/build.mjs
R="node tools/icon-system/render.mjs ThixGit"
G=../ThixGit
$R --svg tile $G/branding/icon.svg; $R --svg small $G/branding/icon-small.svg; $R --svg bleed $G/branding/icon-bleed.svg
for s in 16 20 24 32 40 48 64 128 256 512 1024; do $R --png tile $s $G/branding/png/thixgit-$s.png; done
for s in 16 32 64 128 256 512 1024; do $R --png tile $s $G/branding/png/thixgit-mac-$s.png --mac; done
for s in 180 192 512; do $R --png bleed $s $G/branding/png/thixgit-cloud-$s.png --rgb; done
$R --ico 16,20,24,32,40,48,64,256 $G/src/ThixGit/Assets/thixgit.ico
$R --icns $G/src/ThixGit/Assets/thixgit.icns
$R --png tile 256 $G/src/ThixGit/Assets/logo-256.png; $R --png tile 64 $G/src/ThixGit/Assets/logo-64.png
cd $G && node tools/icons/render-extras.mjs     # logo-full.svg/png, tray-macos.png, tray-windows.ico
```

Danach die Kopien nachziehen: MatCloud `src/MatCloud/wwwroot/img/apps/thixgit.svg`, `thixgit-small.svg`, `thixgit-256.png`,
`thixgit-512.png` (`$R --svg tile|small …`, `$R --png tile 256|512 …`) und MatLauncher `src/MatLauncher/Assets/apps/thixgit.png`
(`$R --png tile 256 …`); im Katalog `data/inventory/ThixGit.json` (Icon, Farbe) und `node tools/build.mjs`.
