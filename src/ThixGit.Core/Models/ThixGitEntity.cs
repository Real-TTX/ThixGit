using System.Text.Json.Serialization;

namespace ThixGit.Core.Models;

/// <summary>Whether a row still has to go to the cloud.</summary>
public enum SyncState
{
    Synced = 0,
    Pending = 1,

    /// <summary>The cloud refused it (or the kind never goes there): it stays on this computer only.</summary>
    LocalOnly = 2,
}

/// <summary>
/// Everything ThixGit keeps of its own (repositories, profiles, accounts): one row in the store (ThixGitStore) and one item in the general sync
/// of MatCloud. The JSON of a record is what the store keeps and what the cloud gets; <see cref="SyncState"/> is local only. A secret (the
/// token of an account, a private key) never lives in a record: it stays on its computer (SecretService).
/// </summary>
public abstract record ThixGitEntity
{
    public Guid Id { get; init; } = Guid.NewGuid();

    public DateTimeOffset CreateDate { get; init; }

    /// <summary>The last change (the cloud: the last writer wins by this).</summary>
    public DateTimeOffset UpdateDate { get; init; }

    [JsonIgnore]
    public SyncState SyncState { get; init; }
}

/// <summary>
/// A repository ThixGit knows: what the person calls it, groups and marks it, where it comes from – and where it lies on each computer
/// (<see cref="Paths"/>: computer id → folder; every computer uses its own entry, a repository without one is offered "Auf diesem Computer
/// klonen"). Never the content of the repository, never a token. Synced: the same list on every computer of the account.
/// </summary>
public sealed record RepositoryRecord : ThixGitEntity
{
    public string Name { get; init; } = "";

    public string Description { get; init; } = "";

    /// <summary>A group the list can be filtered by (empty: none).</summary>
    public string Group { get; init; } = "";

    /// <summary>The colour of its tab and list entry: the index of a <see cref="DataPalette"/> colour as text (empty: none).</summary>
    public string Color { get; init; } = "";

    public bool IsFavorite { get; init; }

    /// <summary>The address of origin (empty: a repository without a remote).</summary>
    public string RemoteUrl { get; init; } = "";

    /// <summary>The branch the repository opens with and pull requests aim at (empty: what origin says).</summary>
    public string DefaultBranch { get; init; } = "";

    /// <summary>The Git identity used in this repository (null: the default profile).</summary>
    public Guid? ProfileId { get; init; }

    /// <summary>Where the working folder lies on each computer: the computer id (<see cref="AppSettings.ComputerId"/>) → the folder.</summary>
    public IReadOnlyDictionary<Guid, string> Paths { get; init; } = new Dictionary<Guid, string>();

    public DateTimeOffset? LastOpened { get; init; }

    /// <summary>
    /// The project folder (<see cref="RepositoryFolder"/>) that brought the repository (null: added by hand). The person can still edit or
    /// remove it; removing it puts it on the folder's <see cref="RepositoryFolder.Ignored"/> list, so the next scan does not bring it back.
    /// </summary>
    public Guid? FolderId { get; init; }

    /// <summary>
    /// A repository of a project folder whose folder on this computer is gone (deleted or moved, or no longer a git repository). Worked out
    /// when the record is read (RepositoryService.List/Get/FindByPath) – never stored or synced.
    /// </summary>
    [JsonIgnore]
    public bool IsMissingHere { get; init; }

    /// <summary>The folder on the given computer, or null when the repository is not there.</summary>
    public string? PathOn(Guid computerId) => Paths.TryGetValue(computerId, out var path) && path.Length > 0 ? path : null;
}

/// <summary>
/// A project folder ("Projektordner"): a folder in which repositories lie (also in subfolders, up to <see cref="ScanDepth"/> levels). ThixGit
/// scans it and keeps its repositories in the list, so they need not be added one by one. Like a repository it has a folder per computer
/// (<see cref="Paths"/>); every computer scans its own. Synced (collection "folders"). Never touches files.
/// </summary>
public sealed record RepositoryFolder : ThixGitEntity
{
    public const int DefaultScanDepth = 3;
    public const int MinScanDepth = 1;
    public const int MaxScanDepth = 8;

