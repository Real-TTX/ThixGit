using ThixGit.Core.Infrastructure;
using ThixGit.Core.Infrastructure.Hosting;
using ThixGit.Core.Models;

namespace ThixGit.Core.Business;

/// <summary>
/// The repositories ThixGit knows (synced with MatCloud: the same list on every computer of the account). Each computer keeps its own folder in
/// <see cref="RepositoryRecord.Paths"/> under its <see cref="SettingsService.ComputerId"/>; a record without one is "nicht auf diesem
/// Computer" (offered to clone). Deleting a record never touches files. Writes check <see cref="AccessPolicy.EnsureConfigurationEditable"/>.
/// </summary>
public static class RepositoryService
{
    public const int MaxNameLength = 100;
    public const int MaxDescriptionLength = 2000;
    public const int MaxGroupLength = 100;

    private static readonly StringComparison PathComparison =
        OperatingSystem.IsWindows() || OperatingSystem.IsMacOS() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

    // ---- reading ---------------------------------------------------------------------------------------------------

    /// <summary>All repositories, by name (<see cref="RepositoryRecord.IsMissingHere"/> worked out).</summary>
    public static IReadOnlyList<RepositoryRecord> List()
    {
        var computer = SettingsService.ComputerId;
        return ThixGitStore.Load<RepositoryRecord>().Select(record => WithState(record, computer)).ToList();
    }

    public static RepositoryRecord? Get(Guid id) => ThixGitStore.Find<RepositoryRecord>(id) is { } record ? WithState(record, SettingsService.ComputerId) : null;

    /// <summary>The record whose folder on this computer is <paramref name="root"/> (null: none).</summary>
    public static RepositoryRecord? FindByPath(string root)
    {
        if (string.IsNullOrWhiteSpace(root))
        {
            return null;
        }

        var normalized = NormalizePath(root);
        var computer = SettingsService.ComputerId;
        var found = ThixGitStore.Load<RepositoryRecord>()
            .FirstOrDefault(record => record.PathOn(computer) is { } path && string.Equals(NormalizePath(path), normalized, PathComparison));
        return found is null ? null : WithState(found, computer);
    }

    /// <summary>
    /// A repository of a project folder whose folder on this computer is gone or no longer a git repository (only records with a
    /// <see cref="RepositoryRecord.FolderId"/> and a folder here; a record without a folder here is "nicht auf diesem Computer", not missing).
    /// </summary>
    internal static bool IsMissingOn(RepositoryRecord record, Guid computer) =>
        record.FolderId is not null && record.PathOn(computer) is { } path && !LooksLikeRepository(path);

    private static RepositoryRecord WithState(RepositoryRecord record, Guid computer) =>
        record.FolderId is null ? record : record with { IsMissingHere = IsMissingOn(record, computer) };

    /// <summary>This computer's folder of the repository (null: not on this computer).</summary>
    public static string? LocalPath(RepositoryRecord record) => record.PathOn(SettingsService.ComputerId);

    /// <summary>Whether the repository lies on this computer: its folder exists and is a git repository (working tree or bare).</summary>
    public static bool ExistsHere(RepositoryRecord record) => LocalPath(record) is { } path && LooksLikeRepository(path);

    /// <summary>The groups in use (distinct, sorted) – the filter of the list and the choices of the form.</summary>
    public static IReadOnlyList<string> Groups() => List()
        .Select(record => record.Group.Trim())
        .Where(group => group.Length > 0)
        .Distinct(StringComparer.CurrentCultureIgnoreCase)
        .Order(StringComparer.CurrentCultureIgnoreCase)
        .ToList();

    /// <summary>The form of a record (with this computer's folder).</summary>
    public static RepositoryInput ToInput(RepositoryRecord record) => new()
    {
        Name = record.Name,
        Description = record.Description,
        Group = record.Group,
        Color = record.Color,
        IsFavorite = record.IsFavorite,
        RemoteUrl = record.RemoteUrl,
        DefaultBranch = record.DefaultBranch,
        ProfileId = record.ProfileId,
        LocalPath = LocalPath(record) ?? "",
    };

    /// <summary>Where "Klonen" puts new repositories: the folder of the settings, or "Git" in the home folder.</summary>
    public static string CloneFolder()
    {
        var configured = SettingsService.Get().CloneFolder;
        return configured.Length > 0 ? configured : DefaultCloneFolder;
    }

