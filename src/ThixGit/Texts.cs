using ThixGit.Core.Business;
using ThixGit.Core.Infrastructure;
using ThixGit.Core.Models;

namespace ThixGit;

/// <summary>The German words of the model values (hosters, signing formats, sync states).</summary>
internal static class Texts
{
    /// <summary>"gerade eben", "vor 3 Min.", "heute, 14:28", "gestern, 09:10", then the date – never a bare time without its day.</summary>
    public static string Ago(DateTimeOffset value)
    {
        var span = AppClock.UtcNow - value.ToUniversalTime();
        if (span.TotalSeconds < 10)
        {
            return "gerade eben";
        }

        if (span.TotalMinutes < 1)
        {
            return $"vor {(int)span.TotalSeconds} s";
        }

        if (span.TotalMinutes < 60)
        {
            return $"vor {(int)span.TotalMinutes} Min.";
        }

        var local = value.ToLocalTime();
        return local.Date == AppClock.Today ? $"heute, {local:HH:mm}"
            : local.Date == AppClock.Today.AddDays(-1) ? $"gestern, {local:HH:mm}"
            : Ui.FormatTime(value);
    }

    /// <summary>A Projektordner without a scan since ThixGit started (the list's column and the page say the same).</summary>
    public const string NotScannedYet = "Noch nicht durchsucht";

    /// <summary>Why an action that writes is off: the policy LockConfiguration (the words of the business layer's refusal).</summary>
    public const string LockedNote = "Die Einstellungen wurden von einem Administrator gesperrt (Richtlinie LockConfiguration).";

    /// <summary>"1 Repository", "3 Repositories".</summary>
    public static string Count(int count, string one, string many) => count == 1 ? $"1 {one}" : $"{Ui.FormatCount(count)} {many}";

    public static string HostingKindName(HostingKind kind) => kind switch
    {
        HostingKind.GitLab => "GitLab",
        HostingKind.Gitea => "Gitea",
        HostingKind.MatGit => "MatGit",
        _ => "GitHub",
    };

    public static string SigningFormatName(SigningFormat format) => format switch
    {
        SigningFormat.OpenPgp => "OpenPGP (GPG)",
        SigningFormat.Ssh => "SSH",
        _ => "Nicht signieren",
    };

    public static string CloudState(SyncState state) => !SyncService.IsConnected ? "Nur hier (keine Cloud)" : state switch
    {
        SyncState.Synced => "In der Cloud",
        SyncState.Pending => "Wartet auf die Cloud",
        _ => "Nur auf diesem Gerät",
    };

    public static string PullModeName(Core.Git.PullMode mode) => mode switch
    {
        Core.Git.PullMode.Rebase => "Rebase",
        Core.Git.PullMode.FastForwardOnly => "Nur Fast-Forward",
        _ => "Merge",
    };

    /// <summary>"Aus", "Alle 5 Minuten", "Jede Stunde".</summary>
    public static string AutoFetchName(int minutes) => minutes switch
    {
        <= 0 => "Aus",
        1 => "Jede Minute",
        60 => "Jede Stunde",
        _ when minutes % 60 == 0 => $"Alle {minutes / 60} Stunden",
        _ => $"Alle {minutes} Minuten",
    };

    /// <summary>"Blau" … – the name of a colour of the data palette ("" = none).</summary>
    public static string ColorName(string color)
    {
        IReadOnlyList<PaletteColor> palette = DataPalette.Colors;
        return int.TryParse(color, out var index) && index >= 0 && index < palette.Count ? palette[index].Name : "Keine Farbe";
    }

    /// <summary>Where a person creates a token at the hoster, and which rights it needs.</summary>
    public static string TokenHint(HostingKind kind) => kind switch
    {
        HostingKind.GitLab => "Bei GitLab: Profil › Preferences › Access Tokens › Add new token – Bereiche api, read_repository und write_repository.",
        HostingKind.Gitea => "Bei Gitea: Einstellungen › Anwendungen › Zugriffstoken – Rechte für Repositories (lesen und schreiben) und Issues/Pull Requests.",
        HostingKind.MatGit => "Bei MatGit: Einstellungen › Anwendungen › Zugriffstoken – Rechte für Repositories (lesen und schreiben) und Pull Requests.",
        _ => "Bei GitHub: Settings › Developer settings › Personal access tokens › Fine-grained tokens – Rechte Contents und Pull requests (Read and write).",
    };

    /// <summary>The address of the token page of a hoster (null: depends on the server).</summary>
    public static string? TokenPage(HostingKind kind, string baseUrl) => kind switch
    {
        HostingKind.GitHub => "https://github.com/settings/personal-access-tokens/new",
        HostingKind.GitLab => $"{(baseUrl.Length > 0 ? baseUrl.TrimEnd('/') : "https://gitlab.com")}/-/user_settings/personal_access_tokens",
        _ when baseUrl.Length > 0 => $"{baseUrl.TrimEnd('/')}/user/settings/applications",
        _ => null,
    };