    /// <summary>
    /// The folder names a scan never goes into by default (build output, packages). Hidden folders (".venv", ".cache" …) need no entry: a
    /// scan never goes into them.
    /// </summary>
    public static readonly IReadOnlyList<string> DefaultExcludes =
        ["node_modules", "bin", "obj", "vendor", "target", "dist", "build", "Library"];

    public string Name { get; init; } = "";

    public string Description { get; init; } = "";

    /// <summary>Where the folder lies on each computer: the computer id (<see cref="AppSettings.ComputerId"/>) → the folder.</summary>
    public IReadOnlyDictionary<Guid, string> Paths { get; init; } = new Dictionary<Guid, string>();

    /// <summary>How many levels below the folder a repository may lie (1: only its direct subfolders; 1–8).</summary>
    public int ScanDepth { get; init; } = DefaultScanDepth;

    /// <summary>Folder names a scan does not go into (case ignored; '*' and '?' as wildcards: "build*").</summary>
    public IReadOnlyList<string> Excludes { get; init; } = DefaultExcludes;

    /// <summary>Whether the scans in the background (watcher, every 15 minutes) add new repositories (false: they only report them).</summary>
    public bool AutoAdd { get; init; } = true;

    /// <summary>The group a repository gets when the folder adds it (empty: none).</summary>
    public string Group { get; init; } = "";

    /// <summary>The profile a repository gets when the folder adds it (null: the default profile).</summary>
    public Guid? ProfileId { get; init; }

    /// <summary>
    /// What happens to a repository of the folder whose folder is gone on this computer: false – it is only marked
    /// (<see cref="RepositoryRecord.IsMissingHere"/>); true – this computer's folder goes from its record, and the record itself when no other
    /// computer has it.
    /// </summary>
    public bool RemoveMissing { get; init; }

    /// <summary>
    /// The repositories the person removed from the list ("Nicht mehr aufnehmen"): paths relative to the folder, '/' as separator. A scan
    /// skips them – on every computer.
    /// </summary>
    public IReadOnlyList<string> Ignored { get; init; } = [];

    /// <summary>The folder on the given computer, or null when it is not set there.</summary>
    public string? PathOn(Guid computerId) => Paths.TryGetValue(computerId, out var path) && path.Length > 0 ? path : null;
}

/// <summary>How commits and tags are signed.</summary>
public enum SigningFormat
{
    None = 0,
    OpenPgp = 1,
    Ssh = 2,
}

/// <summary>
/// A Git identity (user.name, user.email and how to sign). The signing key is its id / public part as git config wants it – never a private key.
/// </summary>
public sealed record GitProfile : ThixGitEntity
{
    public string DisplayName { get; init; } = "";

    public string UserName { get; init; } = "";

    public string Email { get; init; } = "";

    /// <summary>user.signingkey (empty: not signed).</summary>
    public string SigningKey { get; init; } = "";

    public SigningFormat SigningFormat { get; init; } = SigningFormat.None;

    /// <summary>The profile of every repository that does not name one.</summary>
    public bool IsDefault { get; init; }
}

/// <summary>The kind of hoster an account is at.</summary>
public enum HostingKind
{
    GitHub = 0,
    GitLab = 1,
    Gitea = 2,
    MatGit = 3,
}

/// <summary>
/// An account at a hoster (pull requests, clone lists, the answer to git's question for a password). The token is NOT in here: it lives in
/// SecretService under <see cref="SecretKey"/> on each computer; on another device the account shows "Token fehlt auf diesem Computer".
/// </summary>
public sealed record HostingAccount : ThixGitEntity
{
    public string Name { get; init; } = "";

    public HostingKind Kind { get; init; } = HostingKind.GitHub;

    /// <summary>The address of the hoster (empty for GitHub: github.com).</summary>
    public string BaseUrl { get; init; } = "";

    public string UserName { get; init; } = "";

    /// <summary>The key of its token in SecretService.</summary>
    [JsonIgnore]
    public string SecretKey => SecretKeyOf(Id);

    public static string SecretKeyOf(Guid accountId) => $"account:{accountId:D}";
}
