using System.Security.Cryptography;
using System.Text;
using ThixGit.Core.Git;
using ThixGit.Core.Graph;

namespace ThixGit.Controls.Graph;

/// <summary>
/// A made-up repository for the picture "graph-demo" of the snapshots and the tests of <see cref="CommitGraphView"/>: a main line with merged
/// feature branches, a hotfix, a branch still open on the remote, tags, the current branch with its upstream and the WIP row on top.
/// </summary>
internal static class GraphSampleData
{
    private static readonly string[] Authors = ["Anna Berg", "Jonas Keller", "Mira Schulz", "Paul Wagner", "Lena Öztürk"];

    /// <summary>The history of the demo, laid out with its WIP row (HEAD = feature/graph).</summary>
    public static IReadOnlyList<GraphEntry> Create(DateTimeOffset now)
    {
        // sha, parents, author, subject, minutes ago, labels – newest first, in topological order
        var commits = new (string Sha, string[] Parents, int Author, string Subject, int MinutesAgo, GraphRefLabel[] Refs)[]
        {
            ("m9", ["m8", "l2"], 0, "Merge branch 'feature/login': Anmeldung mit E-Mail", 25,
                [new("main", RefKind.LocalBranch, false, false), new("origin/main", RefKind.RemoteBranch, false, true), new("v0.3.0", RefKind.Tag, false, false)]),
            ("g3", ["g2"], 1, "Graph: weiche Kurven zwischen den Lanes", 130,
                [new("feature/graph", RefKind.LocalBranch, true, false), new("origin/feature/graph", RefKind.RemoteBranch, false, true)]),
            ("l2", ["l1"], 2, "Anmeldung: Fehlermeldungen auf Deutsch", 300, [new("origin/feature/login", RefKind.RemoteBranch, false, false)]),
            ("g2", ["g1"], 1, "Graph: Knoten mit den Initialen der Autoren", 26 * 60, []),
            ("m8", ["m7"], 3, "README: Bildschirmfotos aktualisiert", 30 * 60, []),
            ("l1", ["m7"], 2, "Anmeldung per E-Mail und Passwort", 2 * 24 * 60, []),
            ("g1", ["m6"], 1, "Graph: erste Lanes, Farben aus der Datenpalette", 3 * 24 * 60, []),
            ("m7", ["m6"], 4, "Abhängigkeiten aktualisiert (Avalonia 11.3)", 4 * 24 * 60, [new("v0.2.1", RefKind.Tag, false, false)]),
            ("m6", ["m5", "h1"], 0, "Merge branch 'hotfix/start-crash'", 6 * 24 * 60, []),
            ("h1", ["m5"], 3, "Absturz beim Start ohne Netzwerk behoben", 6 * 24 * 60 + 90,
                [new("hotfix/start-crash", RefKind.LocalBranch, false, false), new("stash@{0}", RefKind.Stash, false, false)]),
            ("m5", ["m4"], 4, "Einstellungen: Darstellung hell und dunkel", 10 * 24 * 60, []),
            ("m4", ["m3", "d2"], 0, "Merge branch 'docs/concept'", 14 * 24 * 60, [new("v0.2.0", RefKind.Tag, false, false)]),
            ("d2", ["d1"], 2, "Konzept: Seitenleiste und Staging-Bereich", 15 * 24 * 60, []),
            ("d1", ["m2"], 2, "Konzept: erster Entwurf", 16 * 24 * 60, []),
            ("m3", ["m2"], 3, "Tray-Menü mit Status und Beenden", 20 * 24 * 60, []),
            ("m2", ["m1"], 0, "Setup-Assistent für Windows", 40 * 24 * 60, []),
            ("m1", [], 0, "Erster Commit", 400 * 24 * 60, []),
        };

        var shas = commits.ToDictionary(commit => commit.Sha, commit => Sha(commit.Sha));
        var graphCommits = commits.Select(commit => new GraphCommit(shas[commit.Sha], commit.Parents.Select(parent => shas[parent]).ToArray())).ToList();
        var rows = GraphLayout.Build(graphCommits, shas["g3"]);
        var entries = new List<GraphEntry>(rows.Count)
        {
            new() { Row = rows[0], IsWorkInProgress = true, WorkInProgressText = "// WIP   ✎ 3   + 1   − 2" },
        };
        for (var index = 0; index < commits.Length; index++)
        {
            var commit = commits[index];
            var author = Authors[commit.Author];
            var signature = new GitSignature(author, Email(author), now.AddMinutes(-commit.MinutesAgo));
            entries.Add(new GraphEntry
            {
                Row = rows[index + 1],
                Commit = new CommitInfo
                {
                    Sha = shas[commit.Sha],
                    Parents = graphCommits[index].Parents,
                    Author = signature,
                    Committer = signature,
                    Subject = commit.Subject,
                },
                Refs = commit.Refs,
            });
        }

        return entries;
    }

    /// <summary>A long generated history (main line with feature branches) for the tests of speed and scrolling.</summary>
    public static IReadOnlyList<GraphEntry> Generate(int count, DateTimeOffset now)
    {
        var commits = new List<GraphCommit>(count);
        var main = 0;
        while (commits.Count < count - 1)
        {
            if (main % 4 == 0)
            {
                var length = 1 + main % 3;
                commits.Add(new GraphCommit($"m{main}", [$"m{main + 1}", $"f{main}-0"]));
                for (var step = 0; step < length && commits.Count < count - 1; step++)
                {
                    commits.Add(new GraphCommit($"f{main}-{step}", [step + 1 < length ? $"f{main}-{step + 1}" : $"m{main + 1 + main % 5}"]));
                }
            }
            else
            {
                commits.Add(new GraphCommit($"m{main}", [$"m{main + 1}"]));
            }

            main++;
        }

        commits.Add(new GraphCommit($"m{main}", []));
        var rows = GraphLayout.Build(commits);
        var entries = new GraphEntry[rows.Count];
        for (var index = 0; index < rows.Count; index++)
        {
            var author = Authors[index % Authors.Length];
            var signature = new GitSignature(author, Email(author), now.AddMinutes(-7 * index));
            entries[index] = new GraphEntry
            {
                Row = rows[index],
                Commit = new CommitInfo { Sha = commits[index].Sha, Parents = commits[index].Parents, Author = signature, Committer = signature, Subject = $"Änderung {count - index}" },
                Refs = index % 50 == 0 ? [new GraphRefLabel($"branch-{index}", RefKind.LocalBranch, index == 0, false)] : [],
            };
        }

        return entries;
    }

    /// <summary>A sha that looks real (SHA-1 of the name), the same on every run.</summary>
    private static string Sha(string name) => Convert.ToHexString(SHA1.HashData(Encoding.UTF8.GetBytes("thixgit-demo:" + name))).ToLowerInvariant();

    private static string Email(string author) => author.Split(' ')[0].ToLowerInvariant() + "@example.com";
}
