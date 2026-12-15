# ThixGit – UI seams (wave B)

> **Replaced in parts by layout 2 (15.12.2026, the owner's feedback after 0.1.12):** the repository tabs in the menu (B1) and the own
> `RefsSidebar` column and the right panel (B2) are gone. Now one repository is open at a time – chosen in the title bar's picker like
> ThixPaper's library chooser (`AppSettings.CurrentRepository`, the views of the last three kept alive, Ctrl+Tab = the one before) –, its
> groups (Änderungen, Verlauf, Pull Requests, Branches, Remotes, Tags, Stashes, Submodule, Worktrees) stand in the window's menu
> (`Controls/MainNav` + `Views/RepositoryNav` from MatNavItems), and the view has a toolbar and tabs (`Controls/ContentTabs`): Verlauf
> (graph, below it `CommitInspector` like SourceTree), Änderungen (`ChangesView`: SourceTree's File Status) and closable tabs for commits,
> stashes, comparisons, file history, blame and pull requests. A visual and a code review the same day added: the details below the graph
> as a share of the height with one diff header row, the `ConflictPreview` instead of git's combined diff, "Repository schließen"
> (picker, Ctrl/Cmd+Shift+W), the upstream state in the menu's foot, empty groups hidden. CLAUDE.md ("The UI") describes what is built;
> the plan below is history.

> **Merged into dev on 15.12.2026** (feature/ui-diff, feature/ui-repo, feature/ui-shell). What was built is described in CLAUDE.md
> ("The UI"); the snapshot sample of all three parts is now one builder, `src/ThixGit/SampleRepositories.cs`, and
> `Snapshot.DrawRepositoryViewAsync` / `DrawDiffAsync` take it as a parameter. The text below is the plan the three agents worked from.

Three UI agents work in parallel, each in its own git worktree/branch, on DISJOINT files. These are the seams between them.
Everything visual: MatDesktop theme only (`Mat.*` resources, `Themed(...)`), Lucide icons from MatDesktop, German texts, the owner's
UI rules (docs/CONCEPT.md section 6), "Apple-like" calm layout (MatDesktop look `airy`), several instances of every control per window.

## Owner B1 – shell and pages (`MainWindow*`, `App*`, `Program.cs` UI parts, `Pages/*`, `Dialogs/CloneDialog`, `Dialogs/InitDialog`,
`Dialogs/CredentialDialog`, `Tray/*`, `Texts.cs`, `Snapshot.cs`, `SampleData` UI parts)

- MatNav: **Repositories** (list), then one entry per **open repository** (name, branch below, a close "×"; middle-click closes;
  Ctrl/Cmd+W closes the current; reopened on next start – `AppSettings.OpenRepositories`), **Profile**, **Konten**; the foot: cloud state,
  Einstellungen, version → About. An open repository shows `new RepositoryView(root, record)` (B2) as the page; switching keeps the view
  alive (no reload).
- RepositoriesPage: ListToolbar (Suche, Filter Gruppe / Nur Favoriten / Nur auf diesem Computer, Sortierung Name / Zuletzt geöffnet /
  Gruppe), DataTable (Favorit-Stern, Name, Branch, Gruppe, Ordner bzw. „Nicht auf diesem Computer“, Zuletzt geöffnet), Pager; actions
  below left: Öffnen, Repository hinzufügen … (folder picker → RepositoryService.AddExistingAsync), Klonen …, Neues Repository …,
  Bearbeiten, ‹gap› Entfernen (record only, says so). Double click opens. A record without a local folder offers "Hier klonen".
- Projektordner (added 15.12.2026, after wave B): RepositoriesPage holds two tabs, Repositories | Projektordner. `FolderList` (the tab:
  ListToolbar, DataTable – name, folder on this computer or "Nicht auf diesem Computer", count, last scan + result, "Neue aufnehmen" –,
  Projektordner hinzufügen …, Jetzt durchsuchen, Bearbeiten, ‹gap› Entfernen asking whether the repositories stay) and `FolderForm` (tabs
  Allgemein | Durchsuchen | Repositories; a new folder is scanned right after Speichern; `FolderScanLine` shows the progress and runs the
  scan off the UI thread). Removing a repository of a Projektordner is "Nicht mehr aufnehmen" (`RepositoryRemoval`). After the review
  (15.12.2026): the page follows the background scans and the data of its folder while it is shown (never its fields), Zurück and Entfernen
  wait for its scan, a scan of another folder the page showed before is cancelled and never lands on it, Speichern never writes the
  Ignored list back (`UnignoreRepository`), "Jetzt durchsuchen" is a secondary button, the tiles show only what has something (Aufgenommen
  and Bekannt always), under LockConfiguration Aufnehmen / Wieder aufnehmen and the picker's writing entries are off with the lock as reason;
  `FolderScanNotifier` tells what a folder found once (not again every 15 minutes, nothing under the lock); the picker's Hinzufügen / Klonen /
  Neu / Verwalten show the tab Repositories; "Nachfragen" is a quiet outlined badge; times say their day ("heute, 12:32"). After the final
  review (15.12.2026): Speichern (also before "Jetzt durchsuchen", "Aufnehmen", "Wieder aufnehmen") writes only the fields the person changed
  since the page loaded or last saved (`RepositoryFolderService.UpdateChanges`; nothing changed: no write; a profile deleted elsewhere counts as none, like the box shows
  "Standardprofil", so it never blocks Speichern), Speichern is off while the
  page's scan runs, a page shown again takes a newer `LastScan`, a notification about the folder already shown keeps what was typed (only
  its tab Repositories and the latest scan), and the lock's reason shows on the disabled buttons (`ToolTip.ShowOnDisabled`).
