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
}
