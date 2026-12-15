using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Styling;
using MatDesktop;
using ThixGit.Core.Business;
using ThixGit.Core.Git;
using ThixGit.Core.Infrastructure;
using ThixGit.Core.Models;
using ThixGit.Views;

namespace ThixGit;

/// <summary>
/// The pictures of the repository view (B2): a real repository built with git in a temporary folder – fixed authors and dates, branches
/// main, feature/login, fix/header, a merge, tags, a stash, a bare "origin" with main one ahead and one behind, a dirty working tree – drawn
/// as repo-graph (a commit selected, its details), repo-wip (the staging panel with a message), repo-merge-conflict (the banner, the
/// conflicted files) and the dialogs Branch, Tag, Push, Reset, Stash, Pull Request; light and dark.
/// </summary>
internal static partial class Snapshot
{
    /// <summary>Every file <see cref="DrawRepositoryViewAsync"/> writes.</summary>
    public static IReadOnlyList<string> RepositoryViewFileNames { get; } =
    [
        .. new[]
        {
            "repo-graph", "repo-wip", "repo-merge-conflict", "dialog-branch", "dialog-tag", "dialog-push", "dialog-reset", "dialog-stash",
            "dialog-pull-request",
        }.SelectMany(name => new[] { $"{name}-light.png", $"{name}-dark.png" }),
    ];

    /// <summary>Draws the repository view and its dialogs in light and dark into <paramref name="folder"/>; returns the files written.</summary>
    public static async Task<IReadOnlyList<string>> DrawRepositoryViewAsync(string folder)
    {
        Directory.CreateDirectory(folder);
        var written = new List<string>();
        var previousTheme = Application.Current!.RequestedThemeVariant;
        var sample = new RepositoryViewSample();
        try
        {
            var root = await sample.BuildAsync();
            var view = new RepositoryView(root, null);
            var window = new Window { Width = 1360, Height = 820, Content = view };
            window.Use(Window.BackgroundProperty, "Mat.Surface");
            window.Show();
            await view.Loading;
            Settle(window, waitLonger: true);

            foreach (var theme in Themes)
            {
                Application.Current.RequestedThemeVariant = theme == "dark" ? ThemeVariant.Dark : ThemeVariant.Light;

                // the graph with a commit selected and its details at the right
                view.SelectCommit(sample.DetailsSha);
                await Settled(window, view);
                written.Add(SaveTo(window, folder, $"repo-graph-{theme}.png"));

                // the WIP row: staged and unstaged files, a message being written
                view.SelectWorkInProgress();
                view.StagingPanel.SummaryBox.Text = "Kopfzeile: Suche rechts ausrichten";
                view.StagingPanel.DescriptionBox.Text = "Auf schmalen Fenstern rutscht das Suchfeld unter das Logo.\nJetzt steht es rechts neben der Navigation.";
                await Settled(window, view);
                written.Add(SaveTo(window, folder, $"repo-wip-{theme}.png"));
                view.StagingPanel.ClearMessage();

                written.AddRange(DrawDialogs(view, sample, folder, theme));
            }

            // the merge of fix/header into main runs into a conflict in src/header.css
            await sample.StartConflictingMergeAsync();
            await view.RefreshAsync();
            view.SelectWorkInProgress();
            foreach (var theme in Themes)
            {
                Application.Current.RequestedThemeVariant = theme == "dark" ? ThemeVariant.Dark : ThemeVariant.Light;
                await Settled(window, view);
                written.Add(SaveTo(window, folder, $"repo-merge-conflict-{theme}.png"));
            }

            view.Detach();
            window.Close();
            Settle(window);
        }
        finally
        {
            Application.Current.RequestedThemeVariant = previousTheme;
            sample.Dispose();
        }

        return written;
    }

