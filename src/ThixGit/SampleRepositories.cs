using System.Globalization;
using System.Net;
using System.Text;
using ThixGit.Core.Business;
using ThixGit.Core.Git;
using ThixGit.Core.Infrastructure;
using ThixGit.Core.Models;

namespace ThixGit;

/// <summary>
/// The one sample of every snapshot picture: real git repositories built with git commands in a folder of the snapshot's data folder (an
/// isolated global config – never the person's –, fixed authors, dates relative to <see cref="Snapshot.Moment"/>), and the list, profiles and
/// accounts that point at them (<see cref="RegisterAsync"/>). The folders show as C:\Users\Anna\Source\… and C:\Users\Anna\Git\…
/// (<see cref="Display"/>). Two Projektordner: "Source" (atlas-web, begruesser, konflikt – added by its scan) and "Kunden" (AutoAdd off: its
/// shop-api found in the background but not taken in).
/// <list type="bullet">
///   <item><b>atlas-web</b> (the repository of the main window, the repository view and its dialogs): five people, main, feature/login and fix/header,
///   a merge, the tags v0.1 and v0.2, a stash, an origin on GitHub (anna-berger/atlas-web – its pull requests come from <see cref="Hoster"/>, never
///   the network) with main one ahead and one behind, and a working tree with a staged, a changed and a new file.</item>
///   <item><b>begruesser</b> (the diff, blame, file history and interactive rebase): a C# class changed by four people over November, a binary
///   logo, an uncommitted change of both.</item>
///   <item><b>konflikt</b> (the conflict editor): stopped in a merge with two diff3 conflicts.</item>
///   <item><b>dotfiles</b>: a small one for the list (no Projektordner).</item>
///   <item><b>shop-api</b> in Kunden: found, not added; <b>archiv/prototyp</b> in Source: on its list "Nicht mehr aufnehmen".</item>
/// </list>
/// Disposing gives git its environment back and deletes the folders.
/// </summary>
internal sealed class SampleRepositories : IDisposable
{
    public const string CodeFile = "src/Greeter.cs";
    public const string BinaryFile = "assets/logo.png";
    public const string ConflictFile = "src/Settings.cs";

    /// <summary>The address of atlas-web's origin (GitHub: the sidebar shows its pull requests).</summary>
    public const string AtlasRemoteUrl = "https://github.com/anna-berger/atlas-web.git";

    private static readonly (string Name, string Email)[] People =
    [
        ("Anna Berger", "anna@example.com"), ("Jonas Keller", "jonas@example.com"), ("Mira Schulz", "mira@example.com"),
        ("Paul Wagner", "paul@example.com"), ("Lena Öztürk", "lena@example.com"),
    ];

    private static readonly (string Name, string Email) Ben = ("Ben Krüger", "ben@example.com");
    private static readonly (string Name, string Email) Clara = ("Clara Weiß", "clara@example.com");
    private static readonly (string Name, string Email) David = ("David Sommer", "david@example.com");

    private readonly string _home;
    private readonly string _remotes;
    private readonly Func<IReadOnlyDictionary<string, string>>? _previousEnvironment;
    private (string Name, string Email) _author = People[0];
    private DateTimeOffset _clock;

    private SampleRepositories(string folder)
    {
        Folder = folder;
        Base = Path.Combine(folder, "Git");
        SourceBase = Path.Combine(folder, "Source");
        CustomersBase = Path.Combine(folder, "Kunden");
        _home = Path.Combine(folder, "home");
        _remotes = Path.Combine(folder, "remotes");
        _previousEnvironment = GitCli.EnvironmentForTests;
    }

    /// <summary>The folder of everything (in the snapshot's data folder).</summary>
    public string Folder { get; }

    /// <summary>The folder of the repositories (shown as C:\Users\Anna\Git).</summary>
    public string Base { get; }

    /// <summary>The Projektordner "Source" (shown as C:\Users\Anna\Source): atlas-web, begruesser, konflikt.</summary>
    public string SourceBase { get; }

    /// <summary>The Projektordner "Kunden" (shown as C:\Users\Anna\Kunden): shop-api, found but not added (AutoAdd off).</summary>
    public string CustomersBase { get; }

    /// <summary>False when git is missing: then only the records without a folder are made.</summary>
    public bool HasRepositories { get; private set; }

