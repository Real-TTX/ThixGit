using System.Globalization;
using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Styling;
using MatDesktop;
using ThixGit.Controls;
using ThixGit.Core.Business;
using ThixGit.Core.Git;
using ThixGit.Core.Infrastructure;
using ThixGit.Views;

namespace ThixGit;

/// <summary>
/// The pictures of the diff, blame, file history, conflict editor and interactive rebase (owner B3), drawn from a real temporary git repository
/// built here with fixed authors and dates: <c>diff-unified</c>, <c>diff-split</c> (a change with marked words and a selected range),
/// <c>diff-binary</c>, <c>blame</c>, <c>file-history</c>, <c>conflict-editor</c> (diff3, two regions, one resolved), <c>interactive-rebase</c>
/// (reorder, squash, reword, drop) – each light and dark.
/// </summary>
internal static partial class Snapshot
{
    /// <summary>The pictures <see cref="DrawDiffAsync"/> writes, without the theme suffix.</summary>
    public static IReadOnlyList<string> DiffPictures { get; } =
        ["diff-unified", "diff-split", "diff-binary", "blame", "file-history", "conflict-editor", "interactive-rebase"];

    /// <summary>Every file <see cref="DrawDiffAsync"/> writes.</summary>
    public static IReadOnlyList<string> DiffFileNames { get; } = [.. DiffPictures.SelectMany(name => Themes.Select(theme => $"{name}-{theme}.png"))];

    /// <summary>Draws the diff pictures (light and dark) into <paramref name="folder"/>; returns the names written. Needs git.</summary>
    public static async Task<IReadOnlyList<string>> DrawDiffAsync(string folder)
    {
        Directory.CreateDirectory(folder);
        var report = new SnapshotReport();
        var previousTheme = Application.Current!.RequestedThemeVariant;
        using var repository = new DiffSampleRepository();
        await repository.BuildAsync();
        try
        {
            foreach (var theme in Themes)
            {
                Application.Current.RequestedThemeVariant = theme == "dark" ? ThemeVariant.Dark : ThemeVariant.Light;
                await DrawDiffPanesAsync(repository, folder, theme, report);
                await DrawConflictEditorAsync(repository, folder, theme, report);
                await DrawInteractiveRebaseAsync(repository, folder, theme, report);
            }
        }
        finally
        {
            Application.Current.RequestedThemeVariant = previousTheme;
        }

        return report.Written;
    }

    private static async Task DrawDiffPanesAsync(DiffSampleRepository repository, string folder, string theme, SnapshotReport report)
    {
        var pane = new DiffPane(repository.Root);
        var window = new Window { Width = 1180, Height = 720, Content = pane };
        window.Use(Window.BackgroundProperty, "Mat.Surface");
        window.Show();

        await pane.ShowAsync(new DiffRequest(DiffSource.WorkingTree, DiffSampleRepository.CodeFile), DiffActions.Stage | DiffActions.Discard);
        pane.Layout = DiffLayout.Unified;
        SelectChangedBlock(pane.DiffView, hunk: 1);
        Settle(window, waitLonger: true);
        Save(window, folder, $"diff-unified-{theme}.png", report);

        pane.Layout = DiffLayout.SideBySide;
        SelectChangedBlock(pane.DiffView, hunk: 1);
        Settle(window, waitLonger: true);
        Save(window, folder, $"diff-split-{theme}.png", report);
        pane.Layout = DiffLayout.Unified;

        await pane.ShowAsync(new DiffRequest(DiffSource.WorkingTree, DiffSampleRepository.BinaryFile), DiffActions.Stage | DiffActions.Discard);
        Settle(window, waitLonger: true);
        Save(window, folder, $"diff-binary-{theme}.png", report);

        await pane.ShowBlameAsync(DiffSampleRepository.CodeFile, "HEAD");
        Settle(window, waitLonger: true);
        Save(window, folder, $"blame-{theme}.png", report);

        await pane.ShowHistoryAsync(DiffSampleRepository.CodeFile);
        if (pane.HistoryView.Commits.Count > 1)
        {
            await pane.HistoryView.SelectAsync(pane.HistoryView.Commits[1].Sha);
        }

        Settle(window, waitLonger: true);
        Save(window, folder, $"file-history-{theme}.png", report);
        window.Close();
        Settle(window);
    }