    /// <summary>The default of <see cref="AppSettings.CloneFolder"/>: &lt;home&gt;/Git.</summary>
    public static string DefaultCloneFolder => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Git");

    // ---- writing ---------------------------------------------------------------------------------------------------

    /// <summary>Creates a record (blocking: prefer <see cref="CreateAsync"/>, the folder is checked with git).</summary>
    public static RepositoryRecord Create(RepositoryInput input) => Task.Run(() => CreateAsync(input)).GetAwaiter().GetResult();

    /// <summary>Changes a record (blocking: prefer <see cref="UpdateAsync"/>, the folder is checked with git).</summary>
    public static RepositoryRecord Update(Guid id, RepositoryInput input) => Task.Run(() => UpdateAsync(id, input)).GetAwaiter().GetResult();

    public static async Task<RepositoryRecord> CreateAsync(RepositoryInput input, CancellationToken cancellationToken = default)
    {
        AccessPolicy.EnsureConfigurationEditable();
        var valid = await ValidateAsync(input, null, cancellationToken);
        var record = Apply(new RepositoryRecord(), valid);
        Log.Info($"Repository {record.Id} created");
        return DataWrites.Save(record);
    }

    public static async Task<RepositoryRecord> UpdateAsync(Guid id, RepositoryInput input, CancellationToken cancellationToken = default)
    {
        AccessPolicy.EnsureConfigurationEditable();
        var current = Get(id) ?? throw NotFound();
        var valid = await ValidateAsync(input, id, cancellationToken);
        return DataWrites.Save(Apply(current, valid));
    }

    /// <summary>Removes the record (on every computer of the account) – never a file or folder.</summary>
    public static void Delete(Guid id)
    {
        AccessPolicy.EnsureConfigurationEditable();
        if (Get(id) is not { } record)
        {
            return;
        }

        DeleteRecord(record);
        Log.Info($"Repository {id} removed from the list");
        if (record.FolderId is not null)
        {
            RepositoryFolderService.RememberRemoved(record); // "Nicht mehr aufnehmen": the next scan of its folder leaves it out
        }
    }

    /// <summary>
    /// Adds a folder of this computer: the root git names (a subfolder is enough), name = the folder's name, RemoteUrl = origin's fetch address
    /// (without credentials), DefaultBranch = origin/HEAD or the current branch. Already in the list here: that record. A record of another
    /// computer with the same origin and no folder here gets this folder instead of a second record.
    /// </summary>
    public static async Task<RepositoryRecord> AddExistingAsync(string folder, CancellationToken cancellationToken = default)
    {
        AccessPolicy.EnsureConfigurationEditable();
        return (await AddFolderAsync(folder, null, cancellationToken)).Record;
    }

    /// <summary>
    /// <see cref="AddExistingAsync"/> without the policy check (the caller made it), telling what happened; <paramref name="prepareNew"/> fills
    /// in a NEW record right before it is saved (the project folder's group, profile and id; it may throw to save nothing) – a known or
    /// adopted record stays as it is. <paramref name="movable"/>: records whose folder on this computer is gone and that may take this folder
    /// when the origin matches (a project folder's repository renamed or moved inside it – it keeps its record).
    /// </summary>
    internal static async Task<(RepositoryRecord Record, RepositoryAddOutcome Outcome)> AddFolderAsync(
        string folder, Func<RepositoryRecord, RepositoryRecord>? prepareNew, CancellationToken cancellationToken, IReadOnlySet<Guid>? movable = null)
    {
        var info = await OpenRepositoryAsync(folder, "path", cancellationToken);
        if (FindByPath(info.Root) is { } known)
        {
            return (known, RepositoryAddOutcome.Known);
        }

        var remoteUrl = await OriginUrlAsync(info.Root, cancellationToken);
        var computer = SettingsService.ComputerId;
        if (Adopt(info.Root, remoteUrl, record =>
                record.PathOn(computer) is null || (movable?.Contains(record.Id) == true && IsMissingOn(record, computer)), movable) is { } adopted)
        {
            return (adopted, RepositoryAddOutcome.Adopted);
        }

        var name = FolderName(info.Root);
        var record = new RepositoryRecord
        {
            Name = name.Length > MaxNameLength ? name[..MaxNameLength] : name,
            RemoteUrl = remoteUrl,
            DefaultBranch = await DefaultBranchAsync(info, cancellationToken),
            Paths = WithPath(new Dictionary<Guid, string>(), computer, info.Root),
        };
        if (prepareNew is not null)
        {
            record = prepareNew(record);
        }

        Log.Info($"Repository {record.Id} added from a folder of this computer");
        return (DataWrites.Save(record), RepositoryAddOutcome.Added);
    }

