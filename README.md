# ThixGit

**Git-Client für Windows und macOS** (C#, Avalonia mit MatDesktop) – eine Alternative zu GitKraken und SourceTree, mit dem Fokus auf
GitKraken: mehrere Repositories als Tabs, in der Mitte der farbige **Commit-Graph** mit Branches und Tags, links die Seitenleiste (Lokal,
Remote, Pull Requests, Tags, Stashes, Submodule, Worktrees), rechts Commit-Details bzw. das **Staging** (Dateien, Hunks und Zeilen),
oben die Werkzeugleiste (Rückgängig, Wiederholen, Pull, Push, Branch, Stash, Pop). Dazu Diff-Ansicht, Konflikt-Editor, interaktives Rebase,
Blame, Dateiverlauf, **Profile** (Git-Identitäten) und **Konten** bei GitHub, GitLab, Gitea und MatGit mit Pull Requests.

Mit der **MatCloud** hat jeder deiner Computer dieselbe Repository-Liste, dieselben Profile und Konten – Inhalte der Repositories und Tokens
bleiben auf dem Computer.

![Ein Repository als Tab: Graph mit Branches und Tags, links Lokal, Remote, Pull Requests, Tags und Stashes, rechts der Commit](docs/images/main-repository-light.png)

## Was ThixGit kann

- **Repositories als Tabs:** jedes offene Repository steht im Menü links (Name, aktueller Branch, ×), bleibt beim Umschalten geladen und kommt
  beim nächsten Start wieder. Schließen mit ×, mittlerer Maustaste oder Strg/⌘+W, wechseln mit Strg+Tab, neu laden mit F5.
- **Commit-Graph wie in GitKraken:** farbige Lanes, Branch- und Tag-Chips (lokal gefüllt, Remote mit Wolke, der aktuelle mit Haken), die
  **WIP-Zeile** oben, Suche (Strg/⌘+F) mit Hervorhebung, Spalten zum Ein- und Ausblenden, flüssig auch bei 100 000 Commits. Ziehe einen Branch
  auf einen Commit oder Branch: Merge, Rebase oder Reset.
- **Seitenleiste:** Lokal (mit ↑/↓ gegenüber dem Upstream), Remote, **Pull Requests**, Tags, Stashes, Submodule, Worktrees – filterbar, jeder
  Eintrag mit Kontextmenü; Doppelklick checkt einen Branch aus.
- **Staging:** Dateien, **Hunks und einzelne Zeilen** stagen, zurücknehmen oder verwerfen (verwerfen fragt vorher), Commit-Nachricht mit
  72-Zeichen-Zähler, Amend, Strg/⌘+Enter committet.
- **Rückgängig und Wiederholen** für Commits, Checkout, Branches, Tags, Reset, Merge, Rebase, Cherry-Pick, Revert und Stash.
- **Pull, Push, Fetch** mit Fortschritt; Erzwingen nur „mit Lease“; geschützte Branches per Richtlinie.
- **Diff** einheitlich oder nebeneinander, mit markierten Wörtern, Kontextzeilen, „Leerzeichen ignorieren“; **Blame** und **Dateiverlauf**.
- **Konflikte:** Banner während Merge, Rebase oder Cherry-Pick, Konflikt-Editor mit Ours / Basis / Theirs je Konflikt und frei bearbeitbarem
  Ergebnis.
- **Interaktives Rebase:** Reihenfolge ändern, Übernehmen, Umformulieren, Zusammenfassen, Verwerfen – mit Vorschau, was bleibt.
- **Klonen, Neues Repository, Hinzufügen:** klonen aus einer Adresse oder direkt aus deinem Konto, neue Repositories mit .gitignore und README.
- **Profile** (Name, E-Mail, Signieren mit SSH oder OpenPGP) je Repository und **Konten** bei GitHub, GitLab, Gitea und MatGit: Tokens für
  Pull, Push und Pull Requests, sicher auf dem Computer (DPAPI / Schlüsselbund). Fragt git doch nach einem Passwort, fragt ThixGit – und
  merkt es sich auf Wunsch als Konto.
- **Im Hintergrund:** holt offene Repositories regelmäßig ab und meldet neue Commits auf dem Upstream; startet bei der Anmeldung, lebt im
  Infobereich / in der Menüleiste und aktualisiert sich selbst.

## Screenshots

| Staging | Konflikt beim Merge |
|---|---|
| ![WIP-Zeile, nicht gestagte und gestagte Dateien, Commit-Nachricht](docs/images/main-repository-wip-light.png) | ![Banner, Konflikte, Merge committen](docs/images/repo-merge-conflict-dark.png) |

| Diff mit markierten Wörtern | Nebeneinander |
|---|---|
| ![Ausgewählte Zeilen stagen oder verwerfen](docs/images/diff-unified-light.png) | ![Links vorher, rechts nachher](docs/images/diff-split-dark.png) |

| Konflikt-Editor | Interaktives Rebase |
|---|---|
| ![Ours, Basis, Theirs je Konflikt](docs/images/conflict-editor-light.png) | ![Reihenfolge, Umformulieren, Zusammenfassen, Verwerfen](docs/images/interactive-rebase-dark.png) |

| Blame | Dateiverlauf |
|---|---|
| ![Wer welche Zeile zuletzt geändert hat](docs/images/blame-light.png) | ![Die Commits einer Datei mit ihrem Diff](docs/images/file-history-light.png) |

| Repositories | Ein Repository |
|---|---|
| ![Die Liste mit Gruppe, Ordner und zuletzt geöffnet](docs/images/main-repositories-light.png) | ![Name, Gruppe, Farbe, Ordner auf diesem Computer](docs/images/main-repository-general-light.png) |

| Klonen aus dem Konto | Pull Request erstellen |
|---|---|
| ![Repositories des Kontos durchsuchen](docs/images/dialog-clone-account-dark.png) | ![Von, Nach, Titel, Beschreibung](docs/images/dialog-pull-request-light.png) |

| Profile | Konten |
|---|---|
| ![Git-Identitäten mit Signatur](docs/images/main-profiles-light.png) | ![GitHub, GitLab, MatGit](docs/images/main-accounts-dark.png) |

Alle Bilder (hell und dunkel) liegen in [docs/images](docs/images); `ThixGit --snapshot <Ordner>` zeichnet sie neu.

## Stand

**In Arbeit (Nightly).** Fertig: Git-Engine (git-CLI), Commit-Graph, Repository-Ansicht mit Seitenleiste, Details und Staging, Diff, Blame,
Dateiverlauf, Konflikt-Editor, interaktives Rebase, Rückgängig/Wiederholen, Klonen/Neu/Hinzufügen, Profile, Konten mit Pull Requests,
MatCloud-Abgleich, Setup, Updates. Auf dem Mac noch nicht von Hand geprüft ([docs/MACOS-CHECKS.md](docs/MACOS-CHECKS.md)). Das Konzept steht in
[docs/CONCEPT.md](docs/CONCEPT.md).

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