    public string AtlasRoot => Path.Combine(SourceBase, "atlas-web");

    public string GreeterRoot => Path.Combine(SourceBase, "begruesser");

    public string ConflictRoot => Path.Combine(SourceBase, "konflikt");

    public string ShopRoot => Path.Combine(CustomersBase, "shop-api");

    /// <summary>A repository in Source on its list "Nicht mehr aufnehmen" (relative to Source).</summary>
    public const string PrototypeRelative = "archiv/prototyp";

    public string PrototypeRoot => Path.Combine(SourceBase, "archiv", "prototyp");

    public string DotfilesRoot => Path.Combine(Base, "dotfiles");

    /// <summary>atlas-web: the commit the details pictures show ("Anmeldeformular" with a body).</summary>
    public string DetailsSha { get; private set; } = "";

    /// <summary>begruesser: the first commit, the base of the interactive rebase.</summary>
    public string RebaseBase { get; private set; } = "";

    // ---- the records (RegisterAsync) ----------------------------------------------------------------------------------------

    public RepositoryRecord? Atlas { get; private set; }

    public IReadOnlyList<RepositoryRecord> OpenTabs { get; private set; } = [];

    public GitProfile Profile { get; private set; } = null!;

    public HostingAccount GitHub { get; private set; } = null!;

    public HostingAccount Gitea { get; private set; } = null!;

    /// <summary>The Projektordner "Source" (null without git).</summary>
    public RepositoryFolder? Source { get; private set; }

    /// <summary>The Projektordner "Kunden" with AutoAdd off (null without git).</summary>
    public RepositoryFolder? Customers { get; private set; }

    /// <summary>Builds the repositories in <paramref name="folder"/> (nothing without git) and sets git's environment for them.</summary>
    public static async Task<SampleRepositories> CreateAsync(string folder)
    {
        var sample = new SampleRepositories(folder);
        if (GitService.Installation is null)
        {
            return sample;
        }

        try
        {
            await sample.BuildAsync();
        }
        catch
        {
            sample.Dispose();
            throw;
        }

        return sample;
    }

    /// <summary>A folder of the sample as the pictures show it.</summary>
    public string Display(string path)
    {
        var home = OperatingSystem.IsMacOS() ? "/Users/anna" : OperatingSystem.IsLinux() ? "/home/anna" : @"C:\Users\Anna";
        var separator = OperatingSystem.IsWindows() ? @"\" : "/";
        foreach (var (folder, name) in new[] { (Base, "Git"), (SourceBase, "Source"), (CustomersBase, "Kunden") })
        {
            if (path.StartsWith(folder, StringComparison.OrdinalIgnoreCase))
            {
                return home + separator + name + path[folder.Length..];
            }
        }

        return path;
    }