    /// <summary>
    /// A folder of this computer that only one of <paramref name="movable"/> (records whose folder here is gone) may take, by its origin – a
    /// project folder's repository renamed or moved inside it while the scan adds nothing new (AutoAdd off): moving a record's folder is not
    /// adding a repository. That record with this folder, or null (no match, nothing written; no other computer's record is taken).
    /// </summary>
    internal static async Task<RepositoryRecord?> MoveMissingAsync(string folder, IReadOnlySet<Guid> movable, CancellationToken cancellationToken)
    {
        var info = await OpenRepositoryAsync(folder, "path", cancellationToken);
        if (FindByPath(info.Root) is not null)
        {
            return null;
        }

        var remoteUrl = await OriginUrlAsync(info.Root, cancellationToken);
        var computer = SettingsService.ComputerId;
        return Adopt(info.Root, remoteUrl, record => movable.Contains(record.Id) && IsMissingOn(record, computer), movable);
    }

    /// <summary>The record with the origin of <paramref name="remoteUrl"/> that <paramref name="mayTake"/> allows (a movable one first) takes <paramref name="root"/> as this computer's folder.</summary>
    private static RepositoryRecord? Adopt(string root, string remoteUrl, Func<RepositoryRecord, bool> mayTake, IReadOnlySet<Guid>? movable)
    {
        if (RemoteAddress.Parse(remoteUrl) is not { } address ||
            ThixGitStore.Load<RepositoryRecord>()
                .Where(record => mayTake(record) && RemoteAddress.Parse(record.RemoteUrl)?.Key == address.Key)
                .OrderBy(record => movable?.Contains(record.Id) == true ? 0 : 1) // the one that moved here first
                .FirstOrDefault() is not { } elsewhere)
        {
            return null;
        }

        var computer = SettingsService.ComputerId;
        var before = elsewhere.PathOn(computer);
        Log.Info(before is null ? $"Repository {elsewhere.Id} is now also on this computer" : $"Repository {elsewhere.Id} moved on this computer");
        var adopted = DataWrites.Save(elsewhere with { Paths = WithPath(elsewhere.Paths, computer, root) });
        if (before is not null)
        {
            ForgetCollapsedNavGroups(before);
        }

        return adopted;
    }

    /// <summary>Remembers that the repository was opened (sorting "zuletzt geöffnet"). Remembered by the app itself: no configuration lock.</summary>
    public static void MarkOpened(Guid id)
    {
        if (Get(id) is not { } record)
        {
            return;
        }

        DataWrites.Save(record with { LastOpened = AppClock.Stamp() });
    }

    /// <summary>
    /// Writes the identity of the repository's profile (or the default profile) into its local git config: user.name, user.email and the signing
    /// key with its format (none: the keys are removed).
    /// </summary>
    public static async Task ApplyProfileAsync(Guid repositoryId, CancellationToken cancellationToken = default)
    {
        var record = Get(repositoryId) ?? throw NotFound();
        if (LocalPath(record) is not { } root || !Directory.Exists(root))
        {
            throw new BusinessException(T("Das Repository liegt nicht auf diesem Computer.", "The repository is not on this computer."), nameof(RepositoryInput.LocalPath));
        }

        var profile = (record.ProfileId is { } profileId ? ProfileService.Get(profileId) : null) ?? ProfileService.Default()
                      ?? throw new BusinessException(T("Es gibt noch kein Profil. Bitte zuerst ein Profil anlegen.", "There is no profile yet. Please create a profile first."), nameof(RepositoryInput.ProfileId));
        var hasKey = profile.SigningFormat != SigningFormat.None && profile.SigningKey.Length > 0;
        await GitService.SetIdentityAsync(root, profile.UserName, profile.Email, hasKey ? profile.SigningKey : null,
            hasKey ? ProfileService.GitSigningFormat(profile.SigningFormat) : null, cancellationToken);
        Log.Info($"Profile {profile.Id} applied to repository {record.Id}");
    }

