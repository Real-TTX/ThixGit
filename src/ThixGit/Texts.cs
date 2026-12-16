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
            return T("gerade eben", "just now");
        }

        if (span.TotalMinutes < 1)
        {
            return F("vor {0} s", "{0} s ago", (int)span.TotalSeconds);
        }

        if (span.TotalMinutes < 60)
        {
            return F("vor {0} Min.", "{0} min ago", (int)span.TotalMinutes);
        }

        var local = value.ToLocalTime();
        return local.Date == AppClock.Today ? F("heute, {0:t}", "today, {0:t}", local)
            : local.Date == AppClock.Today.AddDays(-1) ? F("gestern, {0:t}", "yesterday, {0:t}", local)
            : Ui.FormatTime(value);
    }

    /// <summary>A Projektordner without a scan since ThixGit started (the list's column and the page say the same).</summary>
    public static string NotScannedYet => T("Noch nicht durchsucht", "Not scanned yet");

    /// <summary>Why an action that writes is off: the policy LockConfiguration (the words of the business layer's refusal).</summary>
    public static string LockedNote => T("Die Einstellungen wurden von einem Administrator gesperrt (Richtlinie LockConfiguration).",
        "The settings were locked by an administrator (policy LockConfiguration).");

    /// <summary>"1 Repository", "3 Repositories" – the callers give the nouns as pairs (<c>T("Repository", "repository")</c>).</summary>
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
        _ => T("Nicht signieren", "Don’t sign"),
    };

    public static string CloudState(SyncState state) => !SyncService.IsConnected ? T("Nur hier (keine Cloud)", "Only here (no cloud)") : state switch
    {
        SyncState.Synced => T("In der Cloud", "In the cloud"),
        SyncState.Pending => T("Wartet auf die Cloud", "Waiting for the cloud"),
        _ => T("Nur auf diesem Gerät", "Only on this device"),
    };

    public static string PullModeName(Core.Git.PullMode mode) => mode switch
    {
        Core.Git.PullMode.Rebase => "Rebase",
        Core.Git.PullMode.FastForwardOnly => T("Nur Fast-Forward", "Fast-forward only"),
        _ => "Merge",
    };

    /// <summary>"Aus", "Alle 5 Minuten", "Jede Stunde".</summary>
    public static string AutoFetchName(int minutes) => minutes switch
    {
        <= 0 => T("Aus", "Off"),
        1 => T("Jede Minute", "Every minute"),
        60 => T("Jede Stunde", "Every hour"),
        _ when minutes % 60 == 0 => F("Alle {0} Stunden", "Every {0} hours", minutes / 60),
        _ => F("Alle {0} Minuten", "Every {0} minutes", minutes),
    };

    /// <summary>"Blau" … – the name of a colour of the data palette ("" = none).</summary>
    public static string ColorName(string color)
    {
        IReadOnlyList<PaletteColor> palette = DataPalette.Colors;
        return int.TryParse(color, out var index) && index >= 0 && index < palette.Count ? palette[index].Name : T("Keine Farbe", "No color");
    }

    /// <summary>Where a person creates a token at the hoster, and which rights it needs.</summary>
    public static string TokenHint(HostingKind kind) => kind switch
    {
        HostingKind.GitLab => T("Bei GitLab: Profil › Preferences › Access Tokens › Add new token – Bereiche api, read_repository und write_repository.",
            "At GitLab: Profile › Preferences › Access Tokens › Add new token – scopes api, read_repository and write_repository."),
        HostingKind.Gitea => T("Bei Gitea: Einstellungen › Anwendungen › Zugriffstoken – Rechte für Repositories (lesen und schreiben) und Issues/Pull Requests.",
            "At Gitea: Settings › Applications › Access tokens – permissions for repositories (read and write) and issues/pull requests."),
        HostingKind.MatGit => T("Bei MatGit: Einstellungen › Anwendungen › Zugriffstoken – Rechte für Repositories (lesen und schreiben) und Pull Requests.",
            "At MatGit: Settings › Applications › Access tokens – permissions for repositories (read and write) and pull requests."),
        _ => T("Bei GitHub: Settings › Developer settings › Personal access tokens › Fine-grained tokens – Rechte Contents und Pull requests (Read and write).",
            "At GitHub: Settings › Developer settings › Personal access tokens › Fine-grained tokens – permissions Contents and Pull requests (Read and write)."),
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
        1 => T("1 Ebene – nur die direkten Unterordner", "1 level – only the direct subfolders"),
        RepositoryFolder.DefaultScanDepth => F("{0} Ebenen (Standard)", "{0} levels (default)", depth),
        _ => F("{0} Ebenen", "{0} levels", depth),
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
            parts.Add(F("{0} aufgenommen", "{0} added", Ui.FormatCount(result.Added.Count)));
        }

        if (result.Adopted.Count > 0)
        {
            parts.Add(F("{0} übernommen", "{0} adopted", Ui.FormatCount(result.Adopted.Count)));
        }

        if (result.NotAdded.Count > 0)
        {
            parts.Add(F("{0} gefunden, nicht aufgenommen", "{0} found, not added", Ui.FormatCount(result.NotAdded.Count)));
        }

        if (result.Removed.Count > 0)
        {
            parts.Add(F("{0} entfernt", "{0} removed", Ui.FormatCount(result.Removed.Count)));
        }

        if (result.Missing.Count > 0)
        {
            parts.Add(result.Missing.Count == 1 ? T("1 fehlt", "1 missing") : F("{0} fehlen", "{0} missing", Ui.FormatCount(result.Missing.Count)));
        }

        if (result.Errors.Count > 0)
        {
            parts.Add(Count(result.Errors.Count, T("Fehler", "error"), T("Fehler", "errors")));
        }

        if (parts.Count > 0)
        {
            return string.Join(" · ", parts);
        }

        return result.Known.Count == 0
            ? T("Keine Repositories gefunden", "No repositories found")
            : F("Nichts Neues · {0}", "Nothing new · {0}", Count(result.Known.Count, T("Repository", "repository"), T("Repositories", "repositories")));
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
            var text = added == 1
                ? F("1 neues Repository in {0}", "1 new repository in {0}", name)
                : F("{0} neue Repositories in {1}", "{0} new repositories in {1}", Ui.FormatCount(added), name);
            if (result.Removed.Count > 0)
            {
                text += result.Removed.Count == 1
                    ? T(" · 1 verschwundenes aus der Liste genommen", " · 1 missing one removed from the list")
                    : F(" · {0} verschwundene aus der Liste genommen", " · {0} missing ones removed from the list", Ui.FormatCount(result.Removed.Count));
            }

            return new FolderNotice(result.FolderId, title, text, FolderNoticeTarget.Repositories);
        }

        if (result.NotAdded.Count > 0)
        {
            var found = result.NotAdded.Count == 1
                ? F("1 neues Repository in {0} gefunden", "Found 1 new repository in {0}", name)
                : F("{0} neue Repositories in {1} gefunden", "Found {0} new repositories in {1}", Ui.FormatCount(result.NotAdded.Count), name);
            return new FolderNotice(result.FolderId, title, F("{0} – hinzufügen?", "{0} – add?", found), FolderNoticeTarget.Folder);
        }

        var removed = result.Removed.Count == 1
            ? F("1 Repository ist aus {0} verschwunden und nicht mehr in der Liste", "1 repository disappeared from {0} and is no longer in the list", name)
            : F("{0} Repositories sind aus {1} verschwunden und nicht mehr in der Liste", "{0} repositories disappeared from {1} and are no longer in the list",
                Ui.FormatCount(result.Removed.Count), name);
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
