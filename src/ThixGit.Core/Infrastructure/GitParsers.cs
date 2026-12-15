using System.Globalization;
using System.Text.RegularExpressions;
using ThixGit.Core.Git;

namespace ThixGit.Core.Infrastructure;

/// <summary>
/// Reads git's machine-readable output (status --porcelain=v2 -z, log -z with %x1f fields, for-each-ref, stash list, remote -v, submodule
/// status, worktree list --porcelain, --raw/--numstat -z, blame --porcelain, progress lines). Pure functions: tests feed them canned output.
/// The unified diff has its own parser (<see cref="GitDiffParser"/>).
/// </summary>
public static partial class GitParsers
{
    public const char FieldSeparator = '\x1f';
    public const char RecordSeparator = '\x1e';

    /// <summary>The format of <see cref="ParseLog"/> (with -z): sha, parents, author name/email/date, committer name/email/date, subject, body.</summary>
    public const string LogFormat = "--format=%H%x1f%P%x1f%an%x1f%ae%x1f%aI%x1f%cn%x1f%ce%x1f%cI%x1f%s%x1f%b";

    /// <summary>The format of <see cref="ParseRefs"/>.</summary>
    public const string RefFormat = "--format=%(refname)%1f%(objectname)%1f%(*objectname)%1f%(upstream:short)%1f%(upstream:track)%1f%(HEAD)%1f%(objecttype)%1f%(contents)%1e";

    /// <summary>The format of <see cref="ParseStashes"/> (with -z).</summary>
    public const string StashFormat = "--format=%gd%x1f%H%x1f%P%x1f%cI%x1f%gs";

    // ---- status ---------------------------------------------------------------------------------------------------

    /// <summary>git status --porcelain=v2 --branch -z --untracked-files=all → the status without the operation (that comes from the git dir).</summary>
    public static WorkingTreeStatus ParseStatus(string output)
    {
        var staged = new List<FileChange>();
        var unstaged = new List<FileChange>();
        var conflicted = new List<FileChange>();
        string? branch = null;
        string? head = null;
        string? upstream = null;
        int ahead = 0, behind = 0;

        var entries = output.Split('\0');
        for (var index = 0; index < entries.Length; index++)
        {
            var entry = entries[index];
            if (entry.Length == 0)
            {
                continue;
            }

            switch (entry[0])
            {
                case '#':
                    ReadBranchHeader(entry, ref branch, ref head, ref upstream, ref ahead, ref behind);
                    break;
                case '1':
                {
                    var fields = entry.Split(' ', 9);
                    if (fields.Length == 9)
                    {
                        AddOrdinary(fields[1], fields[8], null, staged, unstaged);
                    }

                    break;
                }

                case '2':
                {
                    var fields = entry.Split(' ', 10);
                    var oldPath = index + 1 < entries.Length ? entries[++index] : null;
                    if (fields.Length == 10)
                    {
                        AddOrdinary(fields[1], fields[9], oldPath, staged, unstaged);
                    }

                    break;
                }

                case 'u':
                {
                    var fields = entry.Split(' ', 11);
                    if (fields.Length == 11)
                    {
                        conflicted.Add(new FileChange { Path = fields[10], Kind = FileChangeKind.Conflicted, Conflict = ConflictKindOf(fields[1]), Additions = -1, Deletions = -1 });
                    }

                    break;
                }

                case '?':
                    unstaged.Add(new FileChange { Path = entry[2..], Kind = FileChangeKind.Untracked, Additions = -1, Deletions = -1 });
                    break;
            }
        }

        return new WorkingTreeStatus
        {
            Branch = branch,
            HeadSha = head,
            Upstream = upstream,
            Ahead = ahead,
            Behind = behind,
            Staged = staged,
            Unstaged = unstaged,
            Conflicted = conflicted,
        };
    }

