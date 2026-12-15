# ThixGit – Konzept

Stand 14.12.2026. Init-Prompt des Owners: „Eine Alternative zu GitKraken Desktop und SourceTree – Fokus GitKraken. C#-Desktop-App für
Windows und macOS mit Setups, moderner Stil („Apple-like“). Anbindung an ThixCloud (= MatCloud) zum Speichern der Daten.“ Dazu seine
Guidelines (General/Versionierung, Logo, Git, C#, UI, Autostart, Update OTA + optional Voll-Auto-Update, GitHub Actions, ThixCloud).

## 1. Was ThixGit ist

Ein grafischer Git-Client im Stil von GitKraken: mehrere Repositories als Tabs, in der Mitte der farbige **Commit-Graph** (Lanes, Branch-
und Tag-Etiketten, WIP-Zeile oben), links die **Seitenleiste** (Lokal, Remote, Pull Requests, Tags, Stashes, Submodule, Worktrees),
rechts **Commit-Details** bzw. der **Staging-Bereich** (Dateien stagen/unstagen, Hunks und Zeilen, Commit-Nachricht, Amend), oben die
**Werkzeugleiste** (Rückgängig, Wiederholen, Pull, Push, Branch, Stash, Pop). Dazu Diff-Ansicht (vereinheitlicht und nebeneinander),
Konflikt-Editor (Ours/Theirs/Beide je Konfliktstelle), interaktives Rebase, Blame, Dateiverlauf, Klonen/Initialisieren, Profile
(Git-Identitäten), Konten bei Hostern (GitHub, GitLab, Gitea, MatGit) mit Pull Requests. Kein Command-Palette (Guideline).

**ThixGit ist Thix** (desktop-first, kein eigener Server; NAMING.md). Es ist kein Client von MatGit, kann MatGit aber als Hoster
(Gitea-kompatible API) anbinden.

## 2. Kennungen (neu, gleich nach dem Namen)

| Was | Wert |
| --- | --- |
| Repo | `Real-TTX/ThixGit` (öffentlich), Ordner `Development/ThixGit` |
| Projekte | `src/ThixGit.Core` (ohne UI), `src/ThixGit` (Avalonia), `tests/ThixGit.Tests`, `ThixGit.slnx` |
| Exe / Setup | `ThixGit.exe` / `ThixGitSetup.exe` (das Programm selbst, wie bei allen Thix-Apps) |
| macOS | `ThixGit.app`, Bundle `info.schmoldt.thixgit`, `ThixGit-macOS-arm64.dmg` / `-x64.dmg` |
| Update-Manifest | `thixgit-update.json`, rollende Releases `release-channel` (main) / `nightly-channel` (dev), versioniert `v<version>` |
| Datenordner | `%LOCALAPPDATA%\ThixGit` bzw. `~/Library/Application Support/ThixGit`, Store `thixgit.db`, `settings.json`; `THIXGIT_DATA_DIR` |
| Richtlinien | `HKLM\SOFTWARE\Policies\ThixGit` bzw. macOS-Profil `info.schmoldt.thixgit` |
| MatCloud | App-ID **`git`** (Vertrag 1.35.0, `CloudApps.Git`), allgemeiner Sync |
| MatLauncher | Id `thixgit`, ShortName `git`, Seite thixapps.de/apps/git |
| Versionen | Major/Minor 0.1 in `Directory.Build.props`; release `0.1.<run>-<datum>`, nightly `nightly-<run>-<datum>`, local `local-<datum>` |

## 3. Git-Engine

**Die git-CLI** (wie GitHub Desktop, Fork, SourceTree): voller Funktionsumfang (Rebase, Hooks, LFS, Signieren, Credential-Manager,
SSH-Agent), die Konfiguration des Nutzers gilt. Ausgaben werden nur in maschinenlesbaren Formaten gelesen (`status --porcelain=v2 -z`,
`log -z --format=…`, `for-each-ref --format=…`, `diff --no-color --no-ext-diff`, `blame --porcelain`, `--numstat -z`). Jeder Aufruf mit
`-c core.quotepath=false -c color.ui=false`, `GIT_TERMINAL_PROMPT=0`, `LC_ALL=C` für Fehlertexte, `GIT_OPTIONAL_LOCKS=0` bei Lesezugriffen.

- **Git finden** (`GitLocator`): Einstellung → PATH → übliche Orte (Windows: Program Files\Git, %LOCALAPPDATA%\Programs\Git, eigenes
  MinGit; macOS: /usr/bin/git (Xcode-Tools), /opt/homebrew/bin, /usr/local/bin). Fehlt Git: Seite „Git einrichten“ – Windows: **MinGit
  herunterladen** (offizielles Release von git-for-windows auf GitHub, SHA-256 aus den Release-Daten geprüft, nach
  `<Datenordner>\git`), macOS: `xcode-select --install` anstoßen. Mindestversion 2.30.
- **Anmeldedaten** (`--askpass`): `GIT_ASKPASS` und `SSH_ASKPASS` (+ `SSH_ASKPASS_REQUIRE=force`) zeigen auf `ThixGit --askpass`. Der
  Helfer fragt über eine benannte Pipe (`THIXGIT_ASKPASS_PIPE`, pro Programmstart zufällig, nur der eigene Benutzer) die laufende App:
  passt ein Konto (Host der URL), kommt dessen Token (Benutzer aus dem Konto bzw. `x-access-token`/`oauth2`); sonst ein Dialog
  (Benutzername/Passwort bzw. SSH-Passphrase), optional „Merken“ → Konto. Ohne App antwortet der Helfer leer (git bricht ab, nichts hängt).
  Der Credential-Manager des Systems bleibt vorrangig, wenn der Nutzer ihn eingerichtet hat (git fragt dann gar nicht).
- **Lange Läufe** (Fetch, Pull, Push, Clone) melden Fortschritt (`--progress`, stderr-Zeilen „Receiving objects: 45% (…)“) und lassen
  sich abbrechen.
- **Konflikte** sind kein Fehler: Merge, Rebase, Cherry-Pick, Revert, Stash-Pop liefern `GitOperationResult` mit `HasConflicts`.
  Merges laufen mit `-c merge.conflictStyle=diff3` (der Konflikt-Editor zeigt die Basis).
- **Interaktives Rebase**: `GIT_SEQUENCE_EDITOR="<ThixGit> --sequence-editor <plan.json>"` schreibt die vorbereitete Liste in git's
  todo-Datei; Umformulieren über `exec git commit --amend --only -F <datei>` bzw. `GIT_EDITOR="<ThixGit> --commit-editor <datei>"`.
- **Rückgängig/Wiederholen** (`UndoService`, pro Repository die letzten 20 Aktionen, nur im Speicher): Commit (→ `reset --soft`), Amend,
  Checkout, Branch anlegen/löschen (Sha gemerkt), Tag anlegen/löschen, Reset, Merge/Rebase/Cherry-Pick/Revert ohne Konflikte
  (`reset --keep` auf den alten HEAD), Stash anlegen (→ pop). Nur wenn HEAD noch dort steht, wo die Aktion ihn ließ; sonst erklärt
  der Knopf (Tooltip), warum nicht. Push/Fetch sind nicht rückgängig zu machen.
- **Beobachten**: FileSystemWatcher auf dem Arbeitsordner (+ `.git/HEAD`, `refs`, `index`, `MERGE_HEAD` …), 300 ms entprellt →
  Status/Refs neu. **Auto-Fetch** im Hintergrund (Einstellung, Standard 10 min, nur offene/favorisierte Repos, nie bei
  `DisableNetwork`); neue Commits auf dem Upstream des aktuellen Branches → Benachrichtigung (Tray).

## 4. Daten und MatCloud

Lokaler Store `thixgit.db` (SQLite, Regeln wie alle Thix-Apps: PascalCase, `Id`, `CreateDate`, `UpdateDate`, `UpdateState`, `SyncId`;
die Zeile hält das Record-JSON). Allgemeiner Sync, App `git`, der letzte Schreiber gewinnt (UpdatedAt), Löschungen als Tombstones.

| Sammlung | Record | Inhalt | Nie in der Cloud |
| --- | --- | --- | --- |
| `repositories` | `RepositoryRecord` | Name, Beschreibung, Gruppe, Farbe, Favorit, Remote-URL (origin), Standard-Branch, Profil-Id, **Pfade pro Computer** (`Paths`: Computer-Id → Ordner, jeder Computer nutzt seinen Eintrag; ein Repo ohne eigenen Pfad zeigt „Auf diesem Computer klonen“) | Inhalte, Tokens |
| `folders` | `RepositoryFolder` | **Projektordner** (Idee des Owners 15.12.2026: „Mutter-Repos“ – ein Ordner, in dem alle Repos liegen): Name, Beschreibung, **Pfad pro Computer**, Suchtiefe, Ausschlüsse, automatisch aufnehmen, Gruppe/Profil neuer Repos, Verschwundene entfernen, „Nicht mehr aufnehmen“-Liste; Repos tragen `FolderId` | Inhalte |
| `profiles` | `GitProfile` | Anzeigename, `user.name`, `user.email`, Signierschlüssel + Format (openpgp/ssh/keins), Standard | private Schlüssel |
| `accounts` | `HostingAccount` | Name, Art (GitHub, GitLab, Gitea, MatGit), Adresse, Benutzername | **Token** (nur `SecretService`, DPAPI/Keychain, Schlüssel `account:<id>`); auf einem anderen Gerät „Token fehlt auf diesem Computer“ |

Ohne Cloud funktioniert alles lokal. `AccessPolicy`: `LockConfiguration`, `DisableCloud`, `DisableUpdates`, `DisableNetwork` (kein
Fetch/Pull/Push/Clone/Hoster), `DisableForcePush`, `ProtectedBranches` (Liste; dort kein Force-Push, kein Löschen, kein Reset auf
gepushte Commits). Geprüft **im Business-Layer** (`GitService`, `RepositoryService`, …), die UI blendet zusätzlich aus.

### 4a. Projektordner

**Der Begriff:** ein *Projektordner* (Code: `RepositoryFolder`) ist ein Ordner, in dem Repositories liegen – die Idee des Owners vom
15.12.2026 („Mutter-Repos“): statt jedes Repository einzeln hinzuzufügen, wählt man den Ordner, und ThixGit findet darin alle selbst.

**Die Idee:**
- ThixGit durchsucht den Ordner bis zur **Suchtiefe** (1–8 Ebenen, Standard 3); ein Ordner mit `.git` ist ein Repository, in das es nicht
  weiter hineinschaut; **Ausschlüsse** (`node_modules`, `bin`, `obj` …, `*`/`?` erlaubt) und versteckte Ordner bleiben außen vor. Der
  Projektordner selbst ist nie ein Repository („Der Ordner ist selbst ein Repository – wähle den Ordner, in dem deine Repositories liegen.“);
  Verknüpfungen folgt ThixGit nur, wenn ihr Ziel im Projektordner liegt (eine nach draußen steht als Fehler im Ergebnis).
- Neue Repositories kommen **automatisch** in die Liste (mit der Gruppe und dem Profil des Projektordners) – oder, wenn „Neue Repositories
  automatisch aufnehmen“ aus ist, meldet ThixGit sie nur („1 neues Repository in Kunden gefunden – hinzufügen?“).
- Repositories, die schon (von Hand) in der Liste stehen, **gehören ab dem ersten Scan zum Projektordner** – ihre eigene Gruppe und ihr
  Profil bleiben, leere bekommen die des Projektordners. Zwei Projektordner heißen nie gleich.
- **Verschwundene** Repositories werden als „fehlt“ markiert – oder, wenn gewünscht, vergisst dieser Computer ihren Ordner. Ist dann ein
  Repository nur umbenannt oder verschoben (im Projektordner, gleiche Remote-Adresse), behält es seinen Eintrag mit Namen, Farbe und Favorit –
  auch wenn „Neue Repositories automatisch aufnehmen“ aus ist (das Verschieben eines Eintrags ist kein Aufnehmen).
- Ein Repository des Projektordners, das man aus der Liste entfernt, steht auf der Liste **„Nicht mehr aufnehmen“** – kein Scan auf keinem
  Computer holt es zurück, bis man „Wieder aufnehmen“ wählt.
- Im Hintergrund beobachtet ThixGit jeden Projektordner (neue/verschobene Ordner → nach 2 s Ruhe ein Scan), durchsucht alle beim Start und
  alle 15 Minuten und meldet Neues im Infobereich („2 neue Repositories in Source“; ein Klick zeigt sie in der Liste) – ein gefundenes,
  nicht aufgenommenes Repository nur **einmal**, unter der Richtlinie LockConfiguration gar nicht; zeigt das Fenster den Projektordner, steht
  es dort statt in einer Meldung.
- Mit der MatCloud gilt derselbe Projektordner auf jedem Computer, **jeder mit seinem eigenen Ordner**; ein Computer ohne Ordner fragt
  danach. Findet ein Computer ein Repository, das ein anderer schon kennt (gleiche Remote-Adresse), übernimmt er es statt es doppelt
  anzulegen.
- **UI:** die Seite „Repositories“ hat zwei Tabs, *Repositories* und *Projektordner* (kein eigener Menüeintrag: ein Projektordner füllt die
  Repository-Liste, das Menü bleibt bei drei Seiten). Die Liste der Projektordner (Name, Ordner auf diesem Computer bzw. „Nicht auf diesem
  Computer“, Anzahl, zuletzt durchsucht + Ergebnis, „Neue aufnehmen“; Projektordner hinzufügen …, Jetzt durchsuchen, Bearbeiten, ‹Abstand›
  Entfernen – fragt, ob seine Repositories in der Liste bleiben); die Seite eines Projektordners mit den Tabs Allgemein | Durchsuchen |
  Repositories (Scan mit Fortschritt und Ergebnis – nur die Kacheln, die etwas zeigen –, „Gefunden, noch nicht aufgenommen“ mit Aufnehmen,
  „Nicht mehr aufnehmen“ mit „Wieder aufnehmen“; die Seite folgt den Scans im Hintergrund, während sie offen ist, und zeigt beim Zurückkommen
  den neuesten; Speichern schreibt nur, was man geändert hat – was ein anderer Computer inzwischen geändert hat, bleibt). Die Repository-Liste filtert und
  sortiert nach Projektordner, die Auswahl in der Titelleiste gruppiert danach.

## 5. Schichten (C#-Guideline)

```
src/ThixGit.Core          (keine UI)
  Models/                 ThixGitEntity (+ RepositoryRecord, GitProfile, HostingAccount, SyncState), AppSettings, BusinessException
  Git/                    die Typen der Engine (CommitInfo, GitRef, WorkingTreeStatus, FileChange, FileDiff, DiffHunk, DiffLine,
                          StashInfo, RemoteInfo, SubmoduleInfo, WorktreeInfo, BlameLine, RebaseStep, GitOperationResult, GitProgress …)
  Graph/                  GraphLayout (rein): Commits in Topo-Reihenfolge → Zeilen mit Lane, Farbe, Linien
  Business/   (static)    GitService (lesen + schreiben, Validierung, Richtlinien), UndoService, ConflictService, InteractiveRebase,
                          AutoFetchService, CredentialService (askpass-Antworten), RepositoryService, ProfileService, AccountService,
                          HostingService (Pull Requests), SyncService, SettingsService, SecretService, AccessPolicy, UpdateService,
                          AutostartService, InstallService …
  Infrastructure/         GitCli (Prozess, Umgebung, Abbruch, Fortschritt), GitParsers, GitLocator, MinGitInstaller, AskpassPipe,
                          RepositoryWatcher, ThixGitStore (SQLite), SettingsStore, TokenStore, CloudClient, Hosting/(GitHub, GitLab,
                          Gitea-Client), HttpClients, Log …
src/ThixGit               (Avalonia + MatDesktop)
  MainWindow              (Layout 2, 15.12.2026) Titelleiste mit der Repository-Auswahl (genau EIN Repository offen, wie eine
                          Bibliothek; die Views der letzten drei bleiben im Speicher); Menü (MainNav): oben der Teil des offenen
                          Repositorys (RepositoryNav: Änderungen, Verlauf, Pull Requests, Branches, Remotes, Tags, Stashes …), darunter
                          Repositories, Profile, Konten, Einstellungen; Fuß: Stand zum Upstream, Cloud-Status, Version (→ Über)
  Views/                  RepositoryView (EIN Control pro Repo, mehrere gleichzeitig): Werkzeugleiste und Tabs – Verlauf (Graph,
                          darunter CommitInspector: Kopf + Dateien + Diff), Änderungen (ChangesView: StagingPanel, Diff bzw.
                          ConflictPreview, Commit-Bereich) und schließbare Tabs (Commit, Stash, Vergleich, Dateiverlauf, Blame, PR)
  Controls/               CommitGraphView (gezeichnet, virtualisiert), DiffView (vereinheitlicht/nebeneinander, Hunk-/Zeilenauswahl),
                          ListToolbar, DataTable (+ Pager), PageLayout + FormFields, ActionBar, IconLabel, InfoBar, FormErrors …
  Pages/                  RepositoriesPage (Tabs Repositories | Projektordner; + RepositoryForm: Allgemein | Remote | Profil, FolderList,
                          FolderForm: Allgemein | Durchsuchen | Repositories), ProfilesPage (+ ProfileForm),
                          AccountsPage (+ AccountForm: Allgemein | Zugang), SettingsPage (Allgemein | Git | Darstellung | Cloud |
                          Updates | Erweitert), GitSetupPage, AboutPage
  Dialogs/                Clone, Init, Branch, Tag, Push, Reset, Stash, PullRequest, InteractiveRebase, ConflictEditor, Credential,
                          Confirm, ProblemReport
```

## 6. UI-Regeln (Guideline des Owners)

- CRUD-Entitäten (Repositories, Profile, Konten): eine **Listenseite** und **eine Seite für Anlegen/Bearbeiten mit Löschen**.
- Über jeder Liste/Tabelle eine **Toolbar** mit Suche, Filter, Sortierung (`ListToolbar`); Pagination unter der Tabelle.
- Aktionen **unter** der Liste bzw. dem Formular, **links**, eine Zeile, von positiv nach negativ, Löschen mit Abstand
  (`PageLayout.Delete()`): z. B. Speichern, Zurück, ‹Abstand› Löschen.
- Icons, wo sie Sinn machen (Lucide aus MatDesktop). Tabs für Bereiche einer Entität. Felder ausblenden, die nicht passen (Konto-Art
  GitHub: keine Adresse; Signierformat „keins“: kein Schlüsselfeld).
- Abstand zwischen Kacheln/Rändern. Über-Seite über die Versionsnummer unten links. **Keine Command-Palette.**
- Farben nur aus dem MatDesktop-Theme; ThixGit gibt nur seinen Akzent. Die Lane-Farben des Graphen kommen aus der Datenpalette
  (`DataPalette`/`DataColors`), hell und dunkel geprüft.
- Mehrere gleiche Controls auf einer Seite müssen gehen (zwei RepositoryViews, zwei DiffViews nebeneinander).
- „Apple-like“: ruhig, viel Luft, abgerundete Karten, klare Typografie (MatDesktop-Look `airy`).

## 7. Autostart, Tray, Updates

- Autostart (Standard an, wie der Tray-Standard vom 13.12.2026): startet im Hintergrund ins Tray; Auto-Fetch + Benachrichtigungen.
- Tray-Menü: ThixGit öffnen, die zuletzt geöffneten Repositories, Alle abrufen (Fetch), Pausieren der Auto-Fetches, Beenden.
- Updates OTA aus den GitHub-Releases (Kanal release/nightly), Prüfsumme, optional **vollautomatisch** (Einstellungen › Updates).