    public void Dispose()
    {
        GitCli.EnvironmentForTests = _previousEnvironment;
        foreach (var root in new[] { AtlasRoot, GreeterRoot, ConflictRoot, DotfilesRoot, ShopRoot, PrototypeRoot })
        {
            UndoService.Clear(root);
        }

        try
        {
            if (Directory.Exists(Folder))
            {
                foreach (var file in Directory.EnumerateFiles(Folder, "*", SearchOption.AllDirectories))
                {
                    File.SetAttributes(file, FileAttributes.Normal);
                }

                Directory.Delete(Folder, recursive: true);
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // a watcher may still hold a folder for a moment; the data folder goes at the end anyway
        }
    }

    /// <summary>
    /// The list, the profiles and the accounts of the pictures (through the business layer, in the current data folder): atlas-web (favourite),
    /// begruesser and dotfiles here, two repositories that live only on another computer; three profiles and three accounts (GitLab without its
    /// token on this computer); opened at different times. atlas-web and begruesser are the open tabs.
    /// </summary>
    public async Task RegisterAsync()
    {
        var clone = OperatingSystem.IsMacOS() ? "/Users/anna/Git" : OperatingSystem.IsLinux() ? "/home/anna/Git" : @"C:\Users\Anna\Git";
        // the setting Language is the one the pictures are drawn in (the row shows it chosen, without "Jetzt neu starten")
        SettingsService.Update(settings => settings with { CloneFolder = clone, Language = MatDesktop.MatLanguage.Setting });
        Profile = ProfileService.Create(new ProfileInput
        {
            DisplayName = "Privat", UserName = "Anna Berger", Email = "anna@example.com", IsDefault = true,
            SigningFormat = SigningFormat.Ssh, SigningKey = "ssh-ed25519 AAAAC3NzaC1lZDI1NTE5AAAAIOk7h2Gx9q anna@example.com",
        });
        var work = ProfileService.Create(new ProfileInput
        {
            DisplayName = "Arbeit", UserName = "Anna Berger", Email = "anna.berger@firma.example", SigningFormat = SigningFormat.OpenPgp, SigningKey = "3AA5C34371567BD2",
        });
        ProfileService.Create(new ProfileInput { DisplayName = "Open Source", UserName = "anna-b", Email = "anna-b@users.noreply.github.com" });
        GitHub = AccountService.Create(new AccountInput { Name = "GitHub", Kind = HostingKind.GitHub, UserName = "anna-berger", Token = "snapshot-token-github" });
        Gitea = AccountService.Create(new AccountInput { Name = "MatGit Familie", Kind = HostingKind.MatGit, BaseUrl = "https://git.example.com", UserName = "anna", Token = "snapshot-token-matgit" });
        AccountService.Create(new AccountInput { Name = "GitLab Firma", Kind = HostingKind.GitLab, BaseUrl = "https://gitlab.firma.example", UserName = "aberger" });

        var records = new List<RepositoryRecord>();
        if (HasRepositories)
        {
            // the Projektordner "Source" finds atlas-web, begruesser and konflikt (a scan twelve minutes ago); dotfiles is added by hand
            Source = RepositoryFolderService.Create(new RepositoryFolderInput
            {
                Name = "Source", Description = "Meine Projekte", LocalPath = SourceBase, Group = "", ProfileId = Profile.Id, Ignored = [PrototypeRelative],
            });
            AppClock.Pin(Snapshot.Moment.AddMinutes(-12));
            var scan = await RepositoryFolderService.ScanAsync(Source.Id);
            AppClock.Pin(Snapshot.Moment);
            RepositoryRecord Found(string root) => scan.Added.Single(record => GitParsers.SamePath(RepositoryService.LocalPath(record)!, root));
            var atlas = Found(AtlasRoot);
            var greeter = Found(GreeterRoot);
            var conflict = Found(ConflictRoot);
            var dotfiles = await RepositoryService.AddExistingAsync(DotfilesRoot);
            Atlas = await RepositoryService.UpdateAsync(atlas.Id, RepositoryService.ToInput(atlas) with
            {
                Name = "Atlas Web", Description = "Die Website von Atlas", Group = "Atlas", Color = "2", IsFavorite = true,
                RemoteUrl = AtlasRemoteUrl, DefaultBranch = "main", ProfileId = Profile.Id,
            });
            var begruesser = await RepositoryService.UpdateAsync(greeter.Id, RepositoryService.ToInput(greeter) with
            {
                Name = "Begrüßer", Description = "Begrüßt Menschen beim Start", Group = "Atlas", Color = "0",
                RemoteUrl = "https://git.example.com/anna/begruesser.git", DefaultBranch = "main", ProfileId = work.Id,
            });
            var dots = await RepositoryService.UpdateAsync(dotfiles.Id, RepositoryService.ToInput(dotfiles) with
            {
                Description = "Shell, Editor und Git-Konfiguration", Color = "6", RemoteUrl = "git@github.com:anna-berger/dotfiles.git", DefaultBranch = "main",
            });
            var konflikt = await RepositoryService.UpdateAsync(conflict.Id, RepositoryService.ToInput(conflict) with
            {
                Description = "Übungsrepository für Merge-Konflikte", Color = "5", DefaultBranch = "main",
            });
            records.AddRange([Atlas, begruesser, dots, konflikt]);
            OpenTabs = [Atlas, begruesser];

            // the Projektordner "Kunden" only reports what it finds: its scan in the background two hours ago found shop-api
            Customers = RepositoryFolderService.Create(new RepositoryFolderInput
            {
                Name = "Kunden", Description = "Aufträge, nach Kunde sortiert", LocalPath = CustomersBase, Group = "Kunden", AutoAdd = false, ScanDepth = 2,
                ProfileId = work.Id,
            });
            AppClock.Pin(Snapshot.Moment.AddHours(-2));
            await RepositoryFolderService.ScanInBackgroundAsync(Customers.Id, CancellationToken.None);
            AppClock.Pin(Snapshot.Moment);
        }

        records.Add(await RepositoryService.CreateAsync(new RepositoryInput
        {
            Name = "Website", Description = "anna-berger.example", Group = "Privat", Color = "1", RemoteUrl = "https://github.com/anna-berger/website.git", DefaultBranch = "main",
        }));
        records.Add(await RepositoryService.CreateAsync(new RepositoryInput
        {
            Name = "MatDesign", Description = "Tokens, MatUi und MatDesktop", Group = "Mat", Color = "4", RemoteUrl = "https://git.example.com/anna/matdesign.git", DefaultBranch = "dev",
        }));

        // opened at different times (the column "Zuletzt geöffnet" and the tray's recent repositories)
        var hoursAgo = new[] { 2.0, 26, 5 * 24, 3 * 24, 0.5, 9 * 24 };
        for (var index = 0; index < records.Count; index++)
        {
            AppClock.Pin(Snapshot.Moment.AddHours(-hoursAgo[index % hoursAgo.Length]));
            RepositoryService.MarkOpened(records[index].Id);
        }

        AppClock.Pin(Snapshot.Moment);
    }

    /// <summary>atlas-web: puts the working tree aside and merges fix/header into main – both changed src/header.css (the conflict pictures).</summary>
    public async Task StartConflictingMergeAsync()
    {
        _author = People[0];
        _clock = Snapshot.Moment.AddMinutes(-10);
        await GitService.StashAsync(AtlasRoot, "Kopfzeile: Suche ausrichten", includeUntracked: true);
        await GitService.MergeAsync(AtlasRoot, new MergeRequest("fix/header"));
    }

    // ---- building -------------------------------------------------------------------------------------------------------------

    private async Task BuildAsync()
    {
        Directory.CreateDirectory(Base);
        Directory.CreateDirectory(SourceBase);
        Directory.CreateDirectory(CustomersBase);
        Directory.CreateDirectory(_home);
        Directory.CreateDirectory(_remotes);
        var config = Path.Combine(_home, ".gitconfig");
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
                ["HOME"] = _home,
                ["XDG_CONFIG_HOME"] = Path.Combine(_home, ".config"),
                ["GIT_AUTHOR_NAME"] = _author.Name,
                ["GIT_AUTHOR_EMAIL"] = _author.Email,
                ["GIT_AUTHOR_DATE"] = date,
                ["GIT_COMMITTER_NAME"] = _author.Name,
                ["GIT_COMMITTER_EMAIL"] = _author.Email,
                ["GIT_COMMITTER_DATE"] = date,
            };
        };