    /// <summary>Selects the first block of removed and added lines of a hunk (the picture shows a selected range).</summary>
    private static void SelectChangedBlock(DiffView view, int hunk)
    {
        var lines = view.Diff?.Hunks.ElementAtOrDefault(hunk)?.Lines;
        if (lines is null)
        {
            return;
        }

        var first = -1;
        var last = -1;
        for (var index = 0; index < lines.Count; index++)
        {
            if (lines[index].Kind is DiffLineKind.Added or DiffLineKind.Removed)
            {
                first = first < 0 ? index : first;
                last = index;
            }
            else if (first >= 0)
            {
                break;
            }
        }

        if (first >= 0)
        {
            view.SelectLines(hunk, first, last);
            var header = view.Rows.ToList().FindIndex(row => row.Kind == DiffRowKind.HunkHeader && row.Hunk == hunk);
            view.ScrollToRow(Math.Max(0, header - 6));
        }
    }

    private static async Task DrawConflictEditorAsync(DiffSampleRepository repository, string folder, string theme, SnapshotReport report)
    {
        var window = Dialogs.ConflictEditorDialog.Create(repository.ConflictRoot, DiffSampleRepository.ConflictFile);
        await window.LoadAsync();
        window.Choose(0, ConflictChoice.Theirs);
        window.NextConflict();
        window.Show();
        Settle(window, waitLonger: true);
        Save(window, folder, $"conflict-editor-{theme}.png", report);
        window.Close();
        Settle(window);
    }

    private static async Task DrawInteractiveRebaseAsync(DiffSampleRepository repository, string folder, string theme, SnapshotReport report)
    {
        var window = Dialogs.InteractiveRebaseDialog.Create(repository.Root, repository.RebaseBase);
        await window.LoadAsync();
        // the plan: Ben's greeting, Clara's change reworded, the logo, the README typo moved up and squashed into it, the phrases dropped
        window.Move(4, 3);
        await window.SetActionAsync(1, RebaseAction.Reword);
        window.SetMessage(1, "Namen aus der Konfiguration lesen\n\nOhne Eintrag begrüßt der Begrüßer die ganze Welt.");
        await window.SetActionAsync(3, RebaseAction.Squash);
        await window.SetActionAsync(4, RebaseAction.Drop);
        window.Show();
        Settle(window, waitLonger: true);
        Save(window, folder, $"interactive-rebase-{theme}.png", report);
        window.Close();
        Settle(window);
    }

    /// <summary>
    /// The repository of the diff pictures, built with git commands in a temporary folder (own global config, fixed authors and dates): a C#
    /// class changed by four people over November 2026, a binary logo, an uncommitted change of both; next to it a second repository stopped in
    /// a merge with two diff3 conflicts.
    /// </summary>
    private sealed class DiffSampleRepository : IDisposable
    {
        public const string CodeFile = "src/Greeter.cs";
        public const string BinaryFile = "assets/logo.png";
        public const string ConflictFile = "src/Settings.cs";

        private readonly string _base = Path.Combine(Path.GetTempPath(), "thixgit-snapshot-diff-" + Guid.NewGuid().ToString("N")[..8]);
        private (string Name, string Email) _author = ("Anna Berger", "anna@example.com");
        private DateTimeOffset _date = new(2026, 11, 2, 9, 14, 0, TimeSpan.FromHours(1));
        private Func<IReadOnlyDictionary<string, string>>? _previousEnvironment;

        public string Root => Path.Combine(_base, "thixgit-demo");

        public string ConflictRoot => Path.Combine(_base, "konflikt");

        /// <summary>The first commit: the base of the interactive rebase.</summary>
        public string RebaseBase { get; private set; } = "";