    public static string HostingIcon(HostingKind kind) => kind switch
    {
        HostingKind.GitLab => "git",
        HostingKind.Gitea or HostingKind.MatGit => "server",
        _ => "globe",
    };

    /// <summary>"3 Ebenen" – the depth of a project folder's search.</summary>
    public static string ScanDepthName(int depth) => depth switch
    {
        1 => "1 Ebene – nur die direkten Unterordner",
        RepositoryFolder.DefaultScanDepth => $"{depth} Ebenen (Standard)",
        _ => $"{depth} Ebenen",
    };

    /// <summary>
    /// What a scan of a project folder found, in one line: "3 aufgenommen · 1 fehlt", "Nichts Neues · 5 Repositories", "2 gefunden, nicht
    /// aufgenommen" – or why it could not scan.
    /// </summary>
    public static string FolderScanSummary(FolderScanResult result)
    {
        if (result.Problem is { } problem)
        {
            return problem;
        }

        var parts = new List<string>();
        if (result.Added.Count > 0)
        {
            parts.Add($"{Ui.FormatCount(result.Added.Count)} aufgenommen");
        }

        if (result.Adopted.Count > 0)
        {
            parts.Add($"{Ui.FormatCount(result.Adopted.Count)} übernommen");
        }

        if (result.NotAdded.Count > 0)
        {
            parts.Add($"{Ui.FormatCount(result.NotAdded.Count)} gefunden, nicht aufgenommen");
        }

        if (result.Removed.Count > 0)
        {
            parts.Add($"{Ui.FormatCount(result.Removed.Count)} entfernt");
        }

        if (result.Missing.Count > 0)
        {
            parts.Add(result.Missing.Count == 1 ? "1 fehlt" : $"{Ui.FormatCount(result.Missing.Count)} fehlen");
        }

        if (result.Errors.Count > 0)
        {
            parts.Add(Count(result.Errors.Count, "Fehler", "Fehler"));
        }

        if (parts.Count > 0)
        {
            return string.Join(" · ", parts);
        }

        return result.Known.Count == 0 ? "Keine Repositories gefunden" : $"Nichts Neues · {Count(result.Known.Count, "Repository", "Repositories")}";
    }

    /// <summary>
    /// The notification of a project folder's scan in the background that found something (null: nothing to tell – a scan the person
    /// started shows its result on the page): new repositories ("2 neue Repositories in Source" – a click shows them in the list), found but
    /// not added (AutoAdd off or the configuration locked: "… gefunden – hinzufügen?" – a click opens the folder's page), gone ones taken out.
    /// </summary>
    public static FolderNotice? FolderScanNotice(FolderScanResult result)
    {
        if (!result.IsBackground || !result.HasNews || result.Problem is not null)
        {
            return null;
        }

        var name = result.FolderName;
        var title = $"{name} – ThixGit";
        var added = result.Added.Count + result.Adopted.Count;
        if (added > 0)
        {
            var text = added == 1 ? $"1 neues Repository in {name}" : $"{Ui.FormatCount(added)} neue Repositories in {name}";
            if (result.Removed.Count > 0)
            {
                text += result.Removed.Count == 1 ? " · 1 verschwundenes aus der Liste genommen" : $" · {Ui.FormatCount(result.Removed.Count)} verschwundene aus der Liste genommen";
            }

            return new FolderNotice(result.FolderId, title, text, FolderNoticeTarget.Repositories);
        }

        if (result.NotAdded.Count > 0)
        {
            var found = result.NotAdded.Count == 1 ? $"1 neues Repository in {name} gefunden" : $"{Ui.FormatCount(result.NotAdded.Count)} neue Repositories in {name} gefunden";
            return new FolderNotice(result.FolderId, title, $"{found} – hinzufügen?", FolderNoticeTarget.Folder);
        }

        var removed = result.Removed.Count == 1
            ? $"1 Repository ist aus {name} verschwunden und nicht mehr in der Liste"
            : $"{Ui.FormatCount(result.Removed.Count)} Repositories sind aus {name} verschwunden und nicht mehr in der Liste";
        return new FolderNotice(result.FolderId, title, removed, FolderNoticeTarget.Repositories);
    }
}

/// <summary>Where a click on a project folder's notification leads: its repositories in the list, or its own page (to add what it found).</summary>
internal enum FolderNoticeTarget
{
    Repositories,
    Folder,
}

/// <summary>A notification about a project folder (<see cref="Texts.FolderScanNotice"/>).</summary>
internal sealed record FolderNotice(Guid FolderId, string Title, string Text, FolderNoticeTarget Target);