    private static IEnumerable<string> DrawDialogs(RepositoryView view, RepositoryViewSample sample, string folder, string theme)
    {
        var commit = view.Commits.First(item => item.Sha == sample.DetailsSha);
        var label = $"{commit.ShortSha} „{commit.Subject}“";
        var remotes = view.Remotes.Select(remote => remote.Name).ToList();
        var locals = view.Refs.Where(item => item.Kind == RefKind.LocalBranch).Select(item => item.Name).ToList();

        var branch = new Dialogs.BranchDialog(view.Root, commit.Sha, label, locals);
        branch.NameBox.Text = "feature/suche";
        yield return DrawDialog(branch, folder, $"dialog-branch-{theme}.png");

        var tag = new Dialogs.TagDialog(view.Root, commit.Sha, label, remotes);
        tag.NameBox.Text = "v0.3.0";
        tag.MessageBox.Text = "Anmeldung mit E-Mail und Passwort";
        tag.PushBox.IsChecked = true;
        yield return DrawDialog(tag, folder, $"dialog-tag-{theme}.png");

        var push = new Dialogs.PushDialog(view.Root, remotes, "fix/header", null);
        push.ForceBox.IsChecked = true;
        yield return DrawDialog(push, folder, $"dialog-push-{theme}.png");

        var reset = new Dialogs.ResetDialog(view.Root, commit.Sha, label, view.CurrentBranch);
        yield return DrawDialog(reset, folder, $"dialog-reset-{theme}.png");

        var stash = new Dialogs.StashDialog(view.Root, 3);
        stash.MessageBox.Text = "Halbfertige Suche";
        yield return DrawDialog(stash, folder, $"dialog-stash-{theme}.png");

        var account = new HostingAccount { Name = "GitHub (Anna)", Kind = HostingKind.GitHub, UserName = "anna-berger" };
        var hosted = new HostedRepository(account, "anna-berger", "atlas-web");
        var pull = new Dialogs.PullRequestDialog(view.Root, hosted, ["main", "feature/login", "fix/header"], "feature/login", "main", "Anmeldung: Passwort vergessen");
        pull.DescriptionBox.Text = "Fügt „Passwort vergessen“ zur Anmeldung hinzu.\n\nTesten: Abmelden, auf „Passwort vergessen“ klicken, Mail prüfen.";
        yield return DrawDialog(pull, folder, $"dialog-pull-request-{theme}.png");
    }

    private static string DrawDialog(Window dialog, string folder, string file)
    {
        dialog.Show();
        Settle(dialog, waitLonger: true);
        var name = SaveTo(dialog, folder, file);
        dialog.Close();
        Settle(dialog);
        return name;
    }

    /// <summary>Lets the view finish what it loads (details, refreshes after the watcher) and the layout settle.</summary>
    private static async Task Settled(Window window, RepositoryView view)
    {
        for (var round = 0; round < 3; round++)
        {
            Settle(window, waitLonger: true);
            await view.RefreshAsync();
        }

        Settle(window, waitLonger: true);
    }

    private static string SaveTo(TopLevel topLevel, string folder, string name)
    {
        var report = new SnapshotReport();
        Save(topLevel, folder, name, report);
        return name;
    }

    /// <summary>
    /// The sample repository "atlas-web": real git in a temporary folder with an isolated configuration (never the person's), five authors
    /// and fixed dates in the two weeks before the snapshot moment.
    /// </summary>
    private sealed class RepositoryViewSample : IDisposable
    {
        private static readonly (string Name, string Email)[] People =
        [
            ("Anna Berger", "anna@example.com"), ("Jonas Keller", "jonas@example.com"), ("Mira Schulz", "mira@example.com"),
            ("Paul Wagner", "paul@example.com"), ("Lena Öztürk", "lena@example.com"),
        ];

        private readonly string _base = Path.Combine(Path.GetTempPath(), "thixgit-snapshot-" + Guid.NewGuid().ToString("N")[..8]);
        private (string Name, string Email) _author = People[0];
        private DateTimeOffset _clock = Moment.AddDays(-6).AddHours(-4);
        private string _root = "";

        /// <summary>The commit the details picture shows ("Anmeldeformular" with a body).</summary>
        public string DetailsSha { get; private set; } = "";