        public async Task BuildAsync()
        {
            Directory.CreateDirectory(Path.Combine(_base, "home"));
            await File.WriteAllTextAsync(Path.Combine(_base, "home", ".gitconfig"),
                "[core]\n\tautocrlf = false\n[init]\n\tdefaultBranch = main\n[commit]\n\tgpgsign = false\n[safe]\n\tdirectory = *\n");
            _previousEnvironment = GitCli.EnvironmentForTests;
            GitCli.EnvironmentForTests = Environment;

            await Git(_base, "init", "-q", "-b", "main", Root);
            Write(Root, CodeFile, Greeter(1));
            Write(Root, "README.md", "# Begrüßer\n\nBegrüßt Menschen beim Start.\n");
            WriteBytes(Root, BinaryFile, 1);
            RebaseBase = await Commit(Root, "Erste Version des Begrüßers", ("Anna Berger", "anna@example.com"), new DateTimeOffset(2026, 11, 2, 9, 14, 0, TimeSpan.FromHours(1)));
            Write(Root, CodeFile, Greeter(2));
            await Commit(Root, "Begrüßung mit Tageszeit", ("Ben Krüger", "ben@example.com"), new DateTimeOffset(2026, 11, 9, 16, 40, 0, TimeSpan.FromHours(1)));
            Write(Root, CodeFile, Greeter(3));
            await Commit(Root, "Namen aus der Konfiguration lesen", ("Clara Weiß", "clara@example.com"), new DateTimeOffset(2026, 11, 16, 11, 5, 0, TimeSpan.FromHours(1)));
            WriteBytes(Root, BinaryFile, 2);
            Write(Root, "README.md", "# Begrüßer\n\nBegrüßt Menschen beim Start – morgens, mittags und abends.\n");
            await Commit(Root, "Logo aktualisiert", ("Anna Berger", "anna@example.com"), new DateTimeOffset(2026, 11, 23, 10, 30, 0, TimeSpan.FromHours(1)));
            Write(Root, CodeFile, Greeter(4));
            Write(Root, "src/Phrases.cs", "namespace Demo;\n\npublic static class Phrases\n{\n    public static string ForHour(int hour) => hour < 12 ? \"Guten Morgen\" : hour < 18 ? \"Guten Tag\" : \"Guten Abend\";\n}\n");
            await Commit(Root, "Grußformeln in eigene Klasse", ("David Sommer", "david@example.com"), new DateTimeOffset(2026, 11, 27, 14, 2, 0, TimeSpan.FromHours(1)));
            Write(Root, "README.md", "# Begrüßer\n\nBegrüßt Menschen beim Start – morgens, mittags und abends.\n\nStarte ihn mit `dotnet run`.\n");
            await Commit(Root, "Tippfehler in der README", ("Ben Krüger", "ben@example.com"), new DateTimeOffset(2026, 11, 29, 8, 51, 0, TimeSpan.FromHours(1)));

            // the uncommitted change: words changed in place, lines added
            Write(Root, CodeFile, Greeter(5));
            WriteBytes(Root, BinaryFile, 3);

            await BuildConflictAsync();
        }

        private async Task BuildConflictAsync()
        {
            await Git(_base, "init", "-q", "-b", "main", ConflictRoot);
            Write(ConflictRoot, ConflictFile, Settings("8080", "\"localhost\"", "\"Hallo\""));
            await Commit(ConflictRoot, "Einstellungen angelegt", ("Anna Berger", "anna@example.com"), new DateTimeOffset(2026, 11, 20, 9, 0, 0, TimeSpan.FromHours(1)));
            await Git(ConflictRoot, "checkout", "-q", "-b", "feature/config");
            Write(ConflictRoot, ConflictFile, Settings("9000", "\"demo.local\"", "\"Servus\""));
            await Commit(ConflictRoot, "Port und Gruß für die Demo", ("Ben Krüger", "ben@example.com"), new DateTimeOffset(2026, 11, 24, 15, 0, 0, TimeSpan.FromHours(1)));
            await Git(ConflictRoot, "checkout", "-q", "main");
            Write(ConflictRoot, ConflictFile, Settings("8081", "\"0.0.0.0\"", "\"Hallo zusammen\""));
            await Commit(ConflictRoot, "Auf allen Adressen lauschen", ("Clara Weiß", "clara@example.com"), new DateTimeOffset(2026, 11, 26, 10, 0, 0, TimeSpan.FromHours(1)));
            await GitCli.RunAsync(ConflictRoot, ["-c", "merge.conflictStyle=diff3", "merge", "--no-edit", "feature/config"], new GitRunOptions { Check = false });
        }

        public void Dispose()
        {
            GitCli.EnvironmentForTests = _previousEnvironment;
            try
            {
                foreach (var file in Directory.EnumerateFiles(_base, "*", SearchOption.AllDirectories))
                {
                    File.SetAttributes(file, FileAttributes.Normal);
                }

                Directory.Delete(_base, recursive: true);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
            }
        }

        private IReadOnlyDictionary<string, string> Environment()
        {
            var date = _date.ToString("yyyy-MM-ddTHH:mm:sszzz", CultureInfo.InvariantCulture);
            return new Dictionary<string, string>
            {
                ["GIT_CONFIG_GLOBAL"] = Path.Combine(_base, "home", ".gitconfig"),
                ["GIT_CONFIG_NOSYSTEM"] = "1",
                ["HOME"] = Path.Combine(_base, "home"),
                ["GIT_AUTHOR_NAME"] = _author.Name,
                ["GIT_AUTHOR_EMAIL"] = _author.Email,
                ["GIT_AUTHOR_DATE"] = date,
                ["GIT_COMMITTER_NAME"] = _author.Name,
                ["GIT_COMMITTER_EMAIL"] = _author.Email,
                ["GIT_COMMITTER_DATE"] = date,
            };
        }

        private async Task<string> Commit(string root, string message, (string Name, string Email) author, DateTimeOffset date)
        {
            _author = author;
            _date = date;
            await Git(root, "add", "-A");
            await Git(root, "commit", "-q", "-m", message);
            return (await GitCli.RunAsync(root, ["rev-parse", "HEAD"])).Output.Trim();
        }

