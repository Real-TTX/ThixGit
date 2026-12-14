# ThixGit

**Git-Client für Windows und macOS** (C#, Avalonia mit MatDesktop) – eine Alternative zu GitKraken und SourceTree, mit dem Fokus auf
GitKraken: mehrere Repositories als Tabs, in der Mitte der farbige **Commit-Graph** mit Branches und Tags, links die Seitenleiste (Lokal,
Remote, Pull Requests, Tags, Stashes, Submodule, Worktrees), rechts Commit-Details bzw. das **Staging** (Dateien, Hunks und Zeilen),
oben die Werkzeugleiste (Rückgängig, Wiederholen, Pull, Push, Branch, Stash, Pop). Dazu Diff-Ansicht, Konflikt-Editor, interaktives Rebase,
Blame, Dateiverlauf, **Profile** (Git-Identitäten) und **Konten** bei GitHub, GitLab, Gitea und MatGit mit Pull Requests.

Mit der **MatCloud** hat jeder deiner Computer dieselbe Repository-Liste, dieselben Profile und Konten – Inhalte der Repositories und Tokens
bleiben auf dem Computer.

## Stand

**In Arbeit.** Das Gerüst steht: Setup, Updates (OTA, auf Wunsch vollautomatisch), Autostart, Infobereich / Menüleiste, MatCloud-Anbindung,
Einstellungen, Über-Seite. Die Git-Funktionen folgen. Das Konzept steht in [docs/CONCEPT.md](docs/CONCEPT.md).

## Installieren

Später über den **MatLauncher** (thixapps.de) – oder direkt aus den [Releases](https://github.com/Real-TTX/ThixGit/releases):

- **Windows:** `ThixGitSetup.exe` (das Programm ist sein eigenes Setup).
- **macOS:** `ThixGit-macOS-arm64.dmg` (Apple Silicon) bzw. `-x64.dmg` (Intel), ThixGit nach „Programme“ ziehen. Ohne Developer-ID-Signatur
  fragt Gatekeeper einmal (Rechtsklick › Öffnen).

## Versionen

| Branch | Kanal | Version |
|---|---|---|
| `main` | Release | `0.1.<Build>-<Datum>` |
| `dev` | Nightly | `nightly-<Build>-<Datum>` |
| lokal | – | `local-<Datum>` |

© Matthias Schmoldt