    /// <summary>
    /// Opens a terminal in the folder of a repository ("Terminal" of the toolbar): Windows Terminal when installed, else PowerShell; macOS
    /// Terminal.app. A folder that is gone is a BusinessException.
    /// </summary>
    public static void OpenTerminal(string root)
    {
        var folder = NormalizePath(root);
        if (!Directory.Exists(folder))
        {
            throw new BusinessException(T("Den Ordner des Repositorys gibt es nicht mehr.", "The repository's folder no longer exists."), "path");
        }

        try
        {
            Platform.FileSystemActions.OpenTerminal(folder);
        }
        catch (Exception exception) when (exception is System.ComponentModel.Win32Exception or InvalidOperationException or IOException)
        {
            Log.Warning($"No terminal for {folder}: {exception.Message}");
            throw new BusinessException(T("Das Terminal ließ sich nicht öffnen.", "The terminal could not be opened."));
        }
    }

    /// <summary>Remembers the repository open on this computer (null or blank: none). No configuration lock.</summary>
    public static void RememberCurrentRepository(string? root) =>
        SettingsService.Remember(settings => settings with { CurrentRepository = string.IsNullOrWhiteSpace(root) ? "" : NormalizePath(root.Trim()) });

    /// <summary>The folded groups of the menu for a repository (null: nothing remembered – the menu takes its defaults).</summary>
    public static IReadOnlyList<string>? CollapsedNavGroups(string root) =>
        SettingsService.Get().CollapsedNavGroups.FirstOrDefault(pair => string.Equals(pair.Key, NormalizePath(root), PathComparison)).Value;

    /// <summary>Remembers the folded groups of the menu for a repository (keys like <c>Tags</c>, <c>remote:origin</c>). No configuration lock.</summary>
    public static void RememberCollapsedNavGroups(string root, IEnumerable<string> groups)
    {
        var key = NormalizePath(root);
        var list = groups.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();
        var listed = SettingsService.Get().CollapsedNavGroups.Count >= MaxRememberedNavGroups
            ? List().Select(LocalPath).OfType<string>().Select(NormalizePath).ToList()
            : null;
        SettingsService.Remember(settings =>
        {
            var known = settings.CollapsedNavGroups.FirstOrDefault(pair => string.Equals(pair.Key, key, PathComparison));
            if (known.Value is { } before && before.SequenceEqual(list))
            {
                return settings;
            }

            var all = settings.CollapsedNavGroups.Where(pair => !string.Equals(pair.Key, key, PathComparison)).ToDictionary(pair => pair.Key, pair => pair.Value);
            if (all.Count >= MaxRememberedNavGroups && listed is not null)
            {
                // settings.json must not grow for ever: beyond the limit only the repositories of the list on this computer keep theirs
                // (worktrees and submodules opened once go)
                all = all.Where(pair => listed.Any(path => string.Equals(path, pair.Key, PathComparison))).ToDictionary(pair => pair.Key, pair => pair.Value);
            }

            all[key] = list;
            return settings with { CollapsedNavGroups = all };
        });
    }

    /// <summary>How many repositories' folded menu groups are kept before the ones not in the list go.</summary>
    public const int MaxRememberedNavGroups = 50;

    /// <summary>
    /// The one way a record leaves the list (Delete, a project folder's "Nicht mehr aufnehmen", a folder removed with its repositories, a missing
    /// one with RemoveMissing): the tombstone, and this computer's folded menu groups of it go too. The caller checked the policy.
    /// </summary>
    internal static void DeleteRecord(RepositoryRecord record)
    {
        DataWrites.Delete(record);
        if (LocalPath(record) is { } root)
        {
            ForgetCollapsedNavGroups(root);
        }
    }

    /// <summary>Forgets the folded menu groups of a folder (its record was removed from the list, or this computer's folder of it).</summary>
    internal static void ForgetCollapsedNavGroups(string root)
    {
        var key = NormalizePath(root);
        SettingsService.Remember(settings => settings.CollapsedNavGroups.Keys.Any(each => string.Equals(each, key, PathComparison))
            ? settings with { CollapsedNavGroups = settings.CollapsedNavGroups.Where(pair => !string.Equals(pair.Key, key, PathComparison)).ToDictionary(pair => pair.Key, pair => pair.Value) }
            : settings);
    }

    // ---- validation ------------------------------------------------------------------------------------------------

    private sealed record ValidInput(RepositoryInput Input, string? Root);