- RepositoryForm (tabs Allgemein | Remote | Profil): name, description, group (editable combo of RepositoryService.Groups()), colour,
  favourite; folder (picker) on this computer; remote URL, default branch; profile (combo, "Standardprofil"), "Profil jetzt anwenden".
  Actions: Speichern, Zurück, ‹gap› Entfernen.
- ProfilesPage + ProfileForm (Allgemein | Signieren – signing fields hidden when format None); "Aus globaler Git-Konfiguration übernehmen".
- AccountsPage + AccountForm (Allgemein | Zugang): kind GitHub/GitLab/Gitea/MatGit; BaseUrl hidden for GitHub, prefilled for GitLab;
  token PasswordBox ("leer lassen = behalten"), "Verbindung testen"; a hint where to create a token per kind. "Token fehlt auf diesem
  Computer" when synced without token.
- CloneDialog: URL (or pick from an account's repositories – AccountService/HostingService.RepositoriesAsync with search), target folder
  (default `AppSettings.CloneFolder` + repo name), progress bar with git's phase, Abbrechen; on success adds the record and opens it.
- InitDialog: folder, name, initial branch (main), .gitignore template (none/VisualStudio/Node/Python/macOS – small built-in list), README.
- CredentialDialog: prompt text, host, user name (when asked), password/token or passphrase, "Als Konto merken" (creates an account).
  App sets `CredentialService.PromptRequested` to show it on the UI thread.
- SettingsPage tabs filled: Allgemein (autostart, tray, clone folder), **Git** (git path + "Suchen", found version, MinGit download on
  Windows / Xcode tools on macOS, auto-fetch interval (aus/5/10/15/30/60 min), pull mode, prune on fetch, default branch for new repos),
  **Darstellung** (dates relative/absolute, show remote branches / tags / stashes in the graph, diff layout unified/side-by-side,
  context lines, ignore whitespace, tab width), Cloud, Updates (channel, automatisch installieren), Erweitert.
- GitSetupPage: shown instead of everything when git is missing (GitService.Installation == null).
- Tray: ThixGit öffnen, recently opened repositories (open them), Alle abrufen, Auto-Fetch pausieren/fortsetzen, Beenden.
  Notification on AutoFetchService.NewCommitsOnUpstream ("3 neue Commits auf origin/main – ThixGit").
- Snapshot.cs: every page/dialog light + dark from SampleData (a real temp repo built by a script of git commands with fixed dates:
  branches main/feature/login/fix/header, a merge, tags v0.1/v0.2, a stash, a remote "origin" as a local bare repo, an uncommitted
  change, a conflict scenario for the conflict editor).

## Owner B2 – the repository view (`Views/RepositoryView*`, `Views/RefsSidebar*`, `Views/RepositoryToolbar*`,
`Views/CommitDetailsPanel*`, `Views/StagingPanel*`, `Dialogs/BranchDialog`, `TagDialog`, `PushDialog`, `ResetDialog`, `StashDialog`,
`PullRequestDialog`, `Views/RepositoryMenus.cs`)

