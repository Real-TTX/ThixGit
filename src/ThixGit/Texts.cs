using ThixGit.Core.Business;
using ThixGit.Core.Infrastructure;
using ThixGit.Core.Models;

namespace ThixGit;

/// <summary>The German words of the model values (hosters, signing formats, sync states).</summary>
internal static class Texts
{
    /// <summary>"vor 3 Min." / "Heute, 14:28" …</summary>
    public static string Ago(DateTimeOffset value)
    {
        var span = AppClock.UtcNow - value.ToUniversalTime();
        return span.TotalSeconds < 10 ? "gerade eben"
            : span.TotalMinutes < 1 ? $"vor {(int)span.TotalSeconds} s"
            : span.TotalMinutes < 60 ? $"vor {(int)span.TotalMinutes} Min."
            : Ui.FormatTime(value);
    }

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
}