    private static async Task<ValidInput> ValidateAsync(RepositoryInput input, Guid? id, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(input);
        var name = input.Name.Trim();
        if (name.Length == 0)
        {
            throw new BusinessException(T("Bitte gib einen Namen ein.", "Please enter a name."), nameof(RepositoryInput.Name));
        }

        if (name.Length > MaxNameLength)
        {
            throw new BusinessException(F("Der Name ist zu lang (höchstens {0} Zeichen).", "The name is too long (at most {0} characters).", MaxNameLength), nameof(RepositoryInput.Name));
        }

        if (input.Description.Length > MaxDescriptionLength)
        {
            throw new BusinessException(F("Die Beschreibung ist zu lang (höchstens {0} Zeichen).", "The description is too long (at most {0} characters).", MaxDescriptionLength), nameof(RepositoryInput.Description));
        }

        if (input.Group.Trim().Length > MaxGroupLength)
        {
            throw new BusinessException(F("Die Gruppe ist zu lang (höchstens {0} Zeichen).", "The group is too long (at most {0} characters).", MaxGroupLength), nameof(RepositoryInput.Group));
        }

        var color = input.Color.Trim();
        if (color.Length > 0 && (!int.TryParse(color, out var index) || index < 0 || index >= DataPalette.Colors.Count))
        {
            throw new BusinessException(T("Diese Farbe gibt es nicht.", "This color does not exist."), nameof(RepositoryInput.Color));
        }

        var remoteUrl = ValidateRemoteUrl(input.RemoteUrl);
        var defaultBranch = input.DefaultBranch.Trim();
        if (defaultBranch.Length > 0 && !await IsValidBranchNameAsync(defaultBranch, cancellationToken))
        {
            throw new BusinessException(F("„{0}“ ist kein gültiger Branch-Name.", "“{0}” is not a valid branch name.", defaultBranch), nameof(RepositoryInput.DefaultBranch));
        }

        if (input.ProfileId is { } profileId && ProfileService.Get(profileId) is null)
        {
            throw new BusinessException(T("Das Profil gibt es nicht mehr.", "The profile no longer exists."), nameof(RepositoryInput.ProfileId));
        }

        string? root = null;
        if (!string.IsNullOrWhiteSpace(input.LocalPath))
        {
            root = (await OpenRepositoryAsync(input.LocalPath, nameof(RepositoryInput.LocalPath), cancellationToken)).Root;
            if (FindByPath(root) is { } other && other.Id != id)
            {
                throw new BusinessException(F("Dieser Ordner ist schon in der Liste („{0}“).", "This folder is already in the list (“{0}”).", other.Name), nameof(RepositoryInput.LocalPath));
            }
        }

        return new ValidInput(input with
        {
            Name = name,
            Group = input.Group.Trim(),
            Color = color,
            RemoteUrl = remoteUrl,
            DefaultBranch = defaultBranch,
        }, root);
    }

    /// <summary>
    /// The address of origin as it is synced: empty, or https/http, ssh, git, file, scp-like (git@host:path) or a folder path – never with a
    /// password or token in it (it would go to the cloud).
    /// </summary>
    private static string ValidateRemoteUrl(string url)
    {
        var address = (url ?? "").Trim();
        if (address.Length == 0)
        {
            return "";
        }

        if (RemoteAddress.HasCredentials(address))
        {
            throw new BusinessException(T("Die Adresse darf kein Passwort und keinen Token enthalten (der Token gehört in ein Konto).", "The address must not contain a password or a token (the token belongs in an account)."), nameof(RepositoryInput.RemoteUrl));
        }

        if (!address.Contains("://", StringComparison.Ordinal) && Path.IsPathFullyQualified(address))
        {
            return address; // a remote in a folder (also one that is not on this computer)
        }

        return GitService.ValidateRemoteUrl(address, nameof(RepositoryInput.RemoteUrl));
    }

    /// <summary>git's rule (check-ref-format --branch); without git the simple part of it.</summary>
    private static async Task<bool> IsValidBranchNameAsync(string branch, CancellationToken cancellationToken)
    {
        try
        {
            return await GitService.IsValidBranchNameAsync("", branch, cancellationToken);
        }
        catch (Git.GitException)
        {
            return !branch.Any(character => char.IsWhiteSpace(character) || char.IsControl(character) || "~^:?*[\\".Contains(character)) &&
                   !branch.Contains("..", StringComparison.Ordinal) && !branch.StartsWith('-') && !branch.StartsWith('/') && !branch.EndsWith('/') &&
                   !branch.EndsWith(".lock", StringComparison.Ordinal) && !branch.EndsWith('.');
        }
    }

