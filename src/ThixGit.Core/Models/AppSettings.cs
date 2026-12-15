namespace ThixGit.Core.Models;

public enum ThemeChoice
{
    System = 0,
    Light = 1,
    Dark = 2,
}

/// <summary>The settings of this computer (settings.json). Only <see cref="Business.SettingsService"/> writes them.</summary>
public sealed record AppSettings
{
    public ThemeChoice Theme { get; init; } = ThemeChoice.System;

    // ---- This computer ----------------------------------------------------------------------------------------------

    /// <summary>The id of this installation (the key of its folders in <see cref="RepositoryRecord.Paths"/>); made at the first start.</summary>
    public Guid ComputerId { get; init; }

    // ---- Updates --------------------------------------------------------------------------------------------------

    public bool CheckForUpdates { get; init; } = true;

    /// <summary>Full auto update: install new versions without asking (on by default, the setup offers it).</summary>
    public bool InstallUpdatesAutomatically { get; init; } = true;

    /// <summary>
    /// "Anwendung ins Tray minimieren" (installer.json, Einstellungen › Allgemein): on, the icon in the tray (macOS: the menu bar, in the Dock
    /// only while the window is open) and closing the window only hides it; off, no tray icon, closing the window ends ThixGit and a start
    /// in the background shows the window. On by default (the tray standard of 13.12.2026): the auto fetch and its notifications run in the
    /// background.
    /// </summary>
    public bool MinimizeToTray { get; init; } = true;

    // ---- Git ------------------------------------------------------------------------------------------------------

    /// <summary>The git program the person chose (Einstellungen › Git); empty = find it (PATH, the usual places, ThixGit's own MinGit).</summary>
    public string GitPath { get; init; } = "";

    /// <summary>Every how many minutes the open repositories fetch in the background (AutoFetchService); 0 = never.</summary>
    public int AutoFetchMinutes { get; init; } = 10;

    /// <summary>
    /// Where "Klonen" puts new repositories (Einstellungen › Git); empty = the default folder "Git" in the home folder
    /// (RepositoryService.CloneFolder resolves it).
    /// </summary>
    public string CloneFolder { get; init; } = "";

    /// <summary>What "Pull" does by default (the toolbar's main button): merge, rebase or fast-forward only.</summary>
    public Git.PullMode PullMode { get; init; } = Git.PullMode.Merge;

    /// <summary>Fetch removes remote branches that are gone on the remote (--prune).</summary>
    public bool PruneOnFetch { get; init; } = true;

    /// <summary>The first branch of a new repository ("Neues Repository …").</summary>
    public string DefaultBranchName { get; init; } = "main";

    // ---- Appearance (Einstellungen › Darstellung) ------------------------------------------------------------------

    /// <summary>Dates in the graph and the details as "14.12.2026, 09:14" instead of "vor 3 Std.".</summary>
    public bool UseAbsoluteDates { get; init; }

    /// <summary>The graph shows the remote branches (their chips and their commits).</summary>
    public bool GraphShowRemoteBranches { get; init; } = true;

    /// <summary>The graph shows the tags.</summary>
    public bool GraphShowTags { get; init; } = true;

    /// <summary>The graph shows the stashes.</summary>
    public bool GraphShowStashes { get; init; } = true;

    /// <summary>A diff opens side by side (else unified, one below the other).</summary>
    public bool DiffSideBySide { get; init; }

    /// <summary>Lines of context around a change in a diff.</summary>
    public int DiffContextLines { get; init; } = 3;

    /// <summary>Diffs ignore changes of white space.</summary>
    public bool DiffIgnoreWhitespace { get; init; }

    /// <summary>How many columns a tab takes in a diff.</summary>
    public int DiffTabWidth { get; init; } = 4;

    // ---- Remembered -----------------------------------------------------------------------------------------------

    /// <summary>The repositories open as tabs on this computer (their roots, in tab order); restored at the next start.</summary>
    public IReadOnlyList<string> OpenRepositories { get; init; } = [];

    /// <summary>The root of the repository tab shown last (empty: the page Repositories).</summary>
    public string LastSelectedRepository { get; init; } = "";

    /// <summary>Size of the main window (device-independent pixels).</summary>
    public double WindowWidth { get; init; } = 1280;

    public double WindowHeight { get; init; } = 840;

    /// <summary>The menu at the left of the main window is folded to its icons.</summary>
    public bool IsSidebarCollapsed { get; init; }

    /// <summary>The width of the refs sidebar (left column) of a repository view.</summary>
    public double RepositorySidebarWidth { get; init; } = 248;

    /// <summary>The width of the right panel (commit details / staging) of a repository view.</summary>
    public double RepositoryPanelWidth { get; init; } = 380;

    /// <summary>The right panel of the repository views is folded away.</summary>
    public bool IsRepositoryPanelCollapsed { get; init; }

    /// <summary>
    /// The secrets of this device (the tokens of the hosting accounts, key "account:&lt;id&gt;"), protected for this user (Windows DPAPI;
    /// macOS: the Keychain, here empty). Only SecretService writes them.
    /// </summary>
    public IReadOnlyDictionary<string, string> ProtectedSecrets { get; init; } = new Dictionary<string, string>();

    public CloudSettings Cloud { get; init; } = new();
}

/// <summary>The connection to MatCloud. The device token is stored protected (DPAPI / Keychain), not in here.</summary>
public sealed record CloudSettings
{
    /// <summary>The address of the cloud, e.g. https://cloud.example.com. Empty = not connected.</summary>
    public string ServerUrl { get; init; } = "";

    public string UserName { get; init; } = "";

    public string DisplayName { get; init; } = "";

    public string DeviceName { get; init; } = "";

    public long DeviceId { get; init; }

    /// <summary>The highest revision of the account this computer has applied.</summary>
    public long LastRevision { get; init; }

    /// <summary>The device token, protected for this user (Windows DPAPI); on macOS it lives in the Keychain.</summary>
    public string ProtectedToken { get; init; } = "";

    public bool IsConnected => ServerUrl.Length > 0 && DeviceId > 0;
}