    private static void ReadBranchHeader(string entry, ref string? branch, ref string? head, ref string? upstream, ref int ahead, ref int behind)
    {
        var parts = entry.Split(' ', 3);
        if (parts.Length < 3)
        {
            return;
        }

        switch (parts[1])
        {
            case "branch.oid":
                head = parts[2] == "(initial)" ? null : parts[2];
                break;
            case "branch.head":
                branch = parts[2] == "(detached)" ? null : parts[2];
                break;
            case "branch.upstream":
                upstream = parts[2];
                break;
            case "branch.ab":
                var numbers = parts[2].Split(' ');
                if (numbers.Length == 2)
                {
                    ahead = Math.Abs(int.Parse(numbers[0], NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture));
                    behind = Math.Abs(int.Parse(numbers[1], NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture));
                }

                break;
        }
    }

    private static void AddOrdinary(string codes, string path, string? oldPath, List<FileChange> staged, List<FileChange> unstaged)
    {
        if (codes.Length != 2)
        {
            return;
        }

        if (KindOf(codes[0]) is { } stagedKind)
        {
            staged.Add(new FileChange { Path = path, OldPath = stagedKind is FileChangeKind.Renamed or FileChangeKind.Copied ? oldPath : null, Kind = stagedKind });
        }

        if (KindOf(codes[1]) is { } unstagedKind)
        {
            var renamedInWorkTree = unstagedKind is FileChangeKind.Renamed or FileChangeKind.Copied;
            unstaged.Add(new FileChange { Path = path, OldPath = renamedInWorkTree ? oldPath : null, Kind = unstagedKind });
        }
    }

    /// <summary>The change letter of status and --raw (M, A, D, R…, C…, T) → the kind; null for "." / unknown.</summary>
    internal static FileChangeKind? KindOf(char code) => code switch
    {
        'M' => FileChangeKind.Modified,
        'A' => FileChangeKind.Added,
        'D' => FileChangeKind.Deleted,
        'R' => FileChangeKind.Renamed,
        'C' => FileChangeKind.Copied,
        'T' => FileChangeKind.TypeChanged,
        'U' => FileChangeKind.Conflicted,
        _ => null,
    };

    /// <summary>The XY code of an unmerged entry → which side did what.</summary>
    public static ConflictKind ConflictKindOf(string codes) => codes switch
    {
        "DD" => ConflictKind.BothDeleted,
        "AU" => ConflictKind.AddedByUs,
        "UD" => ConflictKind.DeletedByThem,
        "UA" => ConflictKind.AddedByThem,
        "DU" => ConflictKind.DeletedByUs,
        "AA" => ConflictKind.BothAdded,
        "UU" => ConflictKind.BothModified,
        _ => ConflictKind.BothModified,
    };

    // ---- log ------------------------------------------------------------------------------------------------------

    /// <summary>git log -z <see cref="LogFormat"/> → commits (bodies may hold any text but NUL).</summary>
    public static IReadOnlyList<CommitInfo> ParseLog(string output)
    {
        var commits = new List<CommitInfo>();
        foreach (var record in output.Split('\0'))
        {
            var text = record.TrimStart('\n');
            if (text.Length == 0)
            {
                continue;
            }

            var fields = text.Split(FieldSeparator, 10);
            if (fields.Length < 9)
            {
                continue;
            }

            commits.Add(new CommitInfo
            {
                Sha = fields[0],
                Parents = fields[1].Split(' ', StringSplitOptions.RemoveEmptyEntries),
                Author = new GitSignature(fields[2], fields[3], ParseDate(fields[4])),
                Committer = new GitSignature(fields[5], fields[6], ParseDate(fields[7])),
                Subject = fields[8],
                Body = fields.Length > 9 ? fields[9].TrimEnd('\n', '\r', ' ') : "",
            });
        }

        return commits;
    }