        private static Task<GitResult> Git(string root, params string[] arguments) => GitCli.RunAsync(root, arguments);

        private static void Write(string root, string path, string content)
        {
            var full = Path.Combine(root, path);
            Directory.CreateDirectory(Path.GetDirectoryName(full)!);
            File.WriteAllText(full, content, new UTF8Encoding(false));
        }

        /// <summary>A small "PNG" (its signature and some bytes with zeros: binary for git).</summary>
        private static void WriteBytes(string root, string path, int version)
        {
            var full = Path.Combine(root, path);
            Directory.CreateDirectory(Path.GetDirectoryName(full)!);
            var bytes = new byte[512];
            byte[] signature = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];
            signature.CopyTo(bytes, 0);
            for (var index = 8; index < bytes.Length; index++)
            {
                bytes[index] = (byte)((index * 31 + version * 17) % 7 == 0 ? 0 : (index * version) % 251);
            }

            File.WriteAllBytes(full, bytes);
        }

        private static string Settings(string port, string host, string greeting) => $$"""
            namespace Demo;

            public static class Settings
            {
                public const int Port = {{port}};
                public const string Host = {{host}};

                public static TimeSpan Timeout => TimeSpan.FromSeconds(30);

                public static int Retries => 3;

                public static string Greeting => {{greeting}};
            }

            """.Replace("\r\n", "\n", StringComparison.Ordinal);

        /// <summary>The class in its versions: 1 first, 2 time of day, 3 configuration, 4 phrases (HEAD), 5 the uncommitted change.</summary>
        private static string Greeter(int version)
        {
            var field = version >= 5 ? "_displayName" : "_name";
            var lines = new List<string>
            {
                "namespace Demo;",
                "",
                "/// <summary>Begrüßt Menschen beim Start.</summary>",
                "public sealed class Greeter",
                "{",
                $"    private readonly string {field};",
            };
            if (version >= 4)
            {
                lines.Add("    private readonly TextWriter _output;");
            }

            lines.Add("");
            lines.Add(version >= 4 ? "    public Greeter(string name, TextWriter? output = null)" : "    public Greeter(string name)");
            lines.Add("    {");
            lines.Add(version >= 5 ? "        _displayName = name.Trim();" : "        _name = name;");
            if (version >= 4)
            {
                lines.Add("        _output = output ?? Console.Out;");
            }

            lines.Add("    }");
            lines.Add("");
            if (version >= 3)
            {
                lines.Add("    public static Greeter FromConfig(IConfiguration config) => new(config[\"Name\"] ?? \"Welt\");");
                lines.Add("");
            }

            lines.Add("    /// <summary>Der Name, so wie er begrüßt wird.</summary>");
            lines.Add($"    public string Name => {field};");
            lines.Add("");
            lines.Add("    /// <summary>Die Anzahl der Begrüßungen seit dem Start.</summary>");
            lines.Add("    public int Count { get; private set; }");
            lines.Add("");
            lines.Add("    /// <summary>Die Sprache der Grußformeln.</summary>");
            lines.Add("    public string Language { get; init; } = \"de\";");
            lines.Add("");
            if (version == 1)
            {
                lines.Add("    public string Greet()");
                lines.Add("    {");
                lines.Add("        Count++;");
                lines.Add("        return \"Hallo \" + _name + \"!\";");
                lines.Add("    }");
            }
            else
            {
                lines.Add("    public string Greet(DateTime now)");
                lines.Add("    {");
                lines.Add("        Count++;");
                if (version == 2 || version == 3)
                {
                    lines.Add("        var part = now.Hour < 12 ? \"Guten Morgen\" : now.Hour < 18 ? \"Guten Tag\" : \"Guten Abend\";");
                    lines.Add("        return part + \", \" + _name + \"!\";");
                }
                else if (version == 4)
                {
                    lines.Add("        return Phrases.ForHour(now.Hour) + \", \" + _name + \"!\";");
                }
                else
                {
                    lines.Add("        var phrase = Phrases.ForHour(now.Hour);");
                    lines.Add("        return Language == \"de\" ? $\"{phrase}, {_displayName}!\" : $\"Hello, {_displayName}!\";");
                }

                lines.Add("    }");
            }

            lines.Add("");
            lines.Add("    public void Print()");
            lines.Add("    {");
            var call = version == 1 ? "Greet()" : "Greet(DateTime.Now)";
            lines.Add(version >= 4 ? $"        _output.WriteLine({call});" : $"        Console.WriteLine({call});");
            if (version >= 5)
            {
                lines.Add("        _output.Flush();");
            }

            lines.Add("    }");
            lines.Add("}");
            return string.Join("\n", lines) + "\n";
        }
    }
}
