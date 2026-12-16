using ThixGit.Core.Infrastructure;
using ThixGit.Core.Models;

namespace ThixGit.Core.Business;

/// <summary>
/// Reading and changing the settings of this computer. Every change is checked here (values, policy) before it is
/// saved; the UI only offers. <see cref="Changed"/> tells the app (theme, tray, updates) what is new.
/// </summary>
public static class SettingsService
{
    private static readonly object IdGate = new();

    /// <summary>Raised after every saved change that changed something (any thread).</summary>
    public static event EventHandler<AppSettings>? Changed;

    public static AppSettings Get() => SettingsStore.Read();

    /// <summary>The id of this installation (the key of its folders in <see cref="RepositoryRecord.Paths"/>), made at the first need.</summary>
    public static Guid ComputerId
    {
        get
        {
            var id = SettingsStore.Read().ComputerId;
            if (id != Guid.Empty)
            {
                return id;
            }

            lock (IdGate)
            {
                return Save(settings => settings.ComputerId == Guid.Empty ? settings with { ComputerId = Guid.NewGuid() } : settings).ComputerId;
            }
        }
    }

    /// <summary>The name of this computer (offered as the device name for the cloud).</summary>
    public static string ComputerName => AppInfo.MachineName;

    /// <summary>Changes general settings (not the cloud connection: <see cref="SyncService"/>; not the secrets: <see cref="SecretService"/>).</summary>
    public static AppSettings Update(Func<AppSettings, AppSettings> change)
    {
        AccessPolicy.EnsureConfigurationEditable();
        // read-modify-write under the store's lock: the sync loop writes the cloud part from another thread at any time
        return Save(latest =>
        {
            var next = change(latest) with
            {
                ComputerId = latest.ComputerId,
                Cloud = latest.Cloud,
                ProtectedSecrets = latest.ProtectedSecrets,
            };
            Validate(next);
            return next;
        });
    }

    /// <summary>The smallest and largest sizes of the parts of a repository view the person can drag.</summary>
    public const double MinCommitFilesWidth = 260, MinChangesFilesWidth = 280, MaxRepositoryPartSize = 1400;

    /// <summary>The smallest and largest share of the tab Verlauf the commit details below the graph may take.</summary>
    public const double MinHistoryDetailsShare = 0.2, MaxHistoryDetailsShare = 0.75;

    /// <summary>Things the app remembers by itself (window, menu, the parts of the repository views, the open repository): no configuration lock.</summary>
    public static AppSettings Remember(Func<AppSettings, AppSettings> change) => Save(latest =>
    {
        var next = change(latest);
        return latest with
        {
            WindowWidth = Math.Clamp(next.WindowWidth, 720, 4000),
            WindowHeight = Math.Clamp(next.WindowHeight, 480, 3000),
            IsSidebarCollapsed = next.IsSidebarCollapsed,
            HistoryDetailsShare = Math.Clamp(double.IsFinite(next.HistoryDetailsShare) ? next.HistoryDetailsShare : 0.4, MinHistoryDetailsShare, MaxHistoryDetailsShare),
            CommitFilesWidth = Math.Clamp(next.CommitFilesWidth, MinCommitFilesWidth, MaxRepositoryPartSize),
            ChangesFilesWidth = Math.Clamp(next.ChangesFilesWidth, MinChangesFilesWidth, MaxRepositoryPartSize),
            PushAfterCommit = next.PushAfterCommit,
            CollapsedNavGroups = next.CollapsedNavGroups,
            CurrentRepository = next.CurrentRepository,
        };
    });

    /// <summary>The cloud part (only <see cref="SyncService"/>).</summary>
    internal static AppSettings UpdateCloud(Func<CloudSettings, CloudSettings> change) =>
        Save(settings => settings with { Cloud = change(settings.Cloud) });