    private static DateTimeOffset ParseDate(string text) =>
        DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.None, out var date) ? date : DateTimeOffset.MinValue;

    // ---- refs -----------------------------------------------------------------------------------------------------

    /// <summary>git for-each-ref <see cref="RefFormat"/> refs/heads refs/remotes refs/tags → branches and tags (origin/HEAD skipped, tags peeled).</summary>
    public static IReadOnlyList<GitRef> ParseRefs(string output)
    {
        var refs = new List<GitRef>();
        foreach (var record in output.Split(RecordSeparator))
        {
            var text = record.TrimStart('\n', '\r');
            if (text.Length == 0)
            {
                continue;
            }

            var fields = text.Split(FieldSeparator, 8);
            if (fields.Length < 8)
            {
                continue;
            }

            var fullName = fields[0];
            var target = fields[2].Length > 0 ? fields[2] : fields[1];
            var (ahead, behind, gone) = ParseTrack(fields[4]);
            if (fullName.StartsWith("refs/heads/", StringComparison.Ordinal))
            {
                refs.Add(new GitRef
                {
                    FullName = fullName,
                    Name = fullName["refs/heads/".Length..],
                    Kind = RefKind.LocalBranch,
                    TargetSha = target,
                    Upstream = fields[3].Length > 0 ? fields[3] : null,
                    Ahead = ahead,
                    Behind = behind,
                    IsUpstreamGone = gone,
                    IsCurrent = fields[5].Trim() == "*",
                });
            }
            else if (fullName.StartsWith("refs/remotes/", StringComparison.Ordinal))
            {
                var name = fullName["refs/remotes/".Length..];
                if (name.EndsWith("/HEAD", StringComparison.Ordinal))
                {
                    continue;
                }

                var slash = name.IndexOf('/');
                refs.Add(new GitRef
                {
                    FullName = fullName,
                    Name = name,
                    Kind = RefKind.RemoteBranch,
                    TargetSha = target,
                    Remote = slash > 0 ? name[..slash] : name,
                });
            }
            else if (fullName.StartsWith("refs/tags/", StringComparison.Ordinal))
            {
                var isAnnotated = fields[6] == "tag";
                refs.Add(new GitRef
                {
                    FullName = fullName,
                    Name = fullName["refs/tags/".Length..],
                    Kind = RefKind.Tag,
                    TargetSha = target,
                    TagMessage = isAnnotated ? fields[7].TrimEnd('\n', '\r', ' ') : null,
                });
            }
        }

        return refs;
    }

    /// <summary>"[ahead 1, behind 2]", "[gone]", "" → numbers.</summary>
    public static (int Ahead, int Behind, bool Gone) ParseTrack(string track)
    {
        if (track.Contains("gone", StringComparison.Ordinal))
        {
            return (0, 0, true);
        }

        var ahead = 0;
        var behind = 0;
        foreach (Match match in TrackNumber().Matches(track))
        {
            var number = int.Parse(match.Groups[2].Value, CultureInfo.InvariantCulture);
            if (match.Groups[1].Value == "ahead")
            {
                ahead = number;
            }
            else
            {
                behind = number;
            }
        }

        return (ahead, behind, false);
    }

    [GeneratedRegex(@"(ahead|behind) (\d+)")]
    private static partial Regex TrackNumber();

    // ---- stashes, remotes, submodules, worktrees ---------------------------------------------------------------------

    /// <summary>git stash list -z <see cref="StashFormat"/> → stashes.</summary>
    public static IReadOnlyList<StashInfo> ParseStashes(string output)
    {
        var stashes = new List<StashInfo>();
        foreach (var record in output.Split('\0'))
        {
            var text = record.TrimStart('\n');
            var fields = text.Split(FieldSeparator, 5);
            if (fields.Length < 5)
            {
                continue;
            }

            var match = StashSelector().Match(fields[0]);
            var index = match.Success ? int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture) : stashes.Count;
            var baseSha = fields[2].Split(' ', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? "";
            stashes.Add(new StashInfo(index, fields[1], fields[4].TrimEnd('\n'), ParseDate(fields[3]), baseSha));
        }

        return stashes;
    }

    [GeneratedRegex(@"\{(\d+)\}")]
    private static partial Regex StashSelector();

    /// <summary>git remote -v → remotes (fetch and push address).</summary>
    public static IReadOnlyList<RemoteInfo> ParseRemotes(string output)
    {
        var remotes = new List<(string Name, string Fetch, string Push)>();
        foreach (var line in output.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            var tab = line.IndexOf('\t');
            if (tab <= 0)
            {
                continue;
            }

            var name = line[..tab];
            var rest = line[(tab + 1)..].TrimEnd('\r');
            var isPush = rest.EndsWith(" (push)", StringComparison.Ordinal);
            var url = rest.EndsWith(" (fetch)", StringComparison.Ordinal) || isPush ? rest[..rest.LastIndexOf(' ')] : rest;
            var position = remotes.FindIndex(remote => remote.Name == name);
            if (position < 0)
            {
                remotes.Add((name, isPush ? "" : url, isPush ? url : ""));
                continue;
            }

            var existing = remotes[position];
            remotes[position] = isPush ? existing with { Push = url } : existing with { Fetch = url };
        }

        return remotes.Select(remote => new RemoteInfo(remote.Name, remote.Fetch.Length > 0 ? remote.Fetch : remote.Push, remote.Push.Length > 0 ? remote.Push : remote.Fetch)).ToList();
    }

    /// <summary>git submodule status (+ the URLs from git config -f .gitmodules -z --get-regexp, path → url) → submodules.</summary>
    public static IReadOnlyList<SubmoduleInfo> ParseSubmodules(string statusOutput, IReadOnlyDictionary<string, string> urlsByPath)
    {
        var submodules = new List<SubmoduleInfo>();
        foreach (var raw in statusOutput.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            var line = raw.TrimEnd('\r');
            if (line.Length < 42)
            {
                continue;
            }

            var state = line[0] switch
            {
                '-' => SubmoduleState.NotInitialized,
                '+' => SubmoduleState.Modified,
                'U' => SubmoduleState.Conflict,
                _ => SubmoduleState.Current,
            };
            var rest = line[1..];
            var space = rest.IndexOf(' ');
            if (space <= 0)
            {
                continue;
            }

            var sha = rest[..space];
            var path = rest[(space + 1)..];
            if (path.EndsWith(')') && path.LastIndexOf(" (", StringComparison.Ordinal) is var describe and > 0)
            {
                path = path[..describe];
            }

            submodules.Add(new SubmoduleInfo(path, urlsByPath.TryGetValue(path, out var url) ? url : "", sha, state));
        }

        return submodules;
    }

    /// <summary>git config -f .gitmodules -z --get-regexp ^submodule\. → path → url.</summary>
    public static IReadOnlyDictionary<string, string> ParseSubmoduleUrls(string output)
    {
        var paths = new Dictionary<string, string>();
        var urls = new Dictionary<string, string>();
        foreach (var record in output.Split('\0', StringSplitOptions.RemoveEmptyEntries))
        {
            var newline = record.IndexOf('\n');
            if (newline <= 0)
            {
                continue;
            }

            var key = record[..newline];
            var value = record[(newline + 1)..];
            if (key.EndsWith(".path", StringComparison.Ordinal))
            {
                paths[key[..^".path".Length]] = value;
            }
            else if (key.EndsWith(".url", StringComparison.Ordinal))
            {
                urls[key[..^".url".Length]] = value;
            }
        }

        return paths.ToDictionary(entry => entry.Value, entry => urls.TryGetValue(entry.Key, out var url) ? url : "");
    }

    /// <summary>git worktree list --porcelain → worktrees (the first is the main one; current = the one at <paramref name="currentRoot"/>).</summary>
    public static IReadOnlyList<WorktreeInfo> ParseWorktrees(string output, string currentRoot)
    {
        var worktrees = new List<WorktreeInfo>();
        foreach (var block in output.Replace("\r", "").Split("\n\n", StringSplitOptions.RemoveEmptyEntries))
        {
            string? path = null, branch = null;
            var head = "";
            var locked = false;
            foreach (var line in block.Split('\n', StringSplitOptions.RemoveEmptyEntries))
            {
                if (line.StartsWith("worktree ", StringComparison.Ordinal))
                {
                    path = line["worktree ".Length..];
                }
                else if (line.StartsWith("HEAD ", StringComparison.Ordinal))
                {
                    head = line["HEAD ".Length..];
                }
                else if (line.StartsWith("branch ", StringComparison.Ordinal))
                {
                    var name = line["branch ".Length..];
                    branch = name.StartsWith("refs/heads/", StringComparison.Ordinal) ? name["refs/heads/".Length..] : name;
                }
                else if (line == "locked" || line.StartsWith("locked ", StringComparison.Ordinal))
                {
                    locked = true;
                }
            }

            if (path is null)
            {
                continue;
            }

            var fullPath = NormalizePath(path);
            worktrees.Add(new WorktreeInfo(fullPath, branch, head, worktrees.Count == 0, locked, SamePath(fullPath, currentRoot)));
        }

        return worktrees;
    }

    /// <summary>
    /// A path git printed ("C:/x/y") – or a folder the user named – as this system writes it: full, without a trailing separator; on macOS/Linux
    /// with every symbolic link resolved like git does (<see cref="RealPath"/>: /var/folders/… → /private/var/folders/…), so both spellings of
    /// one folder compare equal.
    /// </summary>
    public static string NormalizePath(string path)
    {
        try
        {
            return RealPath.Resolve(Path.TrimEndingDirectorySeparator(Path.GetFullPath(path)));
        }
        catch (Exception exception) when (exception is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return path;
        }
    }

    public static bool SamePath(string first, string second) =>
        string.Equals(NormalizePath(first), NormalizePath(second), OperatingSystem.IsWindows() || OperatingSystem.IsMacOS() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);

    // ---- changed files --------------------------------------------------------------------------------------------

    /// <summary>
    /// git diff-tree / diff --raw --numstat -z -M → the changed files with their counts (binary: -1). The raw records (":100644 100644 a b M\0path\0",
    /// renames with a second path) come first, the numstat records ("1\t2\tpath\0", renames "1\t2\t\0old\0new\0") after them.
    /// </summary>
    public static IReadOnlyList<FileChange> ParseRawNumstat(string output)
    {
        var tokens = output.Split('\0');
        var changes = new List<FileChange>();
        var counts = new Dictionary<string, (int Additions, int Deletions)>();
        for (var index = 0; index < tokens.Length; index++)
        {
            var token = tokens[index].TrimStart('\n');
            if (token.Length == 0)
            {
                continue;
            }

            if (token[0] == ':')
            {
                var status = token.Split(' ').LastOrDefault() ?? "M";
                var kind = KindOf(status[0]) ?? FileChangeKind.Modified;
                var path = index + 1 < tokens.Length ? tokens[++index] : "";
                string? oldPath = null;
                if (kind is FileChangeKind.Renamed or FileChangeKind.Copied && index + 1 < tokens.Length)
                {
                    oldPath = path;
                    path = tokens[++index];
                }

                changes.Add(new FileChange { Path = path, OldPath = oldPath, Kind = kind });
                continue;
            }

            var parts = token.Split('\t', 3);
            if (parts.Length < 3)
            {
                continue;
            }

            var target = parts[2];
            if (target.Length == 0 && index + 2 < tokens.Length)
            {
                index++; // the old path
                target = tokens[++index];
            }

            counts[target] = (Count(parts[0]), Count(parts[1]));
        }

        return changes.Select(change => counts.TryGetValue(change.Path, out var count) ? change with { Additions = count.Additions, Deletions = count.Deletions } : change).ToList();
    }

    /// <summary>git diff --numstat -z → path → counts (binary: -1).</summary>
    public static IReadOnlyDictionary<string, (int Additions, int Deletions)> ParseNumstat(string output)
    {
        var tokens = output.Split('\0');
        var counts = new Dictionary<string, (int, int)>();
        for (var index = 0; index < tokens.Length; index++)
        {
            var parts = tokens[index].TrimStart('\n').Split('\t', 3);
            if (parts.Length < 3)
            {
                continue;
            }

            var target = parts[2];
            if (target.Length == 0 && index + 2 < tokens.Length)
            {
                index++;
                target = tokens[++index];
            }

            counts[target] = (Count(parts[0]), Count(parts[1]));
        }

        return counts;
    }

    private static int Count(string text) => int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var number) ? number : -1;

    // ---- blame ----------------------------------------------------------------------------------------------------

    /// <summary>git blame --porcelain → one entry per line of the file.</summary>
    public static IReadOnlyList<BlameLine> ParseBlame(string output)
    {
        var lines = new List<BlameLine>();
        var commits = new Dictionary<string, (string Author, long Time, string Zone, string Summary)>();
        string? sha = null;
        var finalLine = 0;
        string author = "", zone = "+0000", summary = "";
        long time = 0;
        foreach (var raw in output.Split('\n'))
        {
            if (raw.Length == 0)
            {
                continue;
            }

            if (raw[0] == '\t')
            {
                if (sha is null)
                {
                    continue;
                }

                if (!commits.TryGetValue(sha, out var info))
                {
                    info = (author, time, zone, summary);
                    commits[sha] = info;
                }

                var text = raw[1..];
                if (text.EndsWith('\r'))
                {
                    text = text[..^1];
                }

                lines.Add(new BlameLine(finalLine, sha, info.Author, ToDate(info.Time, info.Zone), info.Summary, text));
                continue;
            }

            var header = HeaderLine().Match(raw);
            if (header.Success)
            {
                sha = header.Groups[1].Value;
                finalLine = int.Parse(header.Groups[2].Value, CultureInfo.InvariantCulture);
                if (!commits.ContainsKey(sha))
                {
                    author = "";
                    summary = "";
                    time = 0;
                    zone = "+0000";
                }

                continue;
            }

            var space = raw.IndexOf(' ');
            var key = space > 0 ? raw[..space] : raw;
            var value = space > 0 ? raw[(space + 1)..] : "";
            switch (key)
            {
                case "author":
                    author = value;
                    break;
                case "author-time":
                    long.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out time);
                    break;
                case "author-tz":
                    zone = value;
                    break;
                case "summary":
                    summary = value;
                    break;
            }
        }

        return lines;
    }

    [GeneratedRegex(@"^([0-9a-f]{40,64}) \d+ (\d+)(?: \d+)?$")]
    private static partial Regex HeaderLine();

    private static DateTimeOffset ToDate(long unixSeconds, string zone)
    {
        var offset = TimeSpan.Zero;
        if (zone.Length == 5 && int.TryParse(zone.AsSpan(1, 2), CultureInfo.InvariantCulture, out var hours) && int.TryParse(zone.AsSpan(3, 2), CultureInfo.InvariantCulture, out var minutes))
        {
            offset = new TimeSpan(hours, minutes, 0) * (zone[0] == '-' ? -1 : 1);
        }

        return DateTimeOffset.FromUnixTimeSeconds(unixSeconds).ToOffset(offset);
    }

    // ---- progress -------------------------------------------------------------------------------------------------

    /// <summary>"Receiving objects:  45% (450/1000), 1.2 MiB | 2 MiB/s" → (Receiving objects, 45); other lines keep only the text.</summary>
    public static GitProgress ParseProgress(string line)
    {
        var match = ProgressLine().Match(line);
        if (!match.Success)
        {
            return new GitProgress("", null, line);
        }

        int? percent = match.Groups[2].Success ? int.Parse(match.Groups[2].Value, CultureInfo.InvariantCulture) : null;
        return new GitProgress(match.Groups[1].Value.Trim(), percent, line);
    }

    [GeneratedRegex(@"^(?:remote:\s*)?([A-Za-z][A-Za-z ]*?):\s+(?:(\d{1,3})%|\d+)")]
    private static partial Regex ProgressLine();
}
