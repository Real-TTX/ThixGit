# CLAUDE.md

Guidance for working in this repository. Keep it in sync with the code: update it whenever architecture, interfaces or conventions change.

## What ThixGit is

A **graphical Git client** for Windows, macOS and Linux (an alternative to GitKraken Desktop and SourceTree): GitKraken's coloured **commit graph**
in SourceTree's workspace (**layout 2**, 15.12.2026): one repository open at a time, chosen in the **title bar** (like the library of the
other Thix apps); its groups in the **menu** at the left (Änderungen, Verlauf, pull requests, branches, remotes, tags, stashes, submodules,
worktrees); at the right the **toolbar** (undo, redo, fetch, pull, push, branch, merge, stash, pop, tag, folder, terminal) and **tabs** –
Verlauf (the graph with the WIP row, below it the selected commit with its files and diff), Änderungen (staged / unstaged / conflicted
files, the diff with hunk and line staging, the message, amend) and closable tabs for commits, stashes, comparisons, file history, blame and
pull requests; conflict editor, interactive rebase, clone/init, **profiles** (Git identities) and **accounts** at hosters (GitHub, GitLab,
Gitea, MatGit) with pull requests. The git engine is the **git CLI** (machine-readable output only). The full concept: `docs/CONCEPT.md`
(German) – it fixes the names, identifiers, layers and UI rules.

**ThixGit is Thix** (desktop-first, no server of its own). **MatCloud** (sibling repository `../MatCloud`, app id `git`, the **general
sync**) keeps the repository list (with a folder per computer), the profiles and the accounts the same on every computer of the account –
never the content of a repository, never a token. UI in **German and English** (MatDesign docs/LANGUAGES.md): the system decides, the
setting Sprache/Language (Einstellungen › Darstellung) overrides it at the next start; code, comments and identifiers English.
The sign-in at MatCloud starts with `https://matcloud.info` (`SyncService.DefaultServerUrl`) while no cloud was used yet; the address used before stays, also after signing out.