```csharp
public sealed class RepositoryView : UserControl
{
    public RepositoryView(string root, RepositoryRecord? record);
    public string Root { get; }
    public string Title { get; }                 // repository name
    public string? CurrentBranch { get; }        // for the nav subtitle
    public event EventHandler? TitleChanged;     // branch changed
    public Task RefreshAsync();                  // F5
    public void FocusSearch();                   // Ctrl/Cmd+F
    public void Detach();                        // stop watching (when closed)
}
```
- Layout like GitKraken: toolbar on top (repo + branch picker; Rückgängig / Wiederholen with the UndoService description as tooltip;
  Pull (split button: Abrufen (alle), Pull (Fast-Forward), Pull (Merge), Pull (Rebase)), Push, Branch, Stash, Pop; a search box that
  filters/highlights the graph; a progress line while fetch/push/pull run with Abbrechen), left the RefsSidebar (sections LOKAL, REMOTE
  (per remote), PULL REQUESTS (when HostingService.Match finds an account), TAGS, STASHES, SUBMODULE, WORKTREES – collapsible, counts,
  ahead/behind badges, filter box, context menus, double click = checkout / apply stash / open worktree), center the CommitGraphView
  (graph agent's control) with the WIP row when dirty, right a panel: CommitDetailsPanel (subject, body, author initials avatar, dates,
  sha + copy, parents as links, file list flat/tree with +/− counts; a file click shows its diff in the center via B3's DiffPane) or the
  StagingPanel for the WIP row (Unstaged / Staged lists with stage/unstage per file and "Alle stagen"/"Alle zurücknehmen", discard with
  confirm, conflict section with "Konflikt lösen …" (B3's ConflictEditorDialog) / Ours / Theirs / "Als gelöst markieren"; commit message:
  summary with a 72-character counter + description, Amend (loads the last message), "Commit" button with the count; while a merge/rebase/
  cherry-pick runs a banner "Merge läuft – Fortsetzen / Abbrechen" (Skip for rebase)).
- Splitters between the three columns (widths kept in AppSettings), the right panel collapsible.
- Context menus of a commit: Checkout, Branch hier erstellen …, Tag hier erstellen …, Cherry-Pick, Revert, In <aktueller Branch>
  mergen, <aktueller Branch> hierauf rebasen, Interaktives Rebase ab hier … (B3's InteractiveRebaseDialog), Zurücksetzen auf diesen Commit
  ▸ Soft / Mixed / Hard (hard confirms), Mit Arbeitskopie vergleichen, SHA kopieren, Nachricht kopieren. Of a branch: Checkout, Pull
  (current) / Fast-Forward, Push, Umbenennen …, In <aktuell> mergen, <aktuell> hierauf rebasen, Upstream setzen ▸, Pull Request erstellen …,
  Löschen (local; remote with confirm), Name kopieren. Of a tag: Checkout, Push, Löschen (local/remote). Of a stash: Anwenden, Pop,
  Löschen, Diff anzeigen. Drag a branch label onto another row → menu: Merge X in Y / Rebase X auf Y / Y auf X zurücksetzen.
- Dialogs: BranchDialog (name with live validation, start point, checkout after), TagDialog (name, message → annotated, push now),
  PushDialog (remote, branch, set upstream, force with lease – hidden/disabled by policy, warning text), ResetDialog (Soft/Mixed/Hard
  explained), StashDialog (message, include untracked), PullRequestDialog (title, description, source → target, draft; opens the PR).
- Every action goes through GitService/UndoService/HostingService; errors (GitException/BusinessException) show in an InfoBar on the view
  with "Details" (git's stderr) – never a crash. Long actions show progress and disable the toolbar buttons that would conflict.
- Watching: GitService.RepositoryChanged + a RepositoryWatcher refresh status/refs/graph (keep the selection and scroll position).
- Log paging: first 2000 commits, CommitGraphView.NearEnd loads the next 2000.

## Owner B3 – diff, conflicts, rebase (`Controls/DiffView*`, `Views/DiffPane*`, `Views/BlameView*`, `Views/FileHistoryView*`,
`Dialogs/ConflictEditorDialog*`, `Dialogs/InteractiveRebaseDialog*`)

```csharp
public enum DiffLayout { Unified, SideBySide }
[Flags] public enum DiffActions { None = 0, Stage = 1, Unstage = 2, Discard = 4 }
public sealed class DiffView : Control                       // drawn, virtualized, monospace; several per window
{
    public FileDiff? Diff { get; set; }
    public DiffLayout Layout { get; set; }
    public DiffActions Actions { get; set; }                 // buttons on hunk headers + for the line selection
    public int TabWidth { get; set; }
    public event EventHandler<PatchSelection>? StageRequested;
    public event EventHandler<PatchSelection>? UnstageRequested;
    public event EventHandler<PatchSelection>? DiscardRequested;
}
public sealed class DiffPane : UserControl                   // header + DiffView (or BlameView / FileHistoryView)
{
    public DiffPane(string root);
    public Task ShowAsync(DiffRequest request, DiffActions actions);   // loads via GitService.DiffAsync; stage/unstage/discard via GitService
    public Task ShowBlameAsync(string path, string? sha);
    public Task ShowHistoryAsync(string path);
    public event EventHandler? Closed;                        // "Schließen" → the view shows the graph again
    public event EventHandler<string>? CommitActivated;       // a commit picked in history/blame → select it in the graph
}
public static class ConflictEditorDialog { public static Task<bool> ShowAsync(Window owner, string root, string path); }
public static class InteractiveRebaseDialog { public static Task<bool> ShowAsync(Window owner, string root, string baseSha); }
```
- DiffView: unified and side-by-side; line numbers; added/removed backgrounds from the theme (success/danger tints, light + dark);
  intra-line word highlights (longest common prefix/suffix or a small word diff); hunk headers with "Hunk stagen"/"Hunk zurücknehmen"/
  "Verwerfen"; click/drag/shift-click selects lines → "Auswahl stagen" etc.; binary and too-large files show a notice; "\ No newline";
  long lines horizontal scroll (or wrap toggle); copy selected text (Ctrl/Cmd+C).
- DiffPane header: path (old → new for renames), +/− counts, layout toggle, ignore whitespace, context lines ±, buttons Dateiverlauf /
  Blame / Im Ordner zeigen / Mit externem Programm öffnen, Schließen.
- ConflictEditorDialog: for one file – the regions side by side (Ours | Base (when diff3) | Theirs) and the result below; per region
  buttons Ours / Theirs / Beide (ours first) / Beide (theirs first); the result editable (TextBox, monospace); "Alle Ours" / "Alle Theirs";
  Speichern & als gelöst markieren (ConflictService.SaveResolvedAsync) – disabled while a region is unresolved unless edited by hand;
  Abbrechen. Binary or delete/modify conflicts: just Ours / Theirs buttons (GitService.ResolveWithAsync).
- InteractiveRebaseDialog: the plan (GitService.RebasePlanAsync) as a list, oldest at the top like git's todo (say so); per row action
  combo (Pick, Reword, Edit, Squash, Fixup, Drop) with icons, reorder by drag or ↑/↓, reword edits the message inline; Starten
  (GitService.InteractiveRebaseAsync) / Abbrechen; conflicts → the view's banner takes over.