    private static RepositoryRecord Apply(RepositoryRecord record, ValidInput valid)
    {
        var input = valid.Input;
        var computer = SettingsService.ComputerId;
        return record with
        {
            Name = input.Name,
            Description = input.Description,
            Group = input.Group,
            Color = input.Color,
            IsFavorite = input.IsFavorite,
            RemoteUrl = input.RemoteUrl,
            DefaultBranch = input.DefaultBranch,
            ProfileId = input.ProfileId,
            Paths = WithPath(record.Paths, computer, valid.Root),
        };
    }

    // ---- helpers ---------------------------------------------------------------------------------------------------

    /// <summary>The folders of the other computers as they are, this computer's set (or removed when null).</summary>
    internal static Dictionary<Guid, string> WithPath(IReadOnlyDictionary<Guid, string> paths, Guid computer, string? root)
    {
        var copy = new Dictionary<Guid, string>(paths);
        if (root is null)
        {
            copy.Remove(computer);
        }
        else
        {
            copy[computer] = NormalizePath(root);
        }

        return copy;
    }

    private static async Task<Git.RepositoryInfo> OpenRepositoryAsync(string folder, string field, CancellationToken cancellationToken)
    {
        try
        {
            return await GitService.OpenAsync(folder, cancellationToken);
        }
        catch (BusinessException exception)
        {
            throw new BusinessException(exception.Message, field);
        }
    }

    private static async Task<string> OriginUrlAsync(string root, CancellationToken cancellationToken)
    {
        var remotes = await GitService.RemotesAsync(root, cancellationToken);
        var origin = remotes.FirstOrDefault(remote => remote.Name == "origin");
        return origin is null ? "" : RemoteAddress.WithoutCredentials(origin.FetchUrl);
    }

    private static async Task<string> DefaultBranchAsync(Git.RepositoryInfo info, CancellationToken cancellationToken)
    {
        var result = await GitCli.RunAsync(info.Root, ["symbolic-ref", "--short", "-q", "refs/remotes/origin/HEAD"],
            new GitRunOptions { IsRead = true, Check = false }, cancellationToken);
        var originHead = result.Succeeded ? result.Output.Trim() : "";
        if (originHead.StartsWith("origin/", StringComparison.Ordinal) && originHead.Length > "origin/".Length)
        {
            return originHead["origin/".Length..];
        }

        return info.HeadBranch ?? "";
    }

    private static string FolderName(string root)
    {
        var name = Path.GetFileName(Path.TrimEndingDirectorySeparator(root));
        if (name.Equals(".git", StringComparison.OrdinalIgnoreCase))
        {
            name = Path.GetFileName(Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(root)) ?? "");
        }
        else if (name.EndsWith(".git", StringComparison.OrdinalIgnoreCase) && name.Length > 4)
        {
            name = name[..^4]; // a bare repository "project.git"
        }

        return name.Length > 0 ? name : root;
    }

    internal static bool LooksLikeRepository(string path)
    {
        if (!Directory.Exists(path))
        {
            return false;
        }

        var dotGit = Path.Combine(path, ".git");
        if (Directory.Exists(dotGit) || File.Exists(dotGit))
        {
            return true;
        }

        return File.Exists(Path.Combine(path, "HEAD")) && Directory.Exists(Path.Combine(path, "objects")) && Directory.Exists(Path.Combine(path, "refs"));
    }

    /// <summary>
    /// A folder as it is kept: the full path without a trailing separator, on macOS/Linux with its symbolic links resolved like git prints it
    /// (<see cref="GitParsers.NormalizePath"/>) – a folder named through a link and the same folder from git are one entry.
    /// </summary>
    internal static string NormalizePath(string path) => GitParsers.NormalizePath(path.Trim());

    private static BusinessException NotFound() => new(T("Das Repository gibt es nicht mehr.", "The repository no longer exists."));
}

/// <summary>What <see cref="RepositoryService.AddFolderAsync"/> did with a folder.</summary>
internal enum RepositoryAddOutcome
{
    /// <summary>Already in the list with this folder: nothing written.</summary>
    Known,

    /// <summary>A record of another computer with the same origin got this folder.</summary>
    Adopted,

    /// <summary>A new record.</summary>
    Added,
}