**Status: in development (nightly).** Setup, updates (OTA + full auto update), autostart, tray, MatCloud sync of the generic data layer, settings, About,
self test, snapshots and CI are done. Wave A (15.12.2026, docs/API.md) is merged into dev: the git engine in ThixGit.Core (GitService,
undo, conflicts, credentials, watcher, auto fetch), the commit graph (GraphLayout + the control CommitGraphView), the data services
(RepositoryService, ProfileService, AccountService) and the hosters (HostingService: GitHub, GitLab, Gitea/MatGit). Wave B (15.12.2026,
docs/UI.md) is merged too: the shell with repository tabs and the pages (B1), the repository view – graph, sidebar, details, staging,
toolbar, menus, dialogs (B2) – and diff, blame, file history, conflict editor, interactive rebase (B3). **Layout 2** (15.12.2026, the
owner's feedback after 0.1.12: picker in the title bar, the groups in the menu instead of a second column, tabs, SourceTree's overview)
replaced the repository tabs, the RefsSidebar and the right panel (merged into dev on 15.12.2026 with the fixes of a visual and a code
review: details as a share, one diff header row, the conflict preview, close the repository, the upstream state in the foot …). The
**Projektordner** (15.12.2026, the owner's "Mutter-Repos": a folder in which ThixGit finds the repositories itself) have their data layer,
scans and sync and their UI (tab Projektordner on the Repositories page, the folder's page, the picker grouped by them, notifications). Not
checked on a Mac yet. The
scaffolding comes from ThixGlide (14.12.2026).

Tray standard (decided 13.12.2026): "Anwendung ins Tray minimieren" on and the autostart on; a settings.json without the value keeps the
default (no migration).

Stack: **.NET 10**, C#. Desktop: **Avalonia 11.3** with **MatDesktop** (the desktop toolkit of MatDesign: Fluent in the colours of the tokens,
title bar, menu, tray, setup window), SQLite (Microsoft.Data.Sqlite). The app follows MatDesign's rules DESK, TRAY and SETUP.

## Identifiers

| What | Value |
| --- | --- |
| Repository | `Real-TTX/ThixGit` (public) |
| Exe / setup | `ThixGit.exe` / `ThixGitSetup.exe` (the program is its own setup) |
| macOS | `ThixGit.app`, bundle `info.schmoldt.thixgit`, `ThixGit-macOS-arm64.dmg` / `-x64.dmg` (+ `.zip` for updates) |
| Update manifest | `thixgit-update.json`; rolling releases `release-channel` (main) / `nightly-channel` (dev), versioned `v<version>` |
| Data folder | `%LOCALAPPDATA%\ThixGit` / `~/Library/Application Support/ThixGit`: `thixgit.db`, `settings.json`, `logs/`, `updates/`; `THIXGIT_DATA_DIR` |
| Policies | `HKLM\SOFTWARE\Policies\ThixGit` / macOS profile `info.schmoldt.thixgit` |
| MatCloud | app id `git` – `AppInfo.CloudAppId` (the one place; contract 1.35.0 brings `CloudApps.Git`) |
| MatLauncher | id `thixgit`, short name `git` |
| Accent | `App.Accent` = `#10B094` (the sea green of the icon; the one colour ThixGit names) |

## The data layer

- **Records** (`Models/ThixGitEntity.cs`): `ThixGitEntity` (Id, CreateDate, UpdateDate, `[JsonIgnore] SyncState`) and
  `RepositoryRecord` (Name, Description, Group, Color, IsFavorite, RemoteUrl, DefaultBranch, ProfileId, **Paths**: computer id → folder,
  LastOpened, `FolderId` – the project folder that brought it –, `[JsonIgnore] IsMissingHere` – worked out when read; `PathOn(computerId)`),
  `RepositoryFolder` (the **Projektordner**: Name, Description, Paths per computer, ScanDepth 1–8 (3), Excludes (folder-name patterns,
  `DefaultExcludes`), AutoAdd, Group, ProfileId, RemoveMissing, Ignored – relative paths "Nicht mehr aufnehmen"), `GitProfile` (DisplayName, UserName, Email, SigningKey, `SigningFormat` None/OpenPgp/Ssh, IsDefault),
  `HostingAccount` (Name, `HostingKind` GitHub/GitLab/Gitea/MatGit, BaseUrl, UserName; `SecretKey` = `account:<id>` – **the token is never a
  field**, it lives in `SecretService`).
- **Store** (`Infrastructure/ThixGitStore`, internal, SQLite `thixgit.db`): one table per `EntityKind` (Repository, Profile, Account, Folder),
  the row keeps the record JSON (camelCase, enums as text); `Load<T>`, `Find<T>`, `Save`, `Delete` (tombstone), `Pending`, `SetSynced`, … Only
  the business layer uses it. `EntityKinds`: table, collection (`repositories`, `profiles`, `accounts`, `folders`), type, sync order (profiles,
  accounts, folders, repositories). A new kind's table is created at the next open (`CREATE TABLE IF NOT EXISTS`). The general sync takes any
  collection matching `SyncContract.IsValidCollection` – a new collection needs no contract change.
- **Sync** (`Business/SyncService`, `ThixGitSyncItems`): MatCloud's general sync, app `git`; sign-in in the browser (code) or with a password,
  the hand-over of MatLauncher (`ConnectFromLauncherAsync`), one loop pull → push → long
  poll; the last writer wins by UpdatedAt, deletes as tombstones. `DataEvents.Changed` tells the pages. `DisableCloud` is read live: every
  loop round (and before pull and push) – set while ThixGit runs, the loop stops ("Durch Richtlinie deaktiviert") and nothing more goes up.
  An account from the cloud needs a defined kind and a valid http(s) address (kept normalized), else it is not taken; an account deleted
  elsewhere takes its token here with it (`SecretService.Forget`).
- **Settings** (`SettingsService`, `AppSettings`): ComputerId (the key of `Paths`), theme, updates, MinimizeToTray, `GitPath` (empty =
  find git), `AutoFetchMinutes` (10, 0 = off, at most 1440), `CloneFolder` (empty = `<home>/Git`, else a full path), window, the open
  repository (`CurrentRepository`; a settings.json of 0.1 with `OpenRepositories` / `LastSelectedRepository` is migrated once in
  `SettingsStore.Migrate` – the tab shown last, else the first – and the old fields are never written again), the sizes of a repository
  view (`HistoryDetailsShare` – the share of the tab Verlauf the commit details take, 0.4, 0.2…0.75 –, `CommitFilesWidth`,
  `ChangesFilesWidth`), `PushAfterCommit`, the folded menu groups per repository (`CollapsedNavGroups`: root → keys like `Tags`,
  `remote:origin`; a removed record takes its entry along, beyond `RepositoryService.MaxRememberedNavGroups` only the list's repositories
  keep theirs) – all `Remember`, no configuration lock –, protected secrets, cloud. `SecretService` (internal): `Save/Read/Has/Forget(key)` – DPAPI in settings.json on Windows, Keychain on macOS
  (`MacKeychain`: SecItemAdd/Update/CopyMatching/Delete through P/Invoke from the ThixGit process – never `/usr/bin/security` with the secret
  on its command line, and the item's access list trusts ThixGit; a token an older version stored via `security` asks macOS once).
  Every change is one read-modify-write under SettingsStore's lock (`Update`, `Remember`, `UpdateCloud` get the latest settings – the sync
  loop writes the cloud part from another thread); a change that changes nothing writes no file and raises no `Changed`.
- **Policies** (`AccessPolicy`): `LockConfiguration`, `DisableCloud`, `DisableUpdates`, `DisableNetwork`, `DisableForcePush` (switches) and
  `ProtectedBranches` (Windows REG_MULTI_SZ or a `;`-separated REG_SZ, macOS profile array or string; a trailing `*` matches the rest).
  `Ensure…Allowed` throw `BusinessException`; checked **in the business layer**, the UI hides in addition.

## Build / run / test

- `dotnet build ThixGit.slnx` – expected: 0 warnings, 0 errors. On Windows the projects target `net10.0-windows10.0.19041.0`, elsewhere
  `net10.0` (`DesktopTargetFramework` in `Directory.Build.props`).
- `dotnet test tests/ThixGit.Tests` – never the real settings, Keychain, registry, browser or network: `TestData` gives every test its own data
  folder, a token store in memory and no policies. `CoreTests` (store round trip with the folders per computer, kinds, the token in the
  secrets not in the record, settings, policies and protected branches), `SyncTests` (two computers against `FakeCloud`: repositories,
  profiles and accounts shared, the folder per computer, the token stays – and is not used for an address changed elsewhere, goes with a
  delete; invalid accounts refused; JSON items, the newer change wins, tombstones; browser sign-in, MatLauncher hand-over, DisableCloud at
  sign-in and while the loop runs; `CoreTests` also the migration of 0.1's repository tabs), `UiTests` (tray option, settings tabs, every page light/dark with the keys, the whole
  snapshot, word mark, version, tray menu, colours only from the theme, the copies), `PagesUiTests` (one repository open at a time: the title bar's
  picker – Ctrl/Cmd+O, Escape, choose, search with many, clone one that is not here –, Ctrl+Tab back without a reload, three views kept
  alive and the oldest detached, back at the next start, the menu's current item across pages; auto-fetch watch, the repository list, a real clone from a file:// origin, clone/init/credential dialogs, repository/profile/account
  forms, settings Git and Darstellung, "Git einrichten", tray items, a token removed through "Verbindung testen", a renamed repository in the title bar,
  the texts of "Alle abrufen"), `RepositoryViewTests` (load with the diff of the first file below the graph, WIP and
  staging, amend, discard asks, menus and dialogs, reset + undo/redo, merge conflict banner, git errors with Details, the menu's groups –
  counts, ↑/↓, current branch, filter from 16 entries, folding remembered, context menu, click → Verlauf, double click → checkout, a stash
  tab –, search, watcher, paging with 2150 commits, drag-and-drop merge, force-push policy, pull requests via FakeHoster with their tab,
  two views side by side, the remembered splitters), `RepositoryViewFlowTests` (one
  queue for the writes – two stages at once, a double commit, text typed meanwhile, the auto fetch kept out –, one read per action, a refresh
  without moved refs keeps the history, the next page and a refresh at the same time, a page after the history moved, an open diff follows
  the repository and clears, details that fail to load, a comparison and a double-clicked commit as tabs (Ctrl/Cmd+W back), the menu key, a changed record, "Alle
  Änderungen verwerfen (auch gestagte)"), `DiffUiTests` (line/hunk
  selection → PatchSelection, side by side, word marks, stage/unstage/discard through the DiffPane with real git, ignore whitespace,
  blame, history and a late history load, conflict editor and its question before discarding, interactive rebase), `SeamUiTests` (settings reach open views and new diffs, a worktree opens as the repository,
  the snapshot sample builds without the network), `LayoutUiTests` (the tab strip: open, same key, × / middle click / Ctrl/Cmd+W, Ctrl+PageUp/
  PageDown, at most eight, two strips; Änderungen: a file's diff beside the lists, a hunk staged, commit with "Sofort pushen", the clean
  state; Merge …, Tag …, Im Ordner, Terminal; the WIP row → Änderungen; the folded menu and the icon-only toolbar; review fixes: a jump to
  a commit from a tab shows Verlauf, Ctrl/Cmd+W gives the graph the keyboard, stash tabs follow the stashes, Abrufen off without a remote,
  the folded "Änderungen" without its number, empty groups hidden, a filter keeps the cursor during a refresh, a conflicted file's blocks
  and "Ihre Seite nehmen", closing the open repository from the picker and with Ctrl/Cmd+Shift+W). Avalonia tests must not block on git on the UI thread (TestRepo's helpers wait
  synchronously): they build repositories through `Task.Run` / a helper that clears the synchronization context. `PlatformTests` (setup,
  autostart, updates), `UpdateChannelTests`. The git engine runs real git in temp folders (`TestRepo`: isolated config, fixed names and dates, file:// origins –
  never the network): `GitEngine*Tests`, `UndoTests` (every undo kind, redo, reasons, 20 entries, protected branches), `ConflictTests`
  (diff3/merge style, CRLF, no newline at the end, BOM, a real merge), `CredentialTests` (prompts, helper requests, accounts by exact
  scheme/host/port, prompts never answered from an account, pipe, askpass and helper clients, and `git credential fill` asking the built
  `ThixGit.exe` – also with a crafted `%2F@` URL), `WatcherTests`, `AutoFetchTests`. The graph: `GraphLayoutTests` (linear, merges,
  octopus, roots, criss-cross, lanes reused, stable colours, paging, missing parents, WIP row, 100k commits < 2 s – every case checks that
  the rows join up), `GraphViewTests` (light/dark, two views side by side, keyboard, NearEnd, chips, pointer, drag, column resize, 100k rows).
  The data: `RepositoryServiceTests`, `ProfileServiceTests`, `AccountServiceTests`, `HostingTests` (25 remote URLs, GitHub/GitLab/Gitea
  against `FakeHoster` – a HttpMessageHandler with canned JSON that records every request –, errors, no token in URL, log or record),
  `RepositoryFolderTests` (project folders with real git: nested layouts and the depth, excludes and hidden folders, a repository inside a
  repository, a worktree, a submodule, a junction/symlink loop, adopting by origin, the ignored list, missing + RemoveMissing + a vanished
  folder, deleting with/without repositories, the form's fields, the lock and the background's NotAdded, AutoAdd off, the watcher's filter and
  events, Start/Stop; review fixes: known repositories join, folded menu groups forgotten, Ignored kept by Update + Unignore, unique names,
  scanFollows – no background scan racing the form's –, Stop cancels the person's scan, a folder removed during its scan; final review: the
  join saves the record as it is now (a removed one stays removed), a folder removed mid-scan joins nothing, a folder that is itself a
  repository, a link inside named by its real folder (Nicht mehr aufnehmen holds; one leading out = an error), a repository renamed with
  RemoveMissing keeps its record – also with AutoAdd off in the background –, `UpdateChanges` writes only what changed and saves past a
  profile deleted elsewhere), `FolderUiTests`
  (the tabs Repositories | Projektordner, a folder added through its page and scanned with progress
  and result, the form's errors at their fields and tabs, depth / excludes / switches saved, a folder of another computer asking for this
  computer's folder, removing a folder with / without its repositories, "Nicht mehr aufnehmen" from the list and "Wieder aufnehmen", what a
  background scan found but did not add waiting on the folder's page, the list's filter / sort / folder column, the picker's sections and
  search, the notification texts, `FolderScanNotifier` – told once, nothing under the lock or while shown –, a scan that ends after the page
  moved to another folder, the page following background scans without touching its fields, the list and page listening only while shown,
  the picker's actions leading to the tab Repositories, the lock on the page and in the picker (tips shown on disabled buttons), "heute,
  12:32"; final review: the page writes only what the person changed and Speichern waits for its scan, shown again it takes the latest
  scan and a notification for it keeps what was typed), `SyncTests` also with the services on two computers (and a project folder with each computer's own folder: the second
  computer's scan adopts the same records by origin), `LanguageTests` (the whole snapshot drawn in English: no window shows a German word – the
sample's commits, files, branches, stashes, pull requests and record names count as data, collected from the sample –; the setting row in English).
`THIXGIT_SCREENSHOTS=<folder>` keeps screenshots. The whole suite (386 tests) takes ~16 minutes
  on Windows (real git; the snapshot test alone ~3).
- **UI tests** (`[AvaloniaFact]`) run on the UI thread, so the app goes on only when the test lets it: through `Settle`, `WaitUntil` and `RunFor`
  of `UiLoop` (`using static ThixGit.Tests.UiLoop;`), never through a pump of their own. `Dispatcher.RunJobs` looks at the timers only after a
  job it ran: in a window at rest no `DispatcherTimer` fired. `TestData` begins and ends every test: it waits until the app of the UI test before
  is gone, and closes the windows a test left (`UiTestApp`; `UiTestAppTests` holds both). Every step that runs tests has `timeout-minutes` and
  `--blame-hang-timeout` (`WorkflowTests`): a test that hangs is named and ends the job.
- **Snapshots:** `dotnet run --project src/ThixGit -- --snapshot docs/images [--language en]` (German without it) draws every window headless (light, dark, 1x, ~3 minutes,
  120 files) from ONE sample, `SampleRepositories` (real git repositories with fixed authors and dates in the snapshot's data folder:
  atlas-web, begruesser, konflikt in the Projektordner "Source" (shown as C:\Users\Anna\Source, archiv/prototyp on its ignored list),
  dotfiles in C:\Users\Anna\Git, shop-api in "Kunden" (AutoAdd off, found in the background, not added); the list, profiles and accounts
  that point at them; a made-up GitHub answering atlas-web's pull
  requests – never the network): `setup-*`; the main window `main-repositories` (the open one marked "Geöffnet" and selected),
  `main-no-repository` (none open), **`main-repository`** (the hero: atlas-web at 1600×960 –
  tab Verlauf with a commit and its first file's diff below the graph, the menu with pull requests, branches, remotes, tags),
  `main-repository-changes` (tab Änderungen: staged / unstaged, a file's diff, a message; `main-repository-wip` is the same picture under
  the name MatLauncher's catalog points at), `main-repository-tabs` (a pull request, a file's history and a commit as tabs; then
  `main-repository-pull` and `main-repository-history` with those tabs shown), `main-repository-clean` (dotfiles: "Keine Änderungen"),
  `main-repository-picker` (the title bar's picker open: Favoriten, the Projektordner "Source", Ohne Projektordner), `main-repository-search`
  (the picker with its search box), `main-folders` (the tab Projektordner: Source scanned, Kunden with a repository found but not added),
  `main-folder-{general,scan,repositories}` (the page of Source; Repositories with its scan's result and one on "Nicht mehr aufnehmen"),
  `main-repository-{general,remote,profile}`, `main-{profiles,profile-form,profile-signing,accounts,account-github,account-github-access,
  account-gitea}`, `main-{settings,git,appearance,cloud,cloud-code,updates,advanced,about,git-setup}`, `main-folded` (atlas-web with the menu
  as a rail); `dialog-{clone,clone-account,
  init,credential,confirm}`, `toast`, `graph-demo` (the graph alone); `Snapshot.RepositoryView.cs`: `repo-merge-conflict` (Änderungen with the banner and the conflicted file's blocks in the `ConflictPreview`),
  `dialog-{branch,tag,push,reset,stash,merge,pull-request}`; `Snapshot.Diff.cs`: `diff-{unified,split,binary}`, `blame`, `file-history`,
  `conflict-editor`, `interactive-rebase`; `tray-icon-{windows,macos}`. The order matters: the repository view part ends with a merge
  conflict in atlas-web, so it runs after the main window. A new page: add it to `Snapshot*.cs` (its data to `SampleRepositories`) – and
  look at the pictures. docs/images holds a copy of the whole set (README shows some).
- `ThixGit.exe --self-test <report>` checks the published (trimmed) program: JSON (settings, update manifest, contract), the SQLite store with
  its sync items, install options, token store, COM shortcut, git (when installed), the askpass round trip (the exe started as git's askpass),
  the store with all four kinds (repositories, profiles, accounts, project folders), every window: the pages, settings tabs, shell dialogs,
  a Projektordner over a temporary folder with two repositories (scanned, its tab, its page, the list filtered to it, the picker grouped)
  and – with git – a small repository with a stopped merge as the open repository (the
  menu's branches, Verlauf with the diff below the graph, blame, file history and a commit as tabs closed again, the picker, the folded menu,
  Änderungen with the banner and the conflicted file's blocks) and every dialog of the repository view (Branch, Umbenennen, Tag, Push, Reset,
  Stash, Merge, Pull Request, interactive rebase, conflict editor). CI runs it.

## The git engine (git CLI)

- **No libgit2**: everything runs the git program with machine-readable output (`status --porcelain=v2 -z`, `log -z` with `%x1f` fields,
  `for-each-ref`, `--raw`/`--numstat -z`, `blame --porcelain`, `worktree list --porcelain` …). `GitService` (static, docs/API.md §2) is split
  into `GitService.cs` (installation, reading), `.WorkingTree` (staging, partial patches, commits), `.History` (branches, tags, merge, rebase,
  cherry-pick, revert, reset, conflicts), `.Remotes` (fetch, pull, push, remotes, clone, init, stashes, submodules, worktrees, identity),
  `.Validation` (branch names via `git check-ref-format --branch`, remote URLs). Every write validates (BusinessException with the field),
  checks AccessPolicy (DisableNetwork also for add/edit/remove remote and submodule update; DisableForcePush; protected branches: no force
  push, no delete, no reset of any mode that would drop the upstream's commit), records an `UndoAction` and raises `RepositoryChanged`.
  Conflicts are results (`GitOperationResult.HasConflicts`), not exceptions; a failure while an operation stays in progress (e.g. an empty
  cherry-pick) is `Success=false, HasConflicts=false`.
- **Details that matter** (review 15.12.2026, `GitEngineEdgeCaseTests`): `DiscardAsync` throws EVERY change of the paths away (staged ones
  with `restore --source=HEAD --staged --worktree`: a staged new file leaves index and folder, a staged rename brings the old path back;
  no commit yet → `rm -f`), `DiscardWorkingTreeAsync` only the unstaged part; `UnstageAsync` takes a staged rename's old path out too.
  Force push = `--force-with-lease=refs/heads/<target> --force-if-includes` (commits the auto fetch brought but nobody integrated are not
  overwritten). `StashApplyAsync`/`StashDropAsync` with a `StashInfo` refuse when stash@{n} is no longer that sha (the menus and the
  repository menu pass it; only the toolbar's Pop takes stash@{0} as it is); `StashAsync` refuses (no undo entry) when git saved nothing (only a dirty submodule). `PullAsync` = `fetch <remote>`
  (cancellable) + `merge`/`merge --ff-only`/`rebase` of the upstream WITHOUT the token, its progress `GitProgress.CanCancel = false`.
  Partial patches (stage / unstage / discard of a selection) check first that the index still holds the blob of the diff's `index` line –
  a diff shown before "Alle stagen" would otherwise take back what was just staged ("Die Auswahl passt nicht mehr …"). `FetchAsync` raises
  `RepositoryChanged` only when a ref moved (`for-each-ref` before and after, also after a failure); in the background (the auto fetch)
  with `-c gc.auto=0 -c maintenance.auto=false` – no gc taking ref locks while the person commits.
  Clone/Init/AddWorktree: `~` = home, else a full path (`FullFolderPath`, "Bitte einen vollständigen Ordnerpfad angeben."). The git-dir
  cache compares paths case-sensitively.
- **GitCli** (Infrastructure): arguments one by one (ArgumentList), UTF-8, `LC_ALL=C` (English messages so `GitErrors` can recognise them →
  `GitException` with a German message, git's stderr as Details and `GitFailure`), `GIT_TERMINAL_PROMPT=0`, no pager/colours/quoted paths,
  reads with `GIT_OPTIONAL_LOCKS=0` and a 2-minute timeout. Cancelling (or a timeout): macOS/Linux send SIGTERM first (git removes its own
  lock files, 3 s), then the process tree is killed (Windows: at once – a GUI cannot interrupt a console program cleanly); after a cancelled
  WRITE the lock files newer than the call (`*.lock` in the git dir and common dir, `refs/**.lock`) are deleted – one another git still
  holds open stays. Under DisableNetwork (`GitCli.NetworkDisabled` → AccessPolicy) every call gets `GIT_NO_LAZY_FETCH=1`,
  `GIT_LFS_SKIP_SMUDGE=1` (LFS uses what is here, missing objects stay pointers), `-c protocol.allow=never -c protocol.file.allow=always` and
  no askpass – git itself opens no connection. macOS: git's children get PATH = folder of git, /opt/homebrew/bin, /opt/homebrew/sbin,
  /usr/local/bin, then the inherited one (`MacChildPath`; a Finder start has launchd's PATH – gpg, git-lfs, credential helpers). Every call
  is logged with its duration – never stdin (messages, patches), never `user:pass@` (`GitCli.StripCredentials`).
- **GitLocator**: `AppSettings.GitPath` → PATH (split with the separator of the platform asked about) → the usual places (Git for Windows,
  ThixGit's MinGit in `<data>/git`; macOS `/usr/bin/git` only with the Xcode command line tools – only "installed" is remembered, so "Erneut
  suchen" after `xcode-select --install` finds it –, Homebrew, /usr/local); older than `MinimumVersion` counts as missing
  (`GitService.MissingGitReason`). `GitService.InstallGitAsync`: Windows downloads MinGit from the git-for-windows release
  (`MinGitInstaller`, hash checked), macOS runs `xcode-select --install`, Linux the package manager of the system through `pkexec`
  (`LinuxPackages`: apt-get, dnf, zypper, pacman by /etc/os-release; an unknown one: the page only says what to do); all refused under DisableNetwork.
  `THIXGIT_LIVE_INSTALL=1` lets a test really install it (a Linux without git).
- **Paths**: `GitParsers.NormalizePath` / `SamePath` are the one way to key and compare folders: full, no trailing separator, and on
  macOS/Linux every symbolic link resolved like git does (`RealPath`, realpath(3) of the deepest existing folder + the missing rest) –
  `/var/folders/…` (`$TMPDIR`), `/tmp` and linked code folders are `/private/…` / the target in git's output. RepositoryService, the main window
  (`MainWindow.NormalizeRoot`), `RepositoryView.SamePath`, UndoService and AutoFetchService go through it. Windows keeps paths as named.
  Tests compare folders with it too (never `Path.GetFullPath` against git's output).
- **Diffs**: `GitDiffParser` (CRLF kept apart in `DiffLine.HasCarriageReturn`, `FileDiff.TextEncoding` utf-8/latin1, > 5 MB or > 20 000
  lines = `IsTooLarge`; with Latin-1 content the header paths are read as UTF-8 again); partial staging builds a patch with
  `GitPatchBuilder` (forward for stage, reverse for unstage/discard) and runs `git apply --recount`. "\ No newline at end of file" stays only
  where its line is still the last of its side (else: stage → `-line \ +line`, discard → the removal keeps its newline or goes with git's
  partner line); a partial selection of a renamed/copied file is a change of the new path (only the whole file keeps the rename header).
- **Interactive rebase** (`InteractiveRebase`): ThixGit writes git's todo into a plan file; `GIT_SEQUENCE_EDITOR` = `'<ThixGit.exe>'
  --sequence-editor '<plan>'` (the mode `Program.Main` handles first, no UI) – in tests `cp '<plan>'`, replaceable via
  `SequenceEditorOverride`. Reword / squash with a message of its own = `exec '<git>' rev-parse HEAD > '<file>.head'` before the group,
  `pick` …, then `exec read before < '<file>.head'; test "$('<git>' rev-parse HEAD)" = "$before" || '<git>' commit --amend --only
  --allow-empty -F '<file>'` (no amend when the pick was skipped – the commit before keeps its message); the message files stay in
  `<data>/temp/rebase/<id>` while a conflict holds the rebase (older than 7 days are cleaned up). A stop at an `edit` step is Success without conflicts; `StatusAsync` then shows RebaseInteractive "n/m" (a plain rebase is told apart by
  `rebase-merge/drop_redundant_commits`).
- **What UndoService gets** (`UndoAction` fields): Checkout – RefName = the branch now checked out (null detached), RefSha = new HEAD,
  OtherName = a tracking branch the checkout created; CreateBranch – RefName, RefSha; DeleteBranch – RefName, RefSha, OtherName = upstream;
  RenameBranch – RefName = new, OtherName = old; CreateTag/DeleteTag – RefSha (the tag object of an annotated tag) + TagMessage; Reset –
  OtherName = mode; Merge/Rebase – OtherName = the source (also `CreateCommitAsync` while a merge is in progress: the commit that finishes it
  is a Merge, undone with `reset --keep`, never a soft reset that would lose the second parent); CherryPick/Revert – RefSha = the commit;
  Stash – RefName `stash@{0}`, RefSha (only when refs/stash moved). `ContinueAsync` records nothing.
- The self test runs init, commit, status, log, diff, partial staging and an interactive rebase through the exe's `--sequence-editor` mode.

## The commit graph

- **GraphLayout** (`ThixGit.Core/Graph`, pure, deterministic, O(n · lanes)): commits in `git log --topo-order` order (paging allowed) →
  one `GraphRow` per commit (node lane, colour, lines Top/Center/Bottom, width). Each row takes the lanes waiting for its sha; the first
  parent stays straight in the node lane; further parents bend into a lane already waiting for them or a free lane right of the node; free
  lanes close up at the bottom of every row (lanes to the right move left in one smooth line); colours cycle through 8 slots
  (`PaletteSize`) and stay with a lane, the first-parent chain of the first commit keeps colour 0; where lanes meet, the lane that started
  first gets the node. Missing parents run to the bottom (`HasMissingParent`). `Build(commits, workInProgressHead)` adds the WIP row
  (`WorkInProgressSha` = `"//WIP"`) as row 0 with its own dashed lane down to HEAD (`GraphLine.IsDashed`, `GraphRow.HeadSha`) without
  changing the commits' colours – prefer it to `WorkInProgressRow(rows, head)`. `GraphCommits.From(commits)` converts `CommitInfo`s.
- **CommitGraphView** (`src/ThixGit/Controls/CommitGraphView{,.Render,.Input}.cs`, helpers in `Controls/Graph/`: GraphPainter, GraphChips,
  GraphColumnLayout, GraphText – German relative/absolute dates, initials –, GraphSampleData): one Avalonia `Control`, all state per
  instance; draws only the visible rows with its own ScrollBar (no huge coordinates at 100k rows); header with resizable columns, right
  click on the header shows/hides columns (`GraphColumns`, `ColumnsChanged`); chips for refs (local filled, remote outlined with a cloud,
  tag icon, current bold with a check, a local branch with its upstream on the same commit merged, "+n" when shortened); drag a branch chip
  onto a row → `RefDropped`; colours only from `Mat.*` and `DataColors`. `ContextRequested` is `new` (Control has a routed event of that
  name). `CommitGraphView.UseAbsoluteDates` (static) is the settings hook.

## Data, sync and hosting services

- **RepositoryService / ProfileService / AccountService** (static, docs/API.md §4; inputs in `Models/Inputs.cs`): every write goes
  through the internal `DataWrites` (stamp, save as Pending, `DataEvents.Raise`, `SyncService.Kick`; a tombstone is always newer than the
  record) and checks `AccessPolicy.EnsureConfigurationEditable` – except `MarkOpened`, `RememberCurrentRepository` and
  `RememberCollapsedNavGroups`. `OpenTerminal(root)` opens a terminal in the folder (Platform `FileSystemActions.OpenTerminal`: Windows
  Terminal `wt -d` when installed, else PowerShell; macOS `open -a Terminal`). Errors carry the
  PascalCase input property as field (`AddExistingAsync`: folder errors on "path", like the engine). A repository's folder is per computer
  (`Paths[ComputerId]`); `Create/Update` check the folder with git, so use `CreateAsync/UpdateAsync` from the UI. Remote URLs with a
  password or token are refused (they would sync); `AddExistingAsync` strips `user:pass@` from origin, returns the existing record for a
  known folder and adopts a record with the same origin but no folder here. The first profile becomes the default; changing/deleting the
  default moves it to the first other profile by name; deleting a profile clears `ProfileId` in repositories and project folders. Signing keys: none → key
  emptied, text with "PRIVATE KEY" refused. Account tokens only in SecretService (`AccountInput.Token`: null = keep, "" = remove), **bound to
  the address they were typed for**: the protected value is `<Kind>|<scheme>://<host>:<port>\n<token>` (`AccountService.OriginOf`, the
  scheme's default port when none); `AccountService.Token`/`HasToken` give it only while the record still has that kind and address – an
  address or kind changed on another computer (via the sync) leaves the token unused (`IsTokenForOtherAddress`, `TestAsync`: "Die Adresse des
  Kontos hat sich geändert – bitte gib den Token auf diesem Computer neu ein."); changing the address here with the token kept moves the
  binding along; a token from before the binding is bound to the address at its first read. Folders are kept as git writes them
  (`RepositoryService.NormalizePath` = `GitParsers.NormalizePath`).
- **Sync merge of folders** (`ThixGitSyncItems.Apply`): a repository record (or a project folder) from the cloud whose entry for this computer
  is missing or different keeps this computer's folder and goes up again as Pending – only the own computer changes its own entry, so it
  converges.
- **RepositoryFolderService** (static, docs/API.md §4a; `RepositoryFolderInput`, `FolderScanResult`): the **Projektordner** – a folder in which
  repositories lie (the owner's idea of 15.12.2026: "Mutter-Repos", so they need not be added one by one). List/Get/Create/Update/Delete
  (Delete keeps its repositories with `FolderId` cleared, or removes them – never files), `ToInput`, `LocalPath`, `Repositories`, `FolderOf`.
  Validation at the input's fields (LocalPath full, existing, neither inside nor containing another project folder of this computer; depth
  1–8; patterns without separators; Ignored relative) and the configuration lock. `ScanAsync(folderId, progress, ct)` / `ScanAllAsync` (one
  scan at a time, `FolderWalker`): up to ScanDepth, a folder with `.git` (folder or file) is a repository and is not gone into, bare ones
  skipped, excluded names and hidden folders left out, links followed after the direct folders with a real-path set (loops end) and only
  into the project folder – under the real path git names (a link leading out = an error, `FolderWalker.LinkOutsideMessage`) –, the root
  itself never a candidate (Validate refuses a LocalPath that is a repository, `RootIsRepositoryMessage`; one from before = `Problem`),
  unreadable folders = errors; a known folder here costs no git (one without a project folder – added by hand, or its folder is gone –
  joins this one in a scan that writes: FolderId, the folder's group / profile only where its own are empty; folder and record read again
  per candidate, saved with no await in between – one removed meanwhile stays removed), the Ignored list is skipped,
  the rest goes through `RepositoryService.AddFolderAsync` (the one place of validation, origin stripping, dedup and adoption by origin –
  with RemoveMissing also of this folder's missing records (`movable`): a repository renamed/moved inside keeps its record – also in a
  scan that adds nothing new (AutoAdd off: `RepositoryService.MoveMissingAsync` takes only a movable record, the rest stays NotAdded); a
  NEW record gets FolderId, Group, ProfileId in `prepareNew`, which checks right before the save that the folder still exists and has not
  ignored the path; a folder removed during its scan gets nothing more, no join either). Names are unique (case ignored).
  `Create/Update(…, scanFollows)`: the caller scans right after, so no background scan of that write (the form); `Ignored = null` in the input
  (also `ToInput`'s) keeps the stored list, `UnignoreRepository` takes one entry off; `UpdateChanges(id, before, after, scanFollows)` (the
  form's Speichern) writes only the fields that differ between the loaded and the shown input onto the stored folder – nothing changed, no
  write; a stored ProfileId whose profile is gone (deleted elsewhere, the sync clears no references) counts as none, like the form shows it. `CandidateReachedForTests` is the tests' moment inside a scan. `Stop` also cancels the person's scans. Every record
  that leaves the list goes through `RepositoryService.DeleteRecord` (the folded menu groups go along). `LastScan(id)` keeps every folder's last result (with `ScannedAt`) in memory for the list; `FolderContaining(record)`
  / `RelativePath` tell the UI whether removing a repository is "Nicht mehr aufnehmen". Missing (folder here inside the project folder gone): marked, or with RemoveMissing this computer's folder (the record
  when no computer is left) goes; a project folder gone or not set here = `Problem`, nothing touched. `RepositoryService.Delete` of a record
  with a FolderId remembers it in Ignored; `IgnoreRepository` does it for any repository inside a project folder. `Start/Stop` (the app –
  never the tests unless they test it): a `RepositoryFolderWatcher` per folder (Infrastructure: FileSystemWatchers for folders and `.git`
  files up to the depth, nothing inside a repository, 2 s debounce), a scan of all at start and every 15 minutes, `Scanned` after every
  scan; background scans add only with AutoAdd and write nothing under LockConfiguration (`NotAdded`). The app starts it in
  `App.StartGitServices` next to the auto fetch – only when `App.IsThixGitProcess` (like the askpass pipe; never a test host or the
  snapshot) – and stops it at exit; a background scan with news is a notification (`FolderScanNotifier` + `Texts.FolderScanNotice`: "2 neue
  Repositories in Source" → `MainWindow.ShowFolderRepositories`, "… gefunden – hinzufügen?" → `MainWindow.ShowFolder` on its tab
  Repositories – each found path told once per run, nothing found is offered under LockConfiguration; none while the window shows that
  folder, `IsShowingFolder` – its page and the tab Projektordner follow the scans themselves).
- **HostingService** (`Infrastructure/Hosting`: `GitHubClient` REST v3 – api.github.com or `<base>/api/v3` –, `GitLabClient` v4,
  `GiteaClient` v1 also for MatGit; `RemoteAddress` parses https/ssh/scp forms to one `Key`): JSON read with `JsonDocument`, written with
  `Utf8JsonWriter` – no reflection, safe for the trimmer. `Match(remoteUrl)` → `HostedRepository` via `AccountService.ForHost` (port must
  match when the account names one; with several, accounts with a token first, then by name; `ssh.github.com` = github.com). Authorization:
  GitHub/GitLab `Bearer`, Gitea/MatGit `token`; tokens only in that header. Pull requests work anonymously; repositories, creating a PR and
  `AccountService.TestAsync` need a token (field "Token"). Paging stops after 10 pages. German errors (401 token refused, 403, rate limit
  "ab HH:mm Uhr", 404, 400/409/422 "Der Hoster hat die Anfrage abgelehnt: …", offline, timeout). Logs: method, host, path, status, duration –
  never the token or a body. DisableNetwork → no request at all.

## The git engine extras (undo, conflicts, credentials, watcher, auto fetch)

- **UndoService**: GitService records every write that worked (`UndoService.Record(root, UndoAction)`); per repository the last 20 in memory,
  undo + redo stacks, a new action clears redo. Undo/redo run git themselves (never GitService, so they record nothing; `Suppress()` guards
  anyway) and check first that HEAD, the branch and the refs are as left and that no local change would be lost (`WhyNotUndo`, German).
  Commit/Amend → `reset --soft`, Reset → same mode (hard/keep → `--keep`; mixed is refused when a staged file was changed again – that
  staging exists nowhere else), Merge/Rebase/Cherry-Pick/Revert → `reset --keep`, Stash → `stash pop --index`, branches/tags recreated with
  `update-ref` (annotated tags keep their tag object). Protected branches apply. A history version counts the records: an action recorded
  while an undo/redo runs (another flow) makes the entry that ran drop instead of landing on redo above the newer action.
- **ConflictService**: markers line by line with exactly the marker size – 7, or the path's `conflict-marker-size` attribute (`LoadAsync`
  asks `git check-attr`, `ConflictFile.MarkerSize`, Compose writes it back); `HasConflictMarkers` finds regions of any size ≥ 7
  (`ConflictFile.EndsWithLineEnding`, `ConflictRegion.BaseLabel`);
  Load/Save keep a UTF-8 BOM and Latin-1 files; Save = write + `GitService.MarkResolvedAsync`.
- **Credentials (credential helper + askpass)** – decided 15.12.2026, hardened the same day (review): **which token goes where is decided
  only from git's credential protocol, never from prompt text.** Every git call gets (`CredentialService.AskpassVariables` via
  `GitCli.AskpassEnvironment`):
  - ThixGit as git's **last credential helper**: `GIT_CONFIG_COUNT`/`GIT_CONFIG_KEY_n`/`GIT_CONFIG_VALUE_n` (appended to entries ThixGit's own
    environment passes on) = `credential.helper=!'<ThixGit.exe>' --credential-helper` (git 2.31+; the person's own helpers – GCM,
    osxkeychain – keep coming first, as before). git runs `<exe> --credential-helper get|store|erase` with its credential protocol on stdin
    (protocol, host[:port], username – parsed by git from the URL it really connects to); `Program.Main` recognises it first
    (`AskpassPipe.IsCredentialHelperInvocation`), sends `"credential\n" + the lines` through the pipe and prints the answer
    (`username=…\npassword=…\n`) or nothing, always exit 0; store/erase are read and ignored. The app answers in
    `CredentialService.CredentialHelperAnswer` → `ParseCredentialRequest` (http/https only, host = plain name / IPv4 / [IPv6] + port, else
    nothing) → `AnswerCredential`: an account whose `OriginOf` has **exactly** this scheme (an https account never answers http and the other
    way round), host and port (the scheme's default when none – no wildcard), whose token is here and bound to that address; user name = the
    account's or `x-access-token` (GitHub) / `oauth2` (GitLab), password = the token; values with control characters are refused. In the
    background and interactively alike (the helper never shows a dialog).
  - GIT_ASKPASS = SSH_ASKPASS = **ThixGit's own executable** (no wrapper script: a `.cmd` is not reliably runnable by Git for Windows /
    Win32-OpenSSH, a script would need the exec bit and quarantine handling on macOS) for everything else: ssh passphrases, host keys, ssh
    passwords and http(s) hosts no account answered. Askpass prompts go to the dialog (`PromptRequested`) – **never to an account**: an
    old git (before credential.sanitizePrompt) prints the URL's user name decoded (`https://github.com%2F@evil.example` → "Password for
    'https://github.com/@evil.example'"), an old OpenSSH passes a server's prompt word for word. `Parse` gives a host only for a plain URL
    (no '/', '?', '#', '@', ':' in the user, no '@' in the path); else the dialog names none and cannot "Als Konto merken". In
    `CredentialService.BeginBackground()` (AsyncLocal; the auto fetch) askpass answers nothing, `GCM_INTERACTIVE=never`.
  - git older than 2.31 ignores GIT_CONFIG_COUNT: then no account answers and git asks the dialog – safe, never a token by prompt text.
  `AskpassPipe.IsInvocation`: `THIXGIT_ASKPASS_PIPE` set and the first argument not a `--…` option (`--askpass <prompt>` works too); it asks
  the running app through the pipe, prints the answer + newline (UTF-8) and ends with 0 – else prints nothing and ends with 1, so git fails at
  once. No UI, no log, ~150 ms in the trimmed build. The pipe (`Infrastructure/AskpassPipe`): random name per start, Windows named pipe with
  `CurrentUserOnly` on the server – the client checks the owner itself (`IsTrustedOwner`: this user, the token's owner, or Administrators
  for an elevated administrator – .NET's client check compares token owners, which differ for a helper git starts through its MSYS sh),
  macOS/Linux a Unix socket `$TMPDIR/thixgit-<id>` (0600, peer user checked). One end of the pipe always waits: the next one opens before
  the question that came is answered – on Unix the listening socket closes with the last end and drops the questions in its queue (two of
  git's processes asked at once, one got no answer; `Questions_at_once_all_get_an_answer_…`). One request per connection, frames = int32
  length + UTF-8 (`-1` = no answer), first line = askpass mode (`interactive`/`background`) or `credential`; hand-written for the trimmer.
  `CredentialService.Start(exe)` (App start-up, only when the process is ThixGit itself – never a test host) sets `GitCli.AskpassEnvironment`
  (+ `SSH_ASKPASS_REQUIRE=force`, `THIXGIT_ASKPASS_MODE`). Answers are never logged. The self test runs both round trips (askpass, helper).
- **RepositoryWatcher** (Infrastructure, IDisposable): FileSystemWatcher (FSEvents on macOS) on the root; in the git dir only HEAD, index,
  refs/**, packed-refs, MERGE_HEAD, rebase-*, CHERRY_PICK_HEAD, REVERT_HEAD, FETCH_HEAD, config; 300 ms debounce; a check every second lets go
  of a deleted folder and picks it up again. Work-tree paths git ignores do not count: the paths of a burst go through one `git check-ignore
  --stdin -z` (a path that is gone also as "path/"; tracked files never count as ignored; > 5000 paths or any doubt = Status), so a build in
  bin/ obj/ node_modules/ reports nothing. A folder's own "changed" event is dropped (NTFS writes it late when git reads the folder).
  `LastEventTimestamp` (read in a `Changed` handler): when the burst's last file event came – a reader that started later has seen it.
- **AutoFetchService**: `Watch/Unwatch(root)`, `Start/Stop` (App), interval `AppSettings.AutoFetchMinutes` (10, 0 = off), `IsPaused` (only
  the tray sets it), DisableNetwork → nothing; per root `fetch --all --prune` in the background (5 min at most), `NewCommitsOnUpstream(root,
  "origin/main", n)` when the upstream moved forward; a failure is logged once per root until it works again. `FetchNowAsync` runs one
  round (the timer's: not while paused), `FetchAllAsync` one round even while paused ("Alle abrufen", the pause untouched) and returns an
  `AutoFetchRound` (repositories, fetched, failed, skipped; AlreadyRunning / NetworkDisabled / WasPaused). The busy gate: `EnterBusyAsync(root)`
  (the view's write queue takes it) waits for a background fetch of that root that runs and keeps the next one away until disposed
  (`IsBusy`); a root with a merge / rebase / cherry-pick / revert in progress is skipped too.
- **The MatCloud contract** (`src/ThixGit.Core/MatCloud/`) is a COPY (currently 1.35.0; 1.35.0 registered the app id `git`): never edit it here. Copy it again with
  `node ../MatCloud/tools/contract-copy.js src/ThixGit.Core`; `UiTests.The_copy_of_the_MatCloud_contract_is_unchanged` holds it. `AppInfo.CloudAppId`
  is `CloudApps.Git`.
- **MatDesktop** (`src/ThixGit/MatDesktop/`) is a COPY from MatDesign (0.6.8): never edit it here; `UiTests.The_copy_of_MatDesktop_is_unchanged`.
  The macOS menu of the program is MatDesktop's (`DisableDefaultApplicationMenuItems = true` in `Program.BuildAvaloniaApp`, `MatAppMenu.Install`
  in `App.Initialize`): "Über ThixGit" opens About, "Einstellungen …" (⌘,) the settings, "ThixGit beenden" (⌘Q) the tray's "Beenden".
- **Icons:** built with Matthix.Apps' icon system (`tools/icon-system/render.mjs` there, `docs/ICONS.md`); see `branding/README.md`. The files in
  `src/ThixGit/Assets` are placeholders until then; `scripts/package-macos.sh` needs `branding/png/thixgit-mac-*.png`. Never write a generator here.
- `THIXGIT_DATA_DIR=<folder>` runs an own instance with its own data.
- `scripts/package-macos.sh` builds `ThixGit.app` (Dock icon, local-network usage description, ad-hoc signature), the update zip and the dmg.
  Whether the app shows in the Dock is not in Info.plist: "Anwendung ins Tray minimieren" decides at run time (`TrayBehavior`).
- **Linux** (x86-64): `scripts/package-linux.sh` builds `ThixGit-linux-x64.tar.gz` with its `install.sh` (no root, `~/.local/opt/ThixGit`;
  the app's own values in `scripts/linux-app.conf`), `scripts/smoke-linux.sh` installs and starts it on an empty desktop in the CI job
  `linux`. The three scripts and `LinuxApp.cs` are COPIES from MatLauncher (`tools/linux`; package, places and limits: its docs/LINUX.md):
  never edit them here, change them there and run `node tools/linux/copy.mjs ../ThixGit`.
- macOS cannot be run here: `docs/MACOS-CHECKS.md` lists what the owner checks on a Mac.
- Never launch Edge or Chrome on the owner's PC (Playwright: its own headless shell); never load Docker Desktop.

## The UI (wave B, docs/UI.md)

- **Shell** (`MainWindow` + `MainWindow.Repositories`, layout 2): **exactly one repository is open** (like a library in ThixPaper). The
  title bar's middle (`MatTitleBar.Center`) is the picker button – state dot (`RepositoryDotState`: Mat.Success clean, Mat.Accent changes,
  Mat.Warning a merge/rebase or an unreadable folder, Mat.TextFaint none), name, ⎇ branch, chevron; a click or Ctrl/Cmd+O lays
  `Views/RepositoryPicker` over the window (`PickerLayer`: a card right under the button, centred on it and kept inside the window
  (`PlacePicker`), with a shadow in the theme's `Mat.Overlay` colour – shows in snapshots, works headless; Escape or a click beside it
  closes): the repositories (favourites, then a section per Projektordner – its name with a folder icon –, then "Ohne Projektordner" (without
  any Projektordner: "Zuletzt geöffnet"), each by LastOpened; `Shown` is that order, `Sections` the headers; the open one ticked with its branch; one not on this computer dimmed with
  "Klonen …" in the accent; a search box from 9 repositories (`SearchThreshold`), Enter opens the first match; whether a folder is here is
  asked once per opening, never per key; the search covers the Projektordner's name), then Repository hinzufügen …, Projektordner hinzufügen …,
  Klonen …, Neues Repository …, Repositories verwalten … (they run
  RepositoriesPage's actions) and – with one open – Repository schließen (also Ctrl/Cmd+Shift+W: `CloseCurrentRepository`). The views of
  the last `KeptAlive` = 3 repositories stay alive (`_recent`, switching back does not reload; the oldest beyond is `Detach`ed – no watcher,
  no auto fetch); Ctrl+Tab = the one used before; `CloseRepository` lets go of the view and leaves none open (the list shows, not back at
  the next start). `AppSettings.CurrentRepository` (`RepositoryService.RememberCurrentRepository`) brings
  it back at the next start. "Öffnen" on a worktree / submodule (`RepositoryView.OpenRepositoryRequested`) makes it the open repository.
  RepositoriesPage marks the open one "Geöffnet" and selects it (`OpenRoot`).
  The menu is `Controls/MainNav` (MatDesktop's MatNav has no room for a scrolling part): at the top, scrolling, `RepositoryContent` = the open
  view's `RepositoryNav`; below a line the pages Repositories, Profile, Konten, Einstellungen (kept short – no second line); the foot: where
  the branch stands to its upstream (`UpstreamText`: "↑1 ↓1 zu origin/main", "Aktuell mit …", "… · kein Upstream", "Merge läuft" – never
  the number of changes, that is the menu's and the tab's; click → the repository), the cloud state, a waiting update, the version → About
  and the fold (Ctrl/Cmd+B, a rail of 68 px). While a page shows, the
  repository's part stays but nothing of it is current (`RepositoryNav.ClearCurrent`); a click in it brings the repository back
  (`SyncNav`). Keys: Ctrl/Cmd+1…3 the pages, Ctrl/Cmd+W / Ctrl+PageUp/PageDown go to the shown view's tabs (`ContentTabs.HandleKey`),
  Ctrl/Cmd+Shift+W closes the repository, Ctrl/Cmd+F the search, F5 refresh. Git missing → `GitSetupPage` instead of everything (`ApplyGitInstallation`).
  Settings the views read as static hooks (`ApplyViewSettings`): `CommitGraphView.UseAbsoluteDates`, `DiffPane.DefaultLayout` /
  `DefaultTabWidth` (a pane applies them at its next diff unless the person chose a layout in it); a change of a graph setting (remote
  branches / tags / stashes / absolute dates – not a remembered size or the cloud's revision) rebuilds the chips of every live view
  (`ApplyGraphSettings`). App wires `CredentialService.PromptRequested = CredentialDialog.AskAsync` and the notification of
  `AutoFetchService.NewCommitsOnUpstream` (a click opens the repository).
- **Pages** (`Pages/`): RepositoriesPage – tabs **Repositories | Projektordner** (`PageLayout.Tabbed` + `ListBody`; the intro follows the
  tab; tabs rather than a menu entry: a Projektordner fills the repository list, the menu stays at three pages). Repositories: filter Alle /
  Favoriten / Auf diesem Computer / "Projektordner: <name>" / "Ohne Projektordner" / "Gruppe: <name>", sort also "Nach Projektordner" (table
  groups), the Ordner column names the Projektordner under the path ("Fehlt im Projektordner" when IsMissingHere); Entfernen of a repository
  inside a Projektordner says it is not taken in again and calls `IgnoreRepository` (`RepositoryRemoval`, also the form's Entfernen;
  `ConfirmRemove` hooks). Projektordner: `FolderList` (name, folder here or "Nicht auf diesem Computer", count + missing, last scan + its
  summary `Texts.FolderScanSummary`, "Automatisch"/"Nachfragen"; Projektordner hinzufügen …, Jetzt durchsuchen (the selected, none: all –
  `FolderScanLine`: running bar, where, Abbrechen), Bearbeiten, ‹gap› Entfernen – `ConfirmDialog.AskWithOptionAsync` with "Seine Repositories
  auch aus der Liste nehmen"), `FolderForm` (Allgemein: name, folder + picker, description, group, profile – a folder synced without a path
  here shows `HereNote` and asks for it; Durchsuchen: depth 1–8, excludes as chips + Hinzufügen + Standard, AutoAdd, RemoveMissing;
  Repositories – hidden until saved –: Jetzt durchsuchen (secondary; saves first) with progress, tiles Aufgenommen / Bekannt always and
  Übernommen / Fehlen / Ausgelassen / Fehler when not 0, the folder's repositories vorhanden / fehlt / nicht auf diesem Computer, "Gefunden,
  noch nicht aufgenommen" with Aufnehmen, "Nicht mehr aufnehmen" with Wieder aufnehmen (saves, `UnignoreRepository`, scans), errors; a new
  folder is scanned right after Speichern; Speichern never writes the Ignored list and writes only the fields the person changed since the
  page loaded or saved (`_loaded` → `UpdateChanges`); Speichern / Zurück / Entfernen wait for its scan; moving to another
  folder cancels the scan and nothing of it lands there; while shown it follows `Scanned` and `DataEvents` (never its fields), shown again
  it takes a newer `LastScan`; a notification about the folder it shows only calls `ShowLatest` + `ShowRepositoriesTab` (no reload,
  `MainWindow.ShowFolder`); under the lock the section buttons are off with the lock as reason (`ToolTip.SetShowOnDisabled`, also the
  picker's); `Rows` for tests). Scans run off the UI thread (`FolderScanLine.RunAsync`); the
  list, the page and the window coalesce DataEvents to one reload per burst; the list and the page listen to the static events only while
  attached. The picker's Hinzufügen / Klonen / Neu / Verwalten show the tab Repositories (`ShowRepositoryList`) and are off under the lock. RepositoryForm (Allgemein | Remote | Profil), ProfilesPage + ProfileForm (Allgemein | Signieren),
  AccountsPage + AccountForm (Allgemein | Zugang), GitSetupPage, SettingsPage (+ `.Git`: tabs Git and Darstellung). Every list: ListToolbar
  above, DataTable + Pager, actions below left with `PageLayout.Delete()`'s gap. Per-instance test hooks (`PickFolder`, `PathDisplay`,
  `DialogOpening`, …), no static UI state.
- **RepositoryNav** (`Views/RepositoryNav`, one per view, placed by the window; built from MatNavItems with `Controls/NavEntry` – MatDesktop's
  look for hover / current / folded with a slot at the right – hidden while folded – and a dot on a folded icon): Änderungen (✎; the number
  of changed files in a pill inside the slot, a warning with conflicts or an operation), Verlauf (clock), a line, then the groups Pull
  Requests (when an account matches; problems as a note; a draft is a small ✎ icon, the title keeps the room), Branches (current first, ✓
  and bold, ↑ pills in the accent, ↓ in info's blue, quiet pills = surface + hairline, natural sort), Remotes (network; a sub group per
  remote – server –, its branches with a cloud like the graph's chips; no remote at all: one quiet line "Kein Remote eingerichtet"),
  Tags, Stashes (both hidden while empty; `Counts` still has them), Submodule, Worktrees – header items with the
  number and a chevron, folded per repository (`AppSettings.CollapsedNavGroups`, defaults Tags + Stashes), a filter box only in a group of
  more than 15 entries (a background refresh keeps its cursor), at most 400 entries drawn. Click → `ItemSelected` (the view: branch / tag / remote → Verlauf + the commit, stash →
  a tab, pull request → a tab), double click → `ItemActivated` (checkout, apply, open worktree / submodule, PR in the browser), right click →
  the context menus of `RepositoryMenus`. Folded to the rail: icons only, a group's header opens its entries as a MenuFlyout.
  `RepositoryNavData.SameAs` skips a rebuild when a refresh changed nothing.
- **RepositoryView** (`Views/RepositoryView{,.Data,.Message,.Ui}.cs`): `RepositoryToolbar` on top (Rückgängig, Wiederholen, Abrufen, Pull
  split button – the main click uses `AppSettings.PullMode` –, Push, Branch, Merge … (`MergeDialog`: branch + fast-forward/merge commit),
  Stash, Pop, Tag … (at the selected commit), Im Ordner, Terminal (`RepositoryService.OpenTerminal`); Abrufen, Pull and Push are off without
  a remote or under DisableNetwork; Pull's chevron sits against it in one frame that lights up together; at the right the search, only on
  Verlauf; below 1060 px icons only), the message, then `Tabs` (`Controls/ContentTabs` – a reusable strip: fixed and closable
  `ContentTab`s, the same key shows the open tab, × / middle click / Ctrl/Cmd+W close, Ctrl+PageUp/PageDown switch, closing goes back to
  the tab selected before and gives it the keyboard (`ContentTab.FocusTarget`: the graph, the lists), at most 8 closable – the oldest goes;
  contents stay alive): **Verlauf** (clock) = the `CommitGraphView` over the full
  width (the WIP row – a click on it shows Änderungen –, paging of 2000, search dims and highlights; a double click on a branch chip checks
  it out, on a row opens the commit as a tab) and below a splitter (`HistoryDetailsShare`, 40 % – a share of the height, so a laptop
  keeps the graph's rows) `HistoryInspector` (`CommitInspector`: the `CommitDetailsPanel` – a short header: COMMIT + the 7-character SHA +
  the parents, copy (all 40 characters, its tooltip shows them), "Als Tab" (= In neuem Tab öffnen), the subject, author · date, e-mail, the
  body; files as list or tree – at the left, width `CommitFilesWidth`, the read-only `DiffPane` of the chosen file at the right with ONE
  header row (`IsCompactHeader`: file, counts, a layout switch, "…" with Leerzeichen, Kontext, Dateiverlauf, Blame, Im Ordner, Öffnen),
  the first file chosen when a commit loads; the WIP row shows a pointer to Änderungen instead);
  **Änderungen** = `ChangesView` (SourceTree's File Status: the operation banner on top, `StagingPanel` – conflicts (a card with room inside,
  "Lösen …" always, ours / theirs / gelöst on hover), staged (as tall as its files, at most half), unstaged (the rest) with their buttons;
  the chosen row a soft accent tint (the conflicts': the surface), the folder in Mat.TextMuted – at the left, width `ChangesFilesWidth`, the
  `DiffPane` of the chosen file with hunk / line staging at the right – for a conflicted file the `ConflictPreview` instead (never git's
  combined diff: the blocks with a few lines around them, ours / base / theirs tinted apart, "Konflikt lösen …", "Unsere Seite nehmen",
  "Ihre Seite nehmen", "Als gelöst markieren"; read through `ConflictService`, again after every refresh, gone when the file is solved) –,
  the `StagingPanel.CommitArea` across the bottom: summary with the 72-character counter, description, then the actions left-aligned with
  the positive one first (CONCEPT §6): Commit, Amend, "Sofort pushen" (`AppSettings.PushAfterCommit` – the commit reads the setting, every
  open view's box follows it; never after an Amend, the message says why), the Ctrl/Cmd+Enter hint; a clean working tree shows "Keine
  Änderungen" with a check); closable tabs:
  `commit:<sha>` (circle) / `stash:<sha>` (title and tip follow the stashes after a refresh, closed when the stash is gone) /
  `compare:<from>:<to>` (a `CommitInspector` each), `history:<path>` / `blame:<path>:<sha>` (a `DiffPane` each without its own × – the
  tab's × closes it), `pull:<n>` (`PullRequestView`: details, Im Browser öffnen, auschecken, im Verlauf zeigen). A repository
  with changes (or without commits) opens on Änderungen. `SelectCommit` always shows Verlauf (a jump from a history / blame tab, a parent,
  the menu). `DiffPane` = the pane of the tab shown, `IsDiffShown` = it has a file, `CloseDiff`
  clears it (or closes a history / blame tab). Context menus and drag-and-drop live in `RepositoryMenus{,.Actions}` (per-instance hooks for
  tests; `CommitFile` for the files of an inspector); the graph's menu also opens with the menu key / Shift+F10 at the selected row.
  **One write queue per view**
  (`RepositoryActions.SerializeAsync`): every action, the dialogs that write (branch, tag, rename, stash, conflict editor, interactive rebase –
  they do not open while a write runs) and the DiffPane's partial staging run one after the other and hold `AutoFetchService.EnterBusyAsync`;
  while one runs or waits (`IsWriting`) the commit button, the banner and Rückgängig/Wiederholen are disabled; a second commit request is
  ignored and the message boxes empty as soon as git committed (only when they still hold that message). The progress line hides Abbrechen
  once the action reports `GitProgress.CanCancel = false` (Pull's merge/rebase) and a late click is ignored; letting go of the view (`Detach`)
  cancels nothing – a running push or pull ends in the background. "Änderungen verwerfen" of an unstaged row is
  `DiscardWorkingTreeAsync` (the staged part of the file stays); the WIP row's "Alle Änderungen verwerfen (auch gestagte) …" is `DiscardAsync`. **Refresh**: a change counter –
  GitService's change, an explicit `RefreshAsync`, a watcher burst – and a load that reads everything up to the count it started at: one
  read per action (a burst whose last event came before a load started, or late events of an own write, need none); the log is read again
  only when the refs or HEAD moved (`HistoryKey`), else only status/refs/…; the log and `GraphLayout.Build` run off the UI thread; one
  history loader at a time (a refresh and the next page never interleave; a page asked for after the refs moved reads the whole history with
  one page more). The working-tree / index diff of Änderungen is read again after every refresh (kept as it is when unchanged) and clears when its
  file has no such change any more. `UpdateRecord` (MainWindow.RefreshRecords) takes a renamed record: the title bar, the pull request target. The view watches the folder (`RepositoryWatcher`) and `GitService.RepositoryChanged` / `UndoService.Changed`; the splitters are
  remembered (`HistoryDetailsShare`, `CommitFilesWidth`, `ChangesFilesWidth`) and `StateChanged` tells the title bar after every read. Diffs open with
  the settings' context lines and "Leerzeichen ignorieren".
- **Diff** (`Controls/DiffView*`: one Control, unified or side by side, word marks, selection of lines / hunks → `PatchSelection`, its own
  scrolling; `Views/DiffPane` (header, layout switch, whitespace, context, Dateiverlauf, Blame – icons only below 900 px; `IsCompactHeader`
  = one row with "…"; `CanClose` false where it is a fixed part beside a file list or the content of a tab; `Clear` / `EmptyText` = the empty pane; the diff tools hide for binary / too large
  files), `BlameView`, `FileHistoryView`, `DiffPane.ErrorBar` (`GitErrorBar`: InfoBar + "Details").
- **Dialogs** (`Dialogs/`): ShellDialog (+ ShellMessage, Pickers), CloneDialog, InitDialog, CredentialDialog; RepositoryDialog base in
  BranchDialog.cs (+ RenameBranchDialog), TagDialog, PushDialog, ResetDialog, StashDialog, MergeDialog, PullRequestDialog; ConflictEditorDialog
  (`ConflictEditorWindow`: Abbrechen / Esc / the window's X ask before choices or hand edits are thrown away – a close in code does not),
  InteractiveRebaseDialog (`InteractiveRebaseWindow`); ConfirmDialog, ProblemReportDialog.
- **Errors:** BusinessException → at the field (FormErrors / `PageLayout.ShowError`) or an InfoBar; GitException → InfoBar with the German
  message and a "Details" expander (git's stderr). Long actions run async with progress and cancel where the API allows; an exception of an
  action never crashes the window.

## Map

```
src/ThixGit.Core         (no UI) models, business layer (static classes), infrastructure
  MatCloud/              COPY of MatCloud's contract 1.35.0 (CloudApps.Git, the general sync SyncContract, MatCloudClient, sign-in DTOs, CloudHandoff)
  Models/                ThixGitEntity (+ RepositoryRecord, RepositoryFolder, GitProfile, SigningFormat, HostingAccount, HostingKind, SyncState),
                         AppSettings (+ CloudSettings), Inputs (RepositoryInput, RepositoryFolderInput, ProfileInput, AccountInput), FolderScan
                         (FolderScanResult, FolderScanError, FolderScanProgress), Hosting (RemoteRepository, PullRequestInfo,
                         PullRequestInput, HostedRepository, HostingUser), DataPalette (the data colours: lanes of the graph),
                         InstallerConfig, BusinessException
  Business/              SyncService (+ ThixGitSyncItems), SettingsService, SecretService, AccessPolicy, DataEvents, AutostartService,
                         InstallService, InstallerOptions, UpdateService, MacAppBundle, GitService (+ .WorkingTree/.History/.Remotes/
                         .Validation), InteractiveRebase, UndoService, ConflictService, CredentialService, AutoFetchService,
                         RepositoryService, RepositoryFolderService (+ FolderWalker), ProfileService, AccountService, HostingService,
                         DataWrites (internal)
  Git/                   GitTypes (the engine's records, docs/API.md §1)
  Graph/                 GraphTypes (GraphCommit, GraphSpan, GraphLine, GraphRow), GraphLayout (+ GraphCommits)
  Infrastructure/        ThixGitStore (SQLite thixgit.db) + EntityKinds, SettingsStore, TokenStore (DPAPI / Keychain), CloudClient, HttpClients,
                         ProcessRunner, AppPaths, AppInfo (+ CloudAppId), AppClock, Log, ProblemReports, GitCli, GitErrors, GitLocator,
                         MinGitInstaller, LinuxPackages, GitParsers (+ RealPath), GitDiffParser, GitPatchBuilder, AskpassPipe, RepositoryWatcher,
                         RepositoryFolderWatcher, MacKeychain
    Hosting/             HostingClient (IHostingClient, HostingClients, HostingException), GitHubClient, GitLabClient, GiteaClient, RemoteAddress
  Platform/              FileSystemActions, WindowActivation, Windows/ShellLink
src/ThixGit              (Avalonia app)
  App / Program          start-up, setup mode, single instance, tray, sync, updates, MatLauncher hand-over, askpass + auto fetch start;
                         Program: the modes `--credential-helper`, askpass and `--sequence-editor` come first (no UI)
  TrayBehavior           "Anwendung ins Tray minimieren" (AppSettings.MinimizeToTray, installer.json `minimizeToTray` – on by default –,
                         `--minimize-to-tray=yes|no`, Einstellungen › Allgemein): on – the tray icon, the X hides the window, a start in the
                         background stays hidden, macOS: in the Dock only while the window is open –; off – no tray icon, closing ends ThixGit
                         (MainWindow.ExitRequested → App.ExitApplication), every start shows the window. The same option in every Thix app.
  MainWindow             MatTitleBar (logo, word mark Thix + Git, in the middle the repository picker button), MainNav: the open repository's
                         RepositoryNav, Repositories, Profile, Konten; foot: repository state, cloud state, version = About; .Repositories:
                         one open repository, three views kept alive, the picker layer; IThixGitPage.Refresh (F5); Ctrl/Cmd+1…3, +O
                         picker, +, settings, +B fold, +W / Ctrl+PageUp/PageDown the view's tabs, Ctrl+Tab the repository before,
                         Ctrl/Cmd+F; closing goes through CloseToTrayOrExit
  Pages/                 RepositoriesPage (tabs Repositories | Projektordner), RepositoryForm (+ FormResult), RepositoryRemoval, FolderList,
                         FolderForm, FolderScanLine, ProfilesPage (+ ProfileForm), AccountsPage (+ AccountForm),
                         GitSetupPage, SettingsPage (+ .Git; Allgemein | Git | Darstellung | Cloud | Updates | Erweitert), AboutPage
  Views/                 RepositoryView (+ .Data/.Message/.Ui), RepositoryToolbar, RepositoryNav (+ SidebarItem, RepositoryNavData),
                         RepositoryPicker, CommitInspector, CommitDetailsPanel (+ .Files: ChangeList), ChangesView, ConflictPreview, StagingPanel (+ .Banner:
                         OperationBanner), PullRequestView, RepositoryMenus (+ .Actions), DiffPane (+ .ErrorBar), BlameView, FileHistoryView
  Controls/              MainNav, NavEntry, ContentTabs (+ ContentTab), ListToolbar, DataTable (+ Pager), PageLayout + FormFields, ActionBar,
                         IconLabel, InfoBar, FormErrors, StatTile,
                         TilePanel, ChartPaint, DataColors, CommitGraphView (+ .Render/.Input; GraphEntry, GraphRefLabel, GraphColumn(s)),
                         DiffView (+ .Rows/.Render/.Input/.Paint/.Scroll)
    Graph/               GraphPainter, GraphChips, GraphColumnLayout, GraphText, GraphSampleData (demo history, long histories)
  Dialogs/               ShellDialog, CloneDialog, InitDialog, CredentialDialog, BranchDialog (+ RepositoryDialog, RenameBranchDialog),
                         TagDialog, PushDialog, ResetDialog, StashDialog, MergeDialog, PullRequestDialog, ConflictEditorDialog, InteractiveRebaseDialog,
                         ConfirmDialog, ProblemReportDialog
  Tray/ Setup/           TrayIcon (state, Open, recent repositories, Alle abrufen, Auto-Fetch pausieren, log folder, update, Beenden),
                         ThixGitSetup (the setup assistant on Windows)
  UiWatchdog, UpdateCoordinator, SelfTest, Snapshot (+ .RepositoryView/.Diff), SampleRepositories (the one sample of the snapshots),
  Texts (German words of model values), FolderScanNotifier (a Projektordner's news told once), Ui
tests/ThixGit.Tests      CoreTests, SyncTests, UiTests, PagesUiTests, FolderUiTests, RepositoryViewTests, RepositoryViewFlowTests, LayoutUiTests, DiffUiTests, SeamUiTests, PlatformTests,
                         UpdateChannelTests, GitEngine*Tests, UndoTests, ConflictTests, CredentialTests, WatcherTests, AutoFetchTests, GraphLayoutTests, GraphViewTests, RepositoryServiceTests,
                         RepositoryFolderTests, ProfileServiceTests, AccountServiceTests, HostingTests; TestData, TestRepo, FakeCloud = MatCloud's general sync
                         in memory, FakeHoster = a hoster API in memory
```

## Conventions

- **Texts: German and English.** Every text a person reads is a pair, German first: `T("Speichern", "Save")` / `F("{0} Dateien", "{0} files", n)`
  in `src/ThixGit` (global static using of `MatDesktop.MatLanguage`; `MatLanguage.T` in a class or method with a type parameter `T`), the same in
  `src/ThixGit.Core` (`CoreLanguage`; `CoreLanguage.T` in a generic method), `{mat:T Speichern, Save}` in AXAML (a text with a backslash – the
  policy path – is set from code). Plurals written out (`Texts.Count(n, T("Datei", "file"), T("Dateien", "files"))`). Git's words stay git's words
  in English (commit, branch, merge, rebase, stash, remote, push, pull, fetch, tag, HEAD, upstream …). `App.ApplyLanguage` (in `App.Initialize`,
  from `AppSettings.Language`; `App.LanguageForTests` first) sets the cultures of the process; `Program.Main` starts with
  `MatRestart.WaitForPrevious`; the row `MatLanguageRow` sits under Erscheinungsbild and offers "Jetzt neu starten" (`App.Restart`). **Data stays as
  it is:** everything git prints or is given (commit messages, branch / tag / remote / file names, git's arguments), the patterns `GitErrors` matches in
  git's English stderr (`LC_ALL=C` – the German or English message is chosen when the exception is made), log lines, problem reports, the .gitignore
  templates, the stored name "Standard" of an imported profile, the snapshot's sample. Dates a person reads follow the culture (`Ui.FormatTime`,
  `GraphText`; German output as before). Never change the German text of a pair without the tests (they read German: `GermanTexts` pins the words
  and the de-DE formats; `THIXGIT_TEST_SYSTEM_CULTURE=en-US` plays an English CI runner – run the tests once with it before a push). The self test
  runs in German.
- **Microsoft C# coding conventions**, file-scoped namespaces, `_camelCase` fields, human-readable names, early returns, little nesting.
- **Business layer = static classes.** UI never touches ThixGitStore, git, files or the registry; validation **and permission checks**
  (AccessPolicy) live in the business layer. Errors are `BusinessException(message, field)`; forms show them at the `MatFormField` whose
  `FormErrors.Field` is that field (`PageLayout.ShowError` also switches to its tab).
- **Never log or sync a token, a password or a private key.** Tokens live in SecretService (DPAPI / Keychain).
- **Relational rules** (SQLite): PascalCase tables/columns, key `Id` (64 bit), `CreateDate`, `CreateUserId`, `UpdateDate`, `UpdateUserId`,
  `UpdateState` (0 deleted, 1 created, 2 updated); `SyncId` is the GUID in the cloud; tombstones until the cloud has them.
- **UI rules of the owner** (concept §6):
  - CRUD entities (repositories, profiles, accounts): a **list page** and **one create/update page with delete**.
  - Above every list/table a **toolbar** with search, filter, sort (`ListToolbar`); pagination below the table (`DataTable` + Pager).
  - Actions **below** the list / form, **left-aligned**, in **one row**, positive to negative, delete with a gap (`PageLayout.Delete()`):
    Speichern, Zurück, ‹gap› Löschen.
  - Icons where they make sense (Lucide from MatDesktop). **Tabs** for the areas of one entity. Hide fields that do not apply (account kind
    GitHub: no address; signing format none: no key field).
  - Space between tiles / edges. **About from the version bottom left.** **No command palette.**
  - **Colours only from MatDesktop's theme** (`Mat.*` resources, `Themed(...)`); ThixGit gives only its accent (`App.Accent`). The lanes of the
    graph take the data palette (`DataPalette` / `DataColors`), checked light and dark. `UiTests.No_window_writes_a_colour_of_its_own` holds it.
  - Several instances of the same control on one page must work (two repository views, two diff views side by side).
  - "Apple-like": calm, airy, rounded cards, clear type (MatDesktop look `airy`).
- **Platforms:** one code base; differences behind `OperatingSystem.IsWindows()/IsMacOS()`. macOS cannot be checked from Windows: CI builds
  and tests it, the owner tries it on a Mac (docs/MACOS-CHECKS.md).
- Edit text files with the editor tools (UTF-8): Windows PowerShell 5.1 `Get-Content`/`Set-Content` double-encode umlauts.

## Versioning, branches, CI

- `Directory.Build.props` holds major/minor (0.1). CI sets `Channel`, `BuildNumber` (GitHub run number), `BuildDate`: release
  `0.1.42-20261215` (main), nightly `nightly-43-20261215` (dev), local `local-20261215` (everything else).
- Branches: `main` = release, `dev` = nightly. **Commits are authored by Matthias Schmoldt only – no co-author trailers, no other
  names, no "generated with" lines.**
- `.github/workflows/desktop.yml` (the Test steps and the macOS packaging at most 30 minutes; no `--blame-hang` – the watcher tests
  failed under it): Windows (test,
  publish win-x64 single file = `ThixGitSetup.exe`, self test), macOS (test, publish
  osx-arm64 + osx-x64, `package-macos.sh` → dmg/zip), Linux (test, publish linux-x64, `package-linux.sh` → tar.gz, `smoke-linux.sh`), publish (manifest `thixgit-update.json` with `installer`, rolling releases
  `release-channel` / `nightly-channel`, versioned release `v<version>` on main). GitHub Actions must be enabled for the repository
  (Settings › Actions › General) before the first push builds anything; `gh workflow run desktop.yml --ref dev` works before that.