        public async Task<string> BuildAsync()
        {
            Directory.CreateDirectory(Path.Combine(_base, "home"));
            var config = Path.Combine(_base, "home", ".gitconfig");
            await File.WriteAllTextAsync(config,
                "[init]\n\tdefaultBranch = main\n[core]\n\tautocrlf = false\n\tfsmonitor = false\n[commit]\n\tgpgsign = false\n[tag]\n\tgpgsign = false\n"
                + "[protocol \"file\"]\n\tallow = always\n[safe]\n\tdirectory = *\n[user]\n\tname = Anna Berger\n\temail = anna@example.com\n");
            GitCli.EnvironmentForTests = () =>
            {
                var date = _clock.ToString("yyyy-MM-ddTHH:mm:sszzz", CultureInfo.InvariantCulture);
                return new Dictionary<string, string>
                {
                    ["GIT_CONFIG_GLOBAL"] = config,
                    ["GIT_CONFIG_NOSYSTEM"] = "1",
                    ["HOME"] = Path.Combine(_base, "home"),
                    ["GIT_AUTHOR_NAME"] = _author.Name,
                    ["GIT_AUTHOR_EMAIL"] = _author.Email,
                    ["GIT_AUTHOR_DATE"] = date,
                    ["GIT_COMMITTER_NAME"] = _author.Name,
                    ["GIT_COMMITTER_EMAIL"] = _author.Email,
                    ["GIT_COMMITTER_DATE"] = date,
                };
            };

            var origin = Path.Combine(_base, "origin.git");
            Directory.CreateDirectory(origin);
            await Git(origin, "init", "--bare", "-b", "main");
            _root = await GitService.InitAsync(Path.Combine(_base, "atlas-web"));
            await GitService.AddRemoteAsync(_root, "origin", new Uri(origin).AbsoluteUri);

            await Commit(0, "Projektgerüst", ("README.md", "# Atlas Web\n\nDie Website von Atlas.\n"), ("package.json", "{\n  \"name\": \"atlas-web\",\n  \"version\": \"0.1.0\"\n}\n"),
                ("src/index.html", "<!doctype html>\n<html lang=\"de\">\n<body>\n  <main></main>\n</body>\n</html>\n"));
            await Commit(0, "Startseite mit Kopfzeile", ("src/header.css", ".header {\n  display: flex;\n  gap: 16px;\n}\n"),
                ("src/index.html", "<!doctype html>\n<html lang=\"de\">\n<body>\n  <header class=\"header\"></header>\n  <main></main>\n</body>\n</html>\n"));
            await Commit(3, "Build mit Vite eingerichtet", ("vite.config.js", "export default { root: 'src' };\n"));
            await Git(_root, "tag", "-a", "v0.1", "-m", "Erste Vorschau");

            await GitService.CreateBranchAsync(_root, "feature/login", "HEAD", checkout: true);
            DetailsSha = await Commit(2, "Anmeldeformular\n\nE-Mail und Passwort, die Fehler erscheinen direkt am Feld.\nDer Knopf bleibt gesperrt, bis beides ausgefüllt ist.",
                ("src/login.js", "export function login(form) {\n  return fetch('/api/login', { method: 'POST', body: new FormData(form) });\n}\n"),
                ("src/login.html", "<form id=\"login\">\n  <input name=\"email\" type=\"email\">\n  <input name=\"password\" type=\"password\">\n</form>\n"));
            await Commit(2, "Fehlermeldungen auf Deutsch", ("src/messages.de.json", "{\n  \"login.failed\": \"Anmeldung fehlgeschlagen\"\n}\n"));
            await GitService.CheckoutAsync(_root, "main");
            await Commit(4, "Abhängigkeiten aktualisiert", ("package.json", "{\n  \"name\": \"atlas-web\",\n  \"version\": \"0.1.1\",\n  \"devDependencies\": { \"vite\": \"^6.0.0\" }\n}\n"));
            Tick(0);
            await Git(_root, "merge", "--no-ff", "-m", "Merge branch 'feature/login'", "feature/login");
            await Git(_root, "tag", "-a", "v0.2", "-m", "Anmeldung");

            await GitService.CreateBranchAsync(_root, "fix/header", "HEAD", checkout: true);
            await Commit(1, "Kopfzeile auf Mobilgeräten repariert", ("src/header.css", ".header {\n  display: flex;\n  flex-wrap: wrap;\n  gap: 12px;\n}\n"));
            await GitService.CheckoutAsync(_root, "feature/login");
            await Commit(2, "Passwort vergessen", ("src/login.js", "export function login(form) {\n  return fetch('/api/login', { method: 'POST', body: new FormData(form) });\n}\n\nexport function forgot(email) {\n  return fetch('/api/forgot', { method: 'POST', body: email });\n}\n"));
            await GitService.CheckoutAsync(_root, "main");
            await Commit(3, "Footer mit Impressum", ("src/footer.html", "<footer>\n  <a href=\"/impressum\">Impressum</a>\n</footer>\n"));
            await Git(_root, "push", "-u", "origin", "main", "feature/login");

            // someone else pushes to main: main is one behind origin/main, then one ahead with a local commit
            var other = Path.Combine(_base, "other");
            await Git(_base, "clone", new Uri(origin).AbsoluteUri, other);
            _author = People[4];
            await Commit(other, 4, "Übersetzungen ergänzt", ("src/messages.de.json", "{\n  \"login.failed\": \"Anmeldung fehlgeschlagen\",\n  \"login.forgot\": \"Passwort vergessen?\"\n}\n"));
            await Git(other, "push", "origin", "main");
            await Git(_root, "fetch", "origin");
            await Commit(0, "Suche in der Kopfzeile", ("src/header.css", ".header {\n  display: flex;\n  gap: 20px;\n}\n\n.header .search {\n  margin-left: auto;\n}\n"));

            // a stash, then a working tree with changes: one staged, one changed, one new file
            await File.WriteAllTextAsync(Path.Combine(_root, "src", "index.html"), "<!doctype html>\n<html lang=\"de\">\n<body class=\"fade-in\">\n  <header class=\"header\"></header>\n  <main></main>\n</body>\n</html>\n");
            Tick(0);
            await GitService.StashAsync(_root, "Halbfertige Animation", includeUntracked: false);
            await File.WriteAllTextAsync(Path.Combine(_root, "src", "login.js"), "export function login(form) {\n  const data = new FormData(form);\n  return fetch('/api/login', { method: 'POST', body: data });\n}\n");
            await GitService.StageAsync(_root, ["src/login.js"]);
            await File.WriteAllTextAsync(Path.Combine(_root, "src", "header.css"), ".header {\n  display: flex;\n  align-items: center;\n  gap: 20px;\n}\n\n.header .search {\n  margin-left: auto;\n  width: 240px;\n}\n");
            Directory.CreateDirectory(Path.Combine(_root, "docs"));
            await File.WriteAllTextAsync(Path.Combine(_root, "docs", "suche.md"), "# Suche\n\nWie die Suche in der Kopfzeile funktioniert.\n");
            _clock = Moment.AddMinutes(-20);
            return _root;
        }

