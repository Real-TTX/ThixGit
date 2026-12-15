using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using ThixGit.Core.Git;
using ThixGit.Core.Models;

namespace ThixGit.Core.Infrastructure;

/// <summary>One MinGit download of a git-for-windows release.</summary>
public sealed record MinGitRelease(string Version, string AssetName, string DownloadUrl, string Sha256, long Size);

/// <summary>
/// Windows without git: downloads MinGit (the official, minimal Git for Windows) of the latest release of git-for-windows/git on GitHub,
/// checks its SHA-256 (from the table in the release notes, else the asset's digest of the API; no hash – no install) and unpacks it to
/// &lt;data&gt;\git. The business layer checks the network policy first (GitService.InstallGitAsync).
/// </summary>
public static partial class MinGitInstaller
{
    public const string LatestReleaseUrl = "https://api.github.com/repos/git-for-windows/git/releases/latest";

    /// <summary>Picks the MinGit zip for this processor from the release JSON of the GitHub API (no busybox variant) with its SHA-256.</summary>
    public static MinGitRelease PickRelease(string releaseJson, Architecture architecture)
    {
        using var document = JsonDocument.Parse(releaseJson);
        var root = document.RootElement;
        var body = root.TryGetProperty("body", out var bodyElement) && bodyElement.ValueKind == JsonValueKind.String ? bodyElement.GetString() ?? "" : "";
        var suffix = architecture == Architecture.Arm64 ? "-arm64.zip" : "-64-bit.zip";
        if (!root.TryGetProperty("assets", out var assets) || assets.ValueKind != JsonValueKind.Array)
        {
            throw new BusinessException("Die Release-Daten von Git für Windows enthalten keine Dateien.");
        }

        foreach (var asset in assets.EnumerateArray())
        {
            var name = asset.TryGetProperty("name", out var nameElement) ? nameElement.GetString() ?? "" : "";
            if (!name.StartsWith("MinGit-", StringComparison.Ordinal) || !name.EndsWith(suffix, StringComparison.Ordinal) || name.Contains("busybox", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var version = name["MinGit-".Length..^suffix.Length];
            var url = asset.TryGetProperty("browser_download_url", out var urlElement) ? urlElement.GetString() ?? "" : "";
            var size = asset.TryGetProperty("size", out var sizeElement) && sizeElement.TryGetInt64(out var bytes) ? bytes : 0;
            var hash = HashFromBody(body, name) ?? HashFromDigest(asset);
            if (hash is null)
            {
                throw new BusinessException($"Für {name} gibt es keine Prüfsumme (SHA-256): ThixGit installiert es so nicht.");
            }

            if (!url.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            {
                throw new BusinessException($"Die Adresse von {name} ist keine sichere Adresse (https).");
            }

            return new MinGitRelease(version, name, url, hash.ToLowerInvariant(), size);
        }

        throw new BusinessException($"Im neuesten Release von Git für Windows gibt es kein MinGit für {(architecture == Architecture.Arm64 ? "ARM64" : "64 Bit")}.");
    }

    /// <summary>The hash from the release notes' table "MinGit-2.47.1-64-bit.zip | 0123…" (null when it is not listed).</summary>
    internal static string? HashFromBody(string body, string assetName)
    {
        foreach (Match match in TableRow().Matches(body))
        {
            if (string.Equals(match.Groups["name"].Value.Trim(), assetName, StringComparison.Ordinal))
            {
                return match.Groups["hash"].Value;
            }
        }

        return null;
    }

    [GeneratedRegex(@"(?m)^\s*\|?\s*(?<name>[^|\r\n]+?)\s*\|\s*(?<hash>[0-9a-fA-F]{64})\b")]
    private static partial Regex TableRow();

    private static string? HashFromDigest(JsonElement asset)
    {
        if (!asset.TryGetProperty("digest", out var digest) || digest.ValueKind != JsonValueKind.String)
        {
            return null;
        }

        var value = digest.GetString() ?? "";
        return value.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase) && value.Length == "sha256:".Length + 64 ? value["sha256:".Length..] : null;
    }

    /// <summary>Downloads, checks and unpacks MinGit to <see cref="GitLocator.MinGitFolder"/>; returns the release it installed.</summary>
    public static async Task<MinGitRelease> InstallAsync(IProgress<GitProgress>? progress, CancellationToken cancellationToken = default)
    {
        using var client = CreateClient();
        progress?.Report(new GitProgress("Suchen", null, "Neuestes Git für Windows suchen …"));
        using var request = new HttpRequestMessage(HttpMethod.Get, LatestReleaseUrl);
        request.Headers.Accept.ParseAdd("application/vnd.github+json");
        using var response = await client.SendAsync(request, cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            throw new BusinessException($"GitHub hat die Release-Daten von Git für Windows nicht geliefert (HTTP {(int)response.StatusCode}).");
        }

        var release = PickRelease(await response.Content.ReadAsStringAsync(cancellationToken), RuntimeInformation.OSArchitecture);
        Directory.CreateDirectory(AppPaths.TempDirectory);
        var zip = Path.Combine(AppPaths.TempDirectory, release.AssetName);
        try
        {
            await DownloadAsync(client, release, zip, progress, cancellationToken);
            progress?.Report(new GitProgress("Prüfen", null, "Prüfsumme prüfen …"));
            await using (var stream = File.OpenRead(zip))
            {
                var actual = Convert.ToHexStringLower(await SHA256.HashDataAsync(stream, cancellationToken));
                if (actual != release.Sha256)
                {
                    throw new BusinessException($"Die Prüfsumme von {release.AssetName} stimmt nicht: Die Datei wurde nicht installiert.");
                }
            }

            progress?.Report(new GitProgress("Entpacken", null, $"{release.AssetName} entpacken …"));
            Extract(zip, GitLocator.MinGitFolder);
            progress?.Report(new GitProgress("Fertig", 100, $"Git {release.Version} ist installiert."));
            Log.Info($"MinGit {release.Version} installed to {GitLocator.MinGitFolder}");
            return release;
        }
        finally
        {
            TryDelete(zip);
        }
    }

    /// <summary>Unpacks into a fresh folder next to the target and swaps it in (an old MinGit goes).</summary>
    internal static void Extract(string zip, string target)
    {
        var fresh = target + ".new";
        if (Directory.Exists(fresh))
        {
            Directory.Delete(fresh, recursive: true);
        }

        ZipFile.ExtractToDirectory(zip, fresh);
        if (Directory.Exists(target))
        {
            Directory.Delete(target, recursive: true);
        }

        Directory.Move(fresh, target);
    }

    private static async Task DownloadAsync(HttpClient client, MinGitRelease release, string file, IProgress<GitProgress>? progress, CancellationToken cancellationToken)
    {
        using var response = await client.GetAsync(release.DownloadUrl, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            throw new BusinessException($"{release.AssetName} konnte nicht geladen werden (HTTP {(int)response.StatusCode}).");
        }

        var total = response.Content.Headers.ContentLength ?? release.Size;
        await using var source = await response.Content.ReadAsStreamAsync(cancellationToken);
        await using var target = File.Create(file);
        var buffer = new byte[81920];
        long done = 0;
        var lastPercent = -1;
        int read;
        while ((read = await source.ReadAsync(buffer, cancellationToken)) > 0)
        {
            await target.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
            done += read;
            var percent = total > 0 ? (int)(done * 100 / total) : 0;
            if (percent != lastPercent)
            {
                lastPercent = percent;
                progress?.Report(new GitProgress("Herunterladen", percent, $"{release.AssetName}: {done / 1048576.0:0.0} MB"));
            }
        }
    }

    private static HttpClient CreateClient()
    {
        var client = HttpClients.HandlerForTests is { } handler
            ? new HttpClient(handler, disposeHandler: false)
            : new HttpClient(new SocketsHttpHandler { ConnectTimeout = TimeSpan.FromSeconds(15), AutomaticDecompression = System.Net.DecompressionMethods.All });
        client.Timeout = TimeSpan.FromMinutes(15);
        client.DefaultRequestHeaders.UserAgent.ParseAdd($"ThixGit/{AppInfo.BuildNumber}");
        return client;
    }

    private static void TryDelete(string file)
    {
        try
        {
            File.Delete(file);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
        }
    }
}