    /// <summary>The protected secrets (only <see cref="SecretService"/>).</summary>
    internal static AppSettings UpdateSecrets(Func<IReadOnlyDictionary<string, string>, IReadOnlyDictionary<string, string>> change) =>
        Save(settings => settings with { ProtectedSecrets = change(settings.ProtectedSecrets) });

    /// <summary>One atomic change (the store's lock); <see cref="Changed"/> only when something really changed.</summary>
    private static AppSettings Save(Func<AppSettings, AppSettings> change)
    {
        var saved = SettingsStore.Update(change, out var changed);
        if (changed)
        {
            Changed?.Invoke(null, saved);
        }

        return saved;
    }

    private static void Validate(AppSettings settings)
    {
        if (!Enum.IsDefined(settings.Theme))
        {
            throw new BusinessException(T("Diese Auswahl gibt es nicht.", "This choice does not exist."));
        }

        if (settings.CloneFolder.Length > 0 && !Path.IsPathFullyQualified(settings.CloneFolder))
        {
            throw new BusinessException(T("Bitte einen vollständigen Ordnerpfad angeben.", "Please enter a full folder path."), nameof(AppSettings.CloneFolder));
        }

        if (settings.AutoFetchMinutes is < 0 or > MaxAutoFetchMinutes)
        {
            throw new BusinessException(T("Bitte 0 (aus) bis 1440 Minuten angeben.", "Please enter 0 (off) to 1440 minutes."), nameof(AppSettings.AutoFetchMinutes));
        }

        if (!Enum.IsDefined(settings.PullMode))
        {
            throw new BusinessException(T("Diese Auswahl gibt es nicht.", "This choice does not exist."), nameof(AppSettings.PullMode));
        }

        if (!IsPlausibleBranchName(settings.DefaultBranchName))
        {
            throw new BusinessException(T("Bitte einen gültigen Branch-Namen angeben (z. B. main).", "Please enter a valid branch name (e.g. main)."), nameof(AppSettings.DefaultBranchName));
        }

        if (settings.DiffContextLines is < 0 or > MaxDiffContextLines)
        {
            throw new BusinessException(F("Bitte 0 bis {0} Zeilen angeben.", "Please enter 0 to {0} lines.", MaxDiffContextLines), nameof(AppSettings.DiffContextLines));
        }

        if (settings.DiffTabWidth is < MinDiffTabWidth or > MaxDiffTabWidth)
        {
            throw new BusinessException(F("Bitte {0} bis {1} Zeichen angeben.", "Please enter {0} to {1} characters.", MinDiffTabWidth, MaxDiffTabWidth), nameof(AppSettings.DiffTabWidth));
        }
    }

    /// <summary>
    /// The rules of git check-ref-format for a branch name, without running git (the settings are checked without a repository): no spaces or
    /// control characters, none of ~^:?*[\, no "..", "@{", "//", no part starting with ".", not starting with "-" or "/", not ending with "/",
    /// "." or ".lock".
    /// </summary>
    public static bool IsPlausibleBranchName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name) || name.Length > 200 || name == "@")
        {
            return false;
        }

        if (name.Any(character => char.IsWhiteSpace(character) || char.IsControl(character) || "~^:?*[\\".Contains(character)))
        {
            return false;
        }

        return !name.StartsWith('-') && !name.StartsWith('/') && !name.EndsWith('/') && !name.EndsWith('.') &&
               !name.EndsWith(".lock", StringComparison.Ordinal) && !name.Contains("..", StringComparison.Ordinal) &&
               !name.Contains("@{", StringComparison.Ordinal) && !name.Contains("//", StringComparison.Ordinal) &&
               !name.Split('/').Any(part => part.StartsWith('.'));
    }

    /// <summary>The most lines of context a diff shows around a change.</summary>
    public const int MaxDiffContextLines = 50;

    public const int MinDiffTabWidth = 1;

    public const int MaxDiffTabWidth = 16;

    /// <summary>The longest interval of the automatic fetch (one day).</summary>
    public const int MaxAutoFetchMinutes = 24 * 60;
}