        /// <summary>Puts the working tree aside and merges fix/header into main: both changed src/header.css.</summary>
        public async Task StartConflictingMergeAsync()
        {
            _author = People[0];
            await GitService.StashAsync(_root, "Kopfzeile: Suche ausrichten", includeUntracked: true);
            await GitService.MergeAsync(_root, new MergeRequest("fix/header"));
        }

        private void Tick(int person)
        {
            _author = People[person];
            _clock = _clock.AddHours(5).AddMinutes(13 * (person + 1));
        }

        private Task<string> Commit(int person, string message, params (string Path, string Content)[] files) => Commit(_root, person, message, files);

        private async Task<string> Commit(string root, int person, string message, params (string Path, string Content)[] files)
        {
            foreach (var (path, content) in files)
            {
                var full = Path.Combine(root, path.Replace('/', Path.DirectorySeparatorChar));
                Directory.CreateDirectory(Path.GetDirectoryName(full)!);
                await File.WriteAllTextAsync(full, content);
            }

            Tick(person);
            await GitService.StageAllAsync(root);
            return await GitService.CreateCommitAsync(root, new CommitRequest(message));
        }

        private static async Task Git(string folder, params string[] arguments) => await GitCli.RunAsync(folder, arguments);

        public void Dispose()
        {
            GitCli.EnvironmentForTests = null;
            if (_root.Length > 0)
            {
                UndoService.Clear(_root);
            }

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
                // the temp folder cleans itself
            }
        }
    }
}