        await BuildAtlasAsync();
        await BuildGreeterAsync();
        await BuildConflictAsync();
        await BuildDotfilesAsync();
        await BuildShopAsync();
        await Git(SourceBase, "init", "-q", "-b", "main", PrototypeRoot);
        Write(PrototypeRoot, "README.md", "# Prototyp\n\nDer erste Versuch – liegt nur noch im Archiv.\n");
        await CommitAt(PrototypeRoot, "Erster Versuch", People[0], November(3, 18, 0));
        _author = People[0];
        _clock = Snapshot.Moment.AddMinutes(-20);
        HasRepositories = true;
    }

    /// <summary>atlas-web: the history of the repository view (see the class).</summary>
    private async Task BuildAtlasAsync()
    {
        _clock = Snapshot.Moment.AddDays(-6).AddHours(-4);
        var root = AtlasRoot;
        var origin = Path.Combine(_remotes, "atlas-web.git");
        Directory.CreateDirectory(origin);
        await Git(origin, "init", "--bare", "-b", "main");
        await GitService.InitAsync(root);
        await GitService.AddRemoteAsync(root, "origin", new Uri(origin).AbsoluteUri);

        await Commit(root, 0, "Projektgerüst", ("README.md", "# Atlas Web\n\nDie Website von Atlas.\n"), ("package.json", "{\n  \"name\": \"atlas-web\",\n  \"version\": \"0.1.0\"\n}\n"),
            ("src/index.html", "<!doctype html>\n<html lang=\"de\">\n<body>\n  <main></main>\n</body>\n</html>\n"));
        await Commit(root, 0, "Startseite mit Kopfzeile", ("src/header.css", ".header {\n  display: flex;\n  gap: 16px;\n}\n"),
            ("src/index.html", "<!doctype html>\n<html lang=\"de\">\n<body>\n  <header class=\"header\"></header>\n  <main></main>\n</body>\n</html>\n"));
        await Commit(root, 3, "Build mit Vite eingerichtet", ("vite.config.js", "export default { root: 'src' };\n"));
        await Git(root, "tag", "-a", "v0.1", "-m", "Erste Vorschau");

        await GitService.CreateBranchAsync(root, "feature/login", "HEAD", checkout: true);
        DetailsSha = await Commit(root, 2, "Anmeldeformular\n\nE-Mail und Passwort, die Fehler erscheinen direkt am Feld.\nDer Knopf bleibt gesperrt, bis beides ausgefüllt ist.",
            ("src/login.js", "export function login(form) {\n  return fetch('/api/login', { method: 'POST', body: new FormData(form) });\n}\n"),
            ("src/login.html", "<form id=\"login\">\n  <input name=\"email\" type=\"email\">\n  <input name=\"password\" type=\"password\">\n</form>\n"));
        await Commit(root, 2, "Fehlermeldungen auf Deutsch", ("src/messages.de.json", "{\n  \"login.failed\": \"Anmeldung fehlgeschlagen\"\n}\n"));
        await GitService.CheckoutAsync(root, "main");
        await Commit(root, 4, "Abhängigkeiten aktualisiert", ("package.json", "{\n  \"name\": \"atlas-web\",\n  \"version\": \"0.1.1\",\n  \"devDependencies\": { \"vite\": \"^6.0.0\" }\n}\n"));
        Tick(0);
        await Git(root, "merge", "--no-ff", "-m", "Merge branch 'feature/login'", "feature/login");
        await Git(root, "tag", "-a", "v0.2", "-m", "Anmeldung");

        await GitService.CreateBranchAsync(root, "fix/header", "HEAD", checkout: true);
        await Commit(root, 1, "Kopfzeile auf Mobilgeräten repariert", ("src/header.css", ".header {\n  display: flex;\n  flex-wrap: wrap;\n  gap: 12px;\n}\n"));
        await GitService.CheckoutAsync(root, "feature/login");
        await Commit(root, 2, "Passwort vergessen", ("src/login.js", "export function login(form) {\n  return fetch('/api/login', { method: 'POST', body: new FormData(form) });\n}\n\nexport function forgot(email) {\n  return fetch('/api/forgot', { method: 'POST', body: email });\n}\n"));
        await GitService.CheckoutAsync(root, "main");
        await Commit(root, 3, "Footer mit Impressum", ("src/footer.html", "<footer>\n  <a href=\"/impressum\">Impressum</a>\n</footer>\n"));
        await Git(root, "push", "-u", "origin", "main", "feature/login");

        // someone else pushes to main: main is one behind origin/main, then one ahead with a local commit
        var other = Path.Combine(_remotes, "atlas-web-other");
        await Git(_remotes, "clone", new Uri(origin).AbsoluteUri, other);
        await Commit(other, 4, "Übersetzungen ergänzt", ("src/messages.de.json", "{\n  \"login.failed\": \"Anmeldung fehlgeschlagen\",\n  \"login.forgot\": \"Passwort vergessen?\"\n}\n"));
        await Git(other, "push", "origin", "main");
        await Git(root, "fetch", "origin");
        await Commit(root, 0, "Suche in der Kopfzeile", ("src/header.css", ".header {\n  display: flex;\n  gap: 20px;\n}\n\n.header .search {\n  margin-left: auto;\n}\n"));

        // a stash, then a working tree with changes: one staged, one changed, one new file
        await File.WriteAllTextAsync(Path.Combine(root, "src", "index.html"), "<!doctype html>\n<html lang=\"de\">\n<body class=\"fade-in\">\n  <header class=\"header\"></header>\n  <main></main>\n</body>\n</html>\n");
        Tick(0);
        await GitService.StashAsync(root, "Halbfertige Animation", includeUntracked: false);
        await File.WriteAllTextAsync(Path.Combine(root, "src", "login.js"), "export function login(form) {\n  const data = new FormData(form);\n  return fetch('/api/login', { method: 'POST', body: data });\n}\n");
        await GitService.StageAsync(root, ["src/login.js"]);
        await File.WriteAllTextAsync(Path.Combine(root, "src", "header.css"), ".header {\n  display: flex;\n  align-items: center;\n  gap: 20px;\n}\n\n.header .search {\n  margin-left: auto;\n  width: 240px;\n}\n");
        Directory.CreateDirectory(Path.Combine(root, "docs"));
        await File.WriteAllTextAsync(Path.Combine(root, "docs", "suche.md"), "# Suche\n\nWie die Suche in der Kopfzeile funktioniert.\n");

        // origin is on GitHub from now on (the remote branches stay as fetched): the sidebar shows its pull requests from the sample hoster
        await Git(root, "remote", "set-url", "origin", AtlasRemoteUrl);
    }

    /// <summary>begruesser: the class in five versions, the README, a binary logo; the uncommitted change of the class and the logo.</summary>
    private async Task BuildGreeterAsync()
    {
        var root = GreeterRoot;
        await Git(Base, "init", "-q", "-b", "main", root);
        Write(root, CodeFile, Greeter(1));
        Write(root, "README.md", "# Begrüßer\n\nBegrüßt Menschen beim Start.\n");
        WriteBytes(root, BinaryFile, 1);
        RebaseBase = await CommitAt(root, "Erste Version des Begrüßers", People[0], November(2, 9, 14));
        Write(root, CodeFile, Greeter(2));
        await CommitAt(root, "Begrüßung mit Tageszeit", Ben, November(9, 16, 40));
        Write(root, CodeFile, Greeter(3));
        await CommitAt(root, "Namen aus der Konfiguration lesen", Clara, November(16, 11, 5));
        WriteBytes(root, BinaryFile, 2);
        Write(root, "README.md", "# Begrüßer\n\nBegrüßt Menschen beim Start – morgens, mittags und abends.\n");
        await CommitAt(root, "Logo aktualisiert", People[0], November(23, 10, 30));
        Write(root, CodeFile, Greeter(4));
        Write(root, "src/Phrases.cs", "namespace Demo;\n\npublic static class Phrases\n{\n    public static string ForHour(int hour) => hour < 12 ? \"Guten Morgen\" : hour < 18 ? \"Guten Tag\" : \"Guten Abend\";\n}\n");
        await CommitAt(root, "Grußformeln in eigene Klasse", David, November(27, 14, 2));
        Write(root, "README.md", "# Begrüßer\n\nBegrüßt Menschen beim Start – morgens, mittags und abends.\n\nStarte ihn mit `dotnet run`.\n");
        await CommitAt(root, "Tippfehler in der README", Ben, November(29, 8, 51));

        // the uncommitted change: words changed in place, lines added
        Write(root, CodeFile, Greeter(5));
        WriteBytes(root, BinaryFile, 3);
    }

    /// <summary>konflikt: main and feature/config both changed port, host and greeting; the merge stops with diff3 markers.</summary>
    private async Task BuildConflictAsync()
    {
        var root = ConflictRoot;
        await Git(Base, "init", "-q", "-b", "main", root);
        Write(root, ConflictFile, Settings("8080", "\"localhost\"", "\"Hallo\""));
        await CommitAt(root, "Einstellungen angelegt", People[0], November(20, 9, 0));
        await Git(root, "checkout", "-q", "-b", "feature/config");
        Write(root, ConflictFile, Settings("9000", "\"demo.local\"", "\"Servus\""));
        await CommitAt(root, "Port und Gruß für die Demo", Ben, November(24, 15, 0));
        await Git(root, "checkout", "-q", "main");
        Write(root, ConflictFile, Settings("8081", "\"0.0.0.0\"", "\"Hallo zusammen\""));
        await CommitAt(root, "Auf allen Adressen lauschen", Clara, November(26, 10, 0));
        await GitCli.RunAsync(root, ["-c", "merge.conflictStyle=diff3", "merge", "--no-edit", "feature/config"], new GitRunOptions { Check = false });
    }

    private async Task BuildDotfilesAsync()
    {
        var root = DotfilesRoot;
        await Git(Base, "init", "-q", "-b", "main", root);
        Write(root, ".bashrc", "export EDITOR=nano\nalias gs='git status'\n");
        Write(root, ".gitconfig.sample", "[pull]\n\trebase = true\n");
        await CommitAt(root, "Erste Version", People[0], November(12, 20, 15));
        Write(root, ".bashrc", "export EDITOR=nano\nalias gs='git status'\nalias gl='git log --oneline'\n");
        await CommitAt(root, "Aufgeräumt", People[0], November(25, 21, 40));
    }

    /// <summary>shop-api (in the Projektordner "Kunden"): two commits – found by its scan, not added.</summary>
    private async Task BuildShopAsync()
    {
        var root = ShopRoot;
        await Git(CustomersBase, "init", "-q", "-b", "main", root);
        Write(root, "README.md", "# Shop-API\n\nBestellungen und Rechnungen für den Shop.\n");
        await CommitAt(root, "Projektgerüst", People[3], November(20, 9, 30));
        Write(root, "src/orders.ts", "export interface Order {\n  id: string;\n  total: number;\n}\n");
        await CommitAt(root, "Bestellungen", People[3], November(27, 16, 5));
    }

    private static DateTimeOffset November(int day, int hour, int minute) => new(2026, 11, day, hour, minute, 0, TimeSpan.FromHours(1));

    private void Tick(int person)
    {
        _author = People[person];
        _clock = _clock.AddHours(5).AddMinutes(13 * (person + 1));
    }

    /// <summary>Writes the files, stages everything and commits through GitService as one of the people, a few hours after the last commit.</summary>
    private async Task<string> Commit(string root, int person, string message, params (string Path, string Content)[] files)
    {
        foreach (var (path, content) in files)
        {
            Write(root, path, content);
        }

        Tick(person);
        await GitService.StageAllAsync(root);
        return await GitService.CreateCommitAsync(root, new CommitRequest(message));
    }

    /// <summary>Stages everything and commits with git as <paramref name="author"/> at <paramref name="date"/>; returns the sha.</summary>
    private async Task<string> CommitAt(string root, string message, (string Name, string Email) author, DateTimeOffset date)
    {
        _author = author;
        _clock = date;
        await Git(root, "add", "-A");
        await Git(root, "commit", "-q", "-m", message);
        return (await GitCli.RunAsync(root, ["rev-parse", "HEAD"])).Output.Trim();
    }

    private static Task<GitResult> Git(string folder, params string[] arguments) => GitCli.RunAsync(folder, arguments);

    private static void Write(string root, string path, string content)
    {
        var full = Path.Combine(root, path.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        File.WriteAllText(full, content.Replace("\r\n", "\n", StringComparison.Ordinal), new UTF8Encoding(false));
    }

    /// <summary>A small "PNG" (its signature and some bytes with zeros: binary for git).</summary>
    private static void WriteBytes(string root, string path, int version)
    {
        var full = Path.Combine(root, path.Replace('/', Path.DirectorySeparatorChar));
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

    /// <summary>
    /// The hoster of the snapshot (HttpClients.HandlerForTests while the pictures are drawn): answers the open pull requests of atlas-web on
    /// GitHub with two made-up ones and everything else with 404 – the pictures never touch the network.
    /// </summary>
    internal sealed class Hoster : HttpMessageHandler
    {
        private const string PullRequests = """
            [
              {"number": 14, "title": "Anmeldung: Passwort vergessen", "user": {"login": "mira-schulz"}, "head": {"ref": "feature/login"}, "base": {"ref": "main"},
               "state": "open", "draft": false, "html_url": "https://github.com/anna-berger/atlas-web/pull/14", "updated_at": "2026-11-30T09:12:00Z"},
              {"number": 13, "title": "Kopfzeile auf Mobilgeräten", "user": {"login": "jonas-keller"}, "head": {"ref": "fix/header"}, "base": {"ref": "main"},
               "state": "open", "draft": true, "html_url": "https://github.com/anna-berger/atlas-web/pull/13", "updated_at": "2026-11-29T16:40:00Z"}
            ]
            """;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var path = request.RequestUri?.AbsolutePath ?? "";
            var response = request.Method == HttpMethod.Get && path.EndsWith("/repos/anna-berger/atlas-web/pulls", StringComparison.Ordinal)
                ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(PullRequests, Encoding.UTF8, "application/json") }
                : new HttpResponseMessage(HttpStatusCode.NotFound) { Content = new StringContent("{}", Encoding.UTF8, "application/json") };
            return Task.FromResult(response);
        }
    }
}
