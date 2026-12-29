# ThixGit

**Git-Client für Windows, macOS und Linux** (C#, Avalonia mit MatDesktop) – eine Alternative zu GitKraken und SourceTree: der farbige
**Commit-Graph** von GitKraken mit dem Arbeitsbereich von SourceTree. Oben in der Titelleiste das offene Repository mit seinem Branch (ein
Klick wechselt, wie die Bibliothek in den anderen Thix-Programmen), links im Menü **Änderungen**, **Verlauf**, Pull Requests, Branches,
Remotes, Tags und Stashes, rechts die Werkzeugleiste und **Tabs**: Verlauf (Graph, darunter der gewählte Commit mit seinem Diff),
Änderungen (gestagte und nicht gestagte Dateien, Diff mit Hunk- und Zeilen-Staging, Commit-Nachricht) und was du öffnest – Commits,
Stashes, Vergleiche, Dateiverlauf, Blame, Pull Requests. Dazu Konflikt-Editor, interaktives Rebase, **Profile** (Git-Identitäten) und
**Konten** bei GitHub, GitLab, Gitea und MatGit mit Pull Requests.

Mit der **MatCloud** hat jeder deiner Computer dieselbe Repository-Liste, dieselben Profile und Konten – Inhalte der Repositories und Tokens
bleiben auf dem Computer.

![Verlauf: oben der Graph mit Branches und Tags, darunter der gewählte Commit mit Dateien und Diff; links im Menü Änderungen, Verlauf, Pull Requests, Branches, Remotes, Tags](docs/images/main-repository-light.png)

## Was ThixGit kann

- **Ein Repository, schnell gewechselt:** oben in der Titelleiste steht das offene Repository mit Status-Punkt und Branch; ein Klick (oder
  Strg/⌘+O) zeigt die anderen – Favoriten zuerst, dann je Projektordner, dann die übrigen, mit Suche bei vielen –, dazu Hinzufügen,
  Projektordner hinzufügen, Klonen, Neu. Strg+Tab
  springt zum vorigen zurück; die letzten drei bleiben geladen. Das offene Repository kommt beim nächsten Start wieder, F5 lädt neu.
- **Tabs wie in einem Editor:** „Verlauf“ und „Änderungen“ stehen fest, dazu öffnest du Commits (Doppelklick im Graph), Stashes, Vergleiche,
  Dateiverlauf, Blame und Pull Requests in eigenen Tabs – Schließen mit ×, mittlerer Maustaste oder Strg/⌘+W, wechseln mit Strg+Bild auf/ab.
- **Commit-Graph wie in GitKraken:** farbige Lanes, Branch- und Tag-Chips (lokal gefüllt, Remote mit Wolke, der aktuelle mit Haken), die
  **WIP-Zeile** oben, Suche (Strg/⌘+F) mit Hervorhebung, Spalten zum Ein- und Ausblenden, flüssig auch bei 100 000 Commits. Darunter wie in
  SourceTree der gewählte Commit: Nachricht, Autor, Eltern, Dateien und der Diff der gewählten Datei. Ziehe einen Branch auf einen Commit
  oder Branch: Merge, Rebase oder Reset.
- **Alles im Menü statt einer zweiten Leiste:** Branches (mit ↑/↓ gegenüber dem Upstream), Remotes, **Pull Requests**, Tags, Stashes,
  Submodule, Worktrees – mit Zahlen, auf- und zuklappbar (je Repository gemerkt), große Gruppen filterbar, jeder Eintrag mit Kontextmenü;
  ein Klick zeigt den Commit im Verlauf, ein Doppelklick checkt einen Branch aus.
- **Änderungen wie in SourceTree:** gestagte und nicht gestagte Dateien links, rechts der Diff – **Hunks und einzelne Zeilen** stagen,
  zurücknehmen oder verwerfen (verwerfen fragt vorher) –, unten die Commit-Nachricht mit 72-Zeichen-Zähler, Amend, „Sofort pushen“;
  Strg/⌘+Enter committet.
- **Werkzeugleiste:** Rückgängig, Wiederholen, Abrufen, Pull, Push, Branch, Merge …, Stash, Pop, Tag …, Im Ordner zeigen und Terminal.
- **Rückgängig und Wiederholen** für Commits, Checkout, Branches, Tags, Reset, Merge, Rebase, Cherry-Pick, Revert und Stash.
- **Pull, Push, Fetch** mit Fortschritt; Erzwingen nur „mit Lease“; geschützte Branches per Richtlinie.
- **Diff** einheitlich oder nebeneinander, mit markierten Wörtern, Kontextzeilen, „Leerzeichen ignorieren“; **Blame** und **Dateiverlauf**.
- **Konflikte:** Banner während Merge, Rebase oder Cherry-Pick; im Tab „Änderungen“ die Konfliktblöcke einer Datei (unsere / ihre Seite
  farbig getrennt) mit „Konflikt lösen …“, „Unsere Seite nehmen“, „Ihre Seite nehmen“; Konflikt-Editor mit Ours / Basis / Theirs je
  Konflikt und frei bearbeitbarem Ergebnis.
- **Interaktives Rebase:** Reihenfolge ändern, Übernehmen, Umformulieren, Zusammenfassen, Verwerfen – mit Vorschau, was bleibt.
- **Projektordner:** statt jedes Repository einzeln hinzuzufügen, wählst du den Ordner, in dem sie liegen (z. B. `C:\Users\Anna\Source`).
  ThixGit findet darin alle Repositories selbst – bis zur gewählten Tiefe, ohne `node_modules`, `bin`, `obj` & Co. –, nimmt neue von
  allein auf (oder fragt erst, wenn du es so willst), merkt, wenn eins verschwindet, und meldet sich im Infobereich („2 neue Repositories in
  Source“). Ein entferntes Repository nimmt der Ordner nicht wieder auf, bis du „Wieder aufnehmen“ wählst. Mit der MatCloud hat jeder
  Computer seinen eigenen Ordner; ein Repository, das ein anderer Computer schon kennt, wird übernommen statt doppelt angelegt.
- **Klonen, Neues Repository, Hinzufügen:** klonen aus einer Adresse oder direkt aus deinem Konto, neue Repositories mit .gitignore und README.
- **Profile** (Name, E-Mail, Signieren mit SSH oder OpenPGP) je Repository und **Konten** bei GitHub, GitLab, Gitea und MatGit: Tokens für
  Pull, Push und Pull Requests, sicher auf dem Computer (DPAPI / Schlüsselbund). Fragt git doch nach einem Passwort, fragt ThixGit – und
  merkt es sich auf Wunsch als Konto.
- **Im Hintergrund:** holt offene Repositories regelmäßig ab und meldet neue Commits auf dem Upstream; startet bei der Anmeldung, lebt im
  Infobereich / in der Menüleiste und aktualisiert sich selbst.

## Screenshots

| Änderungen | Konflikt beim Merge |
|---|---|
| ![Gestagte und nicht gestagte Dateien, der Diff mit Hunk-Staging, die Commit-Nachricht](docs/images/main-repository-changes-light.png) | ![Banner, die Konfliktblöcke der Datei, Konflikt lösen, Merge committen](docs/images/repo-merge-conflict-dark.png) |

| Tabs für Geöffnetes | Repository wechseln |
|---|---|
| ![Ein Commit, ein Dateiverlauf und ein Pull Request als Tabs](docs/images/main-repository-tabs-dark.png) | ![Die Auswahl in der Titelleiste: Favoriten, je Projektordner, die übrigen, Klonen](docs/images/main-repository-picker-light.png) |

| Projektordner | Was ein Projektordner gefunden hat |
|---|---|
| ![Die Projektordner Source und Kunden mit Anzahl, letzter Suche und „Neue aufnehmen“](docs/images/main-folders-light.png) | ![Aufgenommen, Bekannt, Ausgelassen; die Repositories des Ordners und „Wieder aufnehmen“](docs/images/main-folder-repositories-dark.png) |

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

**In Arbeit (Nightly).** Fertig: Git-Engine (git-CLI), Commit-Graph, Repository-Ansicht (Layout 2: Auswahl in der Titelleiste, Gruppen im
Menü, Tabs Verlauf / Änderungen), Diff, Blame,
Dateiverlauf, Konflikt-Editor, interaktives Rebase, Rückgängig/Wiederholen, Klonen/Neu/Hinzufügen, Projektordner, Profile, Konten mit Pull Requests,
MatCloud-Abgleich, Setup, Updates. Auf dem Mac noch nicht von Hand geprüft ([docs/MACOS-CHECKS.md](docs/MACOS-CHECKS.md)). Das Konzept steht in
[docs/CONCEPT.md](docs/CONCEPT.md).

## Installieren

Später über den **MatLauncher** (thixapps.de) – oder direkt aus den [Releases](https://github.com/Real-TTX/ThixGit/releases):

- **Windows:** `ThixGitSetup.exe` (das Programm ist sein eigenes Setup).
- **macOS:** `ThixGit-macOS-arm64.dmg` (Apple Silicon) bzw. `-x64.dmg` (Intel), ThixGit nach „Programme“ ziehen. Ohne Developer-ID-Signatur
  fragt Gatekeeper einmal (Rechtsklick › Öffnen).
- **Linux** (x64): `ThixGit-linux-x64.tar.gz` entpacken und `./install.sh` starten – ohne Root-Rechte; `./install.sh --remove` entfernt es wieder.

## Versionen

| Branch | Kanal | Version |
|---|---|---|
| `main` | Release | `0.1.<Build>-<Datum>` |
| `dev` | Nightly | `nightly-<Build>-<Datum>` |
| lokal | – | `local-<Datum>` |

© Matthias Schmoldt
