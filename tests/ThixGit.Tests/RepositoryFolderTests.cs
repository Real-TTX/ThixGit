using System.Diagnostics;
using ThixGit.Core.Business;
using ThixGit.Core.Infrastructure;
using ThixGit.Core.Models;

namespace ThixGit.Tests;

/// <summary>
/// The project folders ("Projektordner") with real git in temporary folders (<see cref="TestRepo"/>): nested layouts up to the depth, excludes
/// and hidden folders, a repository inside a repository, a worktree and a submodule, a link loop, adopting by origin, the ignored list,
/// missing repositories (marked, RemoveMissing, a folder that is gone), deleting a folder with or without its repositories, the checks of the
/// form at their fields, the lock, the watcher and the scans in the background. The two computers: SyncTests.
/// </summary>
public sealed class RepositoryFolderTests : IDisposable
{
    private readonly TestRepo _repo = new(init: false);
    private readonly string _projects;

    public RepositoryFolderTests()
    {
        _projects = GitParsers.NormalizePath(Path.Combine(_repo.Base, "projects"));
        Directory.CreateDirectory(_projects);
    }

    public void Dispose()
    {
        RepositoryFolderService.Stop();
        RepositoryFolderService.WatchDebounce = TimeSpan.FromSeconds(2);
        _repo.Dispose();
    }

    /// <summary>A git repository at a path below "projects" (folders created), optionally with an origin.</summary>
    private string Repo(string relative, string? origin = null)
    {
        var root = ThixGit.Core.Business.GitService.InitAsync(Path.Combine(_projects, relative)).GetAwaiter().GetResult();
        if (origin is not null)
        {
            _repo.GitIn(root, "remote", "add", "origin", origin);
        }

        return GitParsers.NormalizePath(root);
    }

    private RepositoryFolder CreateFolder(Func<RepositoryFolderInput, RepositoryFolderInput>? change = null)
    {
        var input = new RepositoryFolderInput { LocalPath = _projects };
        return RepositoryFolderService.Create(change is null ? input : change(input));
    }

    private static IEnumerable<string> Names(IEnumerable<RepositoryRecord> records) => records.Select(record => record.Name).Order(StringComparer.Ordinal);

    [Fact]
    public async Task Nested_repositories_up_to_the_depth_come_with_the_folders_group_and_profile()
    {
        Repo("atlas");
        Repo(Path.Combine("team", "begruesser"));
        Repo(Path.Combine("team", "web", "konflikt"));
        Repo(Path.Combine("archiv", "2024", "alt", "tief")); // level 4
        Directory.CreateDirectory(Path.Combine(_projects, "leer", "nichts"));
        var profile = ProfileService.Create(new ProfileInput { DisplayName = "Arbeit", UserName = "Anna Berger", Email = "anna@example.com" });
        var folder = CreateFolder(input => input with { ProfileId = profile.Id });
        Assert.Equal(("projects", "projects", 3, true, false), (folder.Name, folder.Group, folder.ScanDepth, folder.AutoAdd, folder.RemoveMissing));
        Assert.Equal(RepositoryFolder.DefaultExcludes, folder.Excludes);
        Assert.Equal(_projects, RepositoryFolderService.LocalPath(folder));

        var progress = new Collector<FolderScanProgress>();
        var result = await RepositoryFolderService.ScanAsync(folder.Id, progress);
        Assert.Null(result.Problem);
        Assert.Equal((folder.Id, "projects", _projects, false), (result.FolderId, result.FolderName, result.Root, result.IsBackground));
        Assert.Equal(["atlas", "begruesser", "konflikt"], Names(result.Added));
        Assert.True(result.HasNews);
        Assert.Empty(result.Errors);
        Assert.All(RepositoryService.List(), record =>
        {
            Assert.Equal((folder.Id, "projects", profile.Id, false), (record.FolderId, record.Group, record.ProfileId, record.IsMissingHere));
            Assert.StartsWith(_projects, RepositoryService.LocalPath(record), StringComparison.OrdinalIgnoreCase);
        });
        Assert.Equal(["atlas", "begruesser", "konflikt"], Names(RepositoryFolderService.Repositories(folder.Id)));
        Assert.Contains(progress.Items, item => item.FolderId == folder.Id && item.RepositoriesFound == 3);

        // again: nothing new, nothing written
        var again = await RepositoryFolderService.ScanAsync(folder.Id);
        Assert.Equal((0, 3, false), (again.Added.Count, again.Known.Count, again.HasNews));

        // one level deeper
        RepositoryFolderService.Update(folder.Id, RepositoryFolderService.ToInput(folder) with { ScanDepth = 4 });
        Assert.Equal(["tief"], Names((await RepositoryFolderService.ScanAsync(folder.Id)).Added));
        Assert.Equal(folder.Id, RepositoryFolderService.FolderOf(Path.Combine(_projects, "team"))!.Id);
        Assert.Null(RepositoryFolderService.FolderOf(_repo.Base));
    }

    [Fact]
    public async Task Excluded_and_hidden_folders_are_not_gone_into()
    {
        Repo("ok");
        Repo(Path.Combine("node_modules", "paket"));
        Repo(Path.Combine("BIN", "release")); // case ignored
        Repo(Path.Combine("build-output", "r"));
        Repo(Path.Combine(".versteckt", "r"));
        Repo("buildtools"); // matches build* – a repository with an excluded name is left out too
        var folder = CreateFolder(input => input with { Excludes = [.. RepositoryFolder.DefaultExcludes, " build* ", "BUILD*", ""] });
        Assert.Equal([.. RepositoryFolder.DefaultExcludes, "build*"], folder.Excludes);

        var result = await RepositoryFolderService.ScanAsync(folder.Id);
        Assert.Equal(["ok"], Names(result.Added));
        Assert.Empty(result.Errors);
    }

    [Fact]
    public async Task A_repository_inside_a_repository_counts_once_a_worktree_on_its_own_a_submodule_not()
    {
        var outer = Repo("aussen");
        Repo(Path.Combine("aussen", "innen")); // a repository inside a repository (not a submodule)

        var main = Repo("haupt");
        _repo.Commit(main, "Erster", ("README.md", "# Haupt\n"));
        _repo.GitIn(main, "worktree", "add", "-b", "zweig", Path.Combine(_projects, "haupt-zweig"));
        Assert.True(File.Exists(Path.Combine(_projects, "haupt-zweig", ".git")));

        var source = _repo.Init("quelle");
        _repo.Commit(source, "Erster", ("lib.txt", "lib\n"));
        var withSubmodule = Repo("mit-sub");
        _repo.Commit(withSubmodule, "Erster", ("README.md", "# Sub\n"));
        _repo.GitIn(withSubmodule, "-c", "protocol.file.allow=always", "submodule", "add", TestRepo.FileUrl(source), "lib");
        Assert.True(File.Exists(Path.Combine(withSubmodule, "lib", ".git")));

        var folder = CreateFolder();
        var result = await RepositoryFolderService.ScanAsync(folder.Id);
        Assert.Equal(["aussen", "haupt", "haupt-zweig", "mit-sub"], Names(result.Added));
        Assert.Empty(result.Errors);
        Assert.Equal(outer, RepositoryService.LocalPath(result.Added.Single(record => record.Name == "aussen")));
        Assert.Equal("zweig", result.Added.Single(record => record.Name == "haupt-zweig").DefaultBranch);
    }

    [Fact]
    public async Task A_link_loop_ends_and_a_linked_folder_is_scanned_once()
    {
        Repo("atlas");
        var elsewhere = Path.Combine(_repo.Base, "woanders");
        await ThixGit.Core.Business.GitService.InitAsync(Path.Combine(elsewhere, "extern"));
        string[] links = [Path.Combine(_projects, "schleife"), Path.Combine(_projects, "nochmal"), Path.Combine(_projects, "verlinkt")];
        try
        {
            Link(links[0], _projects); // a loop back to the folder itself
            Link(links[1], Path.Combine(_projects, "atlas")); // a second way to a repository seen directly
            Link(links[2], elsewhere); // a folder outside, through a link: not followed (git would name it by its real folder outside)

            var folder = CreateFolder(input => input with { ScanDepth = 8 });
            var result = await RepositoryFolderService.ScanAsync(folder.Id);
            Assert.Equal(["atlas"], Names(result.Added));
            Assert.Equal(GitParsers.NormalizePath(Path.Combine(_projects, "atlas")), RepositoryService.LocalPath(result.Added.Single(record => record.Name == "atlas")));
            var error = Assert.Single(result.Errors);
            Assert.Equal((links[2], FolderWalker.LinkOutsideMessage), (error.Path, error.Message));
            Assert.Single(RepositoryService.List());

            var again = await RepositoryFolderService.ScanAsync(folder.Id);
            Assert.Equal((0, 1), (again.Added.Count, again.Known.Count));
        }
        finally
        {
            foreach (var link in links.Where(link => new DirectoryInfo(link).LinkTarget is not null))
            {
                // only the link goes (the loop would make the clean-up of the test folder go round)
                if (OperatingSystem.IsWindows())
                {
                    Directory.Delete(link);
                }
                else
                {
                    File.Delete(link);
                }
            }
        }
    }

    [Fact]
    public async Task A_record_of_another_computer_with_the_same_origin_gets_this_folder()
    {
        var otherComputer = Guid.NewGuid();
        var elsewhere = Save(new RepositoryRecord
        {
            Name = "Atlas Web",
            Group = "Kunden",
            RemoteUrl = "https://github.com/anna/atlas-web.git",
            Paths = new Dictionary<Guid, string> { [otherComputer] = "/Users/anna/Code/atlas-web" },
        });
        var root = Repo("atlas", origin: "https://anna:ghp_geheim@github.com/anna/atlas-web.git");
        Repo("neu", origin: "https://github.com/anna/neu.git");

        var folder = CreateFolder();
        var result = await RepositoryFolderService.ScanAsync(folder.Id);
        var adopted = Assert.Single(result.Adopted);
        Assert.Equal((elsewhere.Id, "Atlas Web", "Kunden"), (adopted.Id, adopted.Name, adopted.Group));
        Assert.Equal((root, "/Users/anna/Code/atlas-web"), (RepositoryService.LocalPath(adopted), adopted.PathOn(otherComputer)));
        var added = Assert.Single(result.Added);
        Assert.Equal(("neu", "https://github.com/anna/neu.git", folder.Id), (added.Name, added.RemoteUrl, added.FolderId));
        Assert.Equal(2, RepositoryService.List().Count);
        Assert.DoesNotContain(RepositoryService.List(), record => record.RemoteUrl.Contains("ghp_", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_removed_repository_is_not_taken_again_until_it_leaves_the_ignored_list()
    {
        Repo("atlas");
        Repo(Path.Combine("team", "begruesser"));
        var byHand = Repo("von-hand");
        var manual = await RepositoryService.AddExistingAsync(byHand);
        Assert.Null(manual.FolderId);
        var folder = CreateFolder();
        var first = await RepositoryFolderService.ScanAsync(folder.Id);
        Assert.Equal(["atlas", "begruesser"], Names(first.Added));
        Assert.Equal(["von-hand"], Names(first.Known));

        // removed in the list: remembered by its folder
        RepositoryService.Delete(first.Added.Single(record => record.Name == "atlas").Id);
        Assert.Equal(["atlas"], RepositoryFolderService.Get(folder.Id)!.Ignored);
        // "Nicht mehr aufnehmen", also for one added by hand inside the folder
        RepositoryFolderService.IgnoreRepository(first.Added.Single(record => record.Name == "begruesser").Id);
        RepositoryFolderService.IgnoreRepository(manual.Id);
        Assert.Equal(["atlas", "team/begruesser", "von-hand"], RepositoryFolderService.Get(folder.Id)!.Ignored);
        Assert.Empty(RepositoryService.List());

        var scan = await RepositoryFolderService.ScanAsync(folder.Id);
        Assert.Empty(scan.Added);
        Assert.Equal(["atlas", "team/begruesser", "von-hand"], scan.Ignored.Order(StringComparer.Ordinal));
        Assert.True(Directory.Exists(Path.Combine(_projects, "atlas", ".git"))); // never a file

        // taken out of the list again: the next scan adds it
        RepositoryFolderService.Update(folder.Id, RepositoryFolderService.ToInput(RepositoryFolderService.Get(folder.Id)!) with { Ignored = [@"team\begruesser", "von-hand"] });
        Assert.Equal(["team/begruesser", "von-hand"], RepositoryFolderService.Get(folder.Id)!.Ignored);
        Assert.Equal(["atlas"], Names((await RepositoryFolderService.ScanAsync(folder.Id)).Added));

        // a repository in no project folder cannot be ignored
        var outside = await RepositoryService.AddExistingAsync(_repo.Init("draussen"));
        Assert.Throws<BusinessException>(() => RepositoryFolderService.IgnoreRepository(outside.Id));
        Assert.NotNull(RepositoryService.Get(outside.Id));
    }

    [Fact]
    public async Task A_vanished_repository_is_marked_or_with_RemoveMissing_removed_and_a_vanished_folder_changes_nothing()
    {
        Repo("atlas");
        var gone = Repo("weg");
        var shared = Repo("geteilt");
        var folder = CreateFolder();
        await RepositoryFolderService.ScanAsync(folder.Id);
        var otherComputer = Guid.NewGuid();
        var sharedRecord = RepositoryService.FindByPath(shared)!;
        Save(sharedRecord with { Paths = new Dictionary<Guid, string>(sharedRecord.Paths) { [otherComputer] = @"D:\Code\geteilt" } });

        TestRepo.DeleteFolder(gone);
        TestRepo.DeleteFolder(Path.Combine(shared, ".git")); // no longer a repository
        Assert.Equal(["geteilt", "weg"], Names(RepositoryService.List().Where(record => record.IsMissingHere)));
        Assert.False(RepositoryService.FindByPath(Path.Combine(_projects, "atlas"))!.IsMissingHere);

        var marked = await RepositoryFolderService.ScanAsync(folder.Id);
        Assert.Equal(["geteilt", "weg"], Names(marked.Missing));
        Assert.All(marked.Missing, record => Assert.True(record.IsMissingHere));
        Assert.Empty(marked.Removed);
        Assert.Equal(3, RepositoryService.List().Count);

        // the whole folder gone (a drive unplugged): a problem, nothing removed
        RepositoryFolderService.Update(folder.Id, RepositoryFolderService.ToInput(folder) with { RemoveMissing = true });
        var moved = _projects + "-weg";
        Directory.Move(_projects, moved);
        var unplugged = await RepositoryFolderService.ScanAsync(folder.Id);
        Assert.NotNull(unplugged.Problem);
        Assert.Empty(unplugged.Removed);
        Assert.Equal(3, RepositoryService.List().Count);
        Directory.Move(moved, _projects);

        // RemoveMissing: "weg" leaves the list, "geteilt" only loses this computer's folder
        var removed = await RepositoryFolderService.ScanAsync(folder.Id);
        Assert.Equal(["geteilt", "weg"], Names(removed.Removed));
        Assert.Empty(removed.Missing);
        Assert.Equal(["atlas", "geteilt"], Names(RepositoryService.List()));
        var left = RepositoryService.Get(sharedRecord.Id)!;
        Assert.Equal((null, @"D:\Code\geteilt", false), (RepositoryService.LocalPath(left), left.PathOn(otherComputer), left.IsMissingHere));
    }

    [Fact]
    public async Task Deleting_a_folder_keeps_or_removes_its_repositories_but_never_files()
    {
        Repo(Path.Combine("a", "eins"));
        Repo(Path.Combine("b", "zwei"));
        var first = RepositoryFolderService.Create(new RepositoryFolderInput { LocalPath = Path.Combine(_projects, "a") });
        var second = RepositoryFolderService.Create(new RepositoryFolderInput { LocalPath = Path.Combine(_projects, "b"), Group = "" });
        await RepositoryFolderService.ScanAllAsync();
        Assert.Equal(["eins", "zwei"], Names(RepositoryService.List()));
        Assert.Equal("", RepositoryService.List().Single(record => record.Name == "zwei").Group);

        RepositoryFolderService.Delete(first.Id, removeRepositories: false);
        var kept = RepositoryService.List().Single(record => record.Name == "eins");
        Assert.Equal((null, "a"), (kept.FolderId, kept.Group));

        RepositoryFolderService.Delete(second.Id, removeRepositories: true);
        Assert.Equal(["eins"], Names(RepositoryService.List()));
        Assert.Empty(RepositoryFolderService.List());
        Assert.True(Directory.Exists(Path.Combine(_projects, "b", "zwei", ".git")));
        RepositoryFolderService.Delete(Guid.NewGuid(), removeRepositories: true); // gone already: nothing
    }

    [Fact]
    public void The_form_is_checked_field_by_field()
    {
        string? FieldOf(RepositoryFolderInput input) => Assert.Throws<BusinessException>(() => RepositoryFolderService.Create(input)).Field;
        RepositoryFolderInput Valid() => new() { Name = "Projekte", LocalPath = _projects };

        Assert.Equal("LocalPath", FieldOf(Valid() with { LocalPath = " " }));
        Assert.Equal("LocalPath", FieldOf(Valid() with { LocalPath = "projects" }));
        Assert.Equal("LocalPath", FieldOf(Valid() with { LocalPath = Path.Combine(_repo.Base, "gibt-es-nicht") }));
        Assert.Equal("Name", FieldOf(Valid() with { Name = new string('x', 101) }));
        Assert.Equal("Description", FieldOf(Valid() with { Description = new string('x', 2001) }));
        Assert.Equal("Group", FieldOf(Valid() with { Group = new string('x', 101) }));
        Assert.Equal("ScanDepth", FieldOf(Valid() with { ScanDepth = 0 }));
        Assert.Equal("ScanDepth", FieldOf(Valid() with { ScanDepth = 9 }));
        Assert.Equal("Excludes", FieldOf(Valid() with { Excludes = ["node_modules", "a/b"] }));
        Assert.Equal("Excludes", FieldOf(Valid() with { Excludes = [@"a\b"] }));
        Assert.Equal("Excludes", FieldOf(Valid() with { Excludes = [".."] }));
        Assert.Equal("Excludes", FieldOf(Valid() with { Excludes = [new string('x', 101)] }));
        Assert.Equal("Excludes", FieldOf(Valid() with { Excludes = Enumerable.Range(0, 101).Select(index => $"x{index}").ToList() }));
        Assert.Equal("Ignored", FieldOf(Valid() with { Ignored = ["../draussen"] }));
        Assert.Equal("Ignored", FieldOf(Valid() with { Ignored = ["C:/Code/atlas"] }));
        Assert.Equal("Ignored", FieldOf(Valid() with { Ignored = ["a/./b"] }));
        Assert.Equal("ProfileId", FieldOf(Valid() with { ProfileId = Guid.NewGuid() }));
        Assert.Empty(RepositoryFolderService.List());

        // defaults: the name of the folder, the group = the name ("" = none), the home folder as "~"
        var created = RepositoryFolderService.Create(new RepositoryFolderInput { LocalPath = _projects + Path.DirectorySeparatorChar, Description = "Alles" });
        Assert.Equal(("projects", "projects", "Alles", _projects), (created.Name, created.Group, created.Description, RepositoryFolderService.LocalPath(created)));
        Assert.Equal(SyncState.Pending, RepositoryFolderService.Get(created.Id)!.SyncState);

        // nested on this computer: neither inside another project folder nor containing one, nor the same
        Directory.CreateDirectory(Path.Combine(_projects, "team"));
        Assert.Equal("LocalPath", FieldOf(Valid() with { LocalPath = _projects }));
        Assert.Equal("LocalPath", FieldOf(Valid() with { LocalPath = Path.Combine(_projects, "team") }));
        Assert.Equal("LocalPath", FieldOf(Valid() with { LocalPath = _repo.Base }));
        var sibling = Path.Combine(_repo.Base, "projects-2"); // a name that only begins the same
        Directory.CreateDirectory(sibling);
        RepositoryFolderService.Create(Valid() with { LocalPath = sibling });

        // editing: its own folder is no clash; an empty folder only removes this computer's entry
        var otherComputer = Guid.NewGuid();
        Save(created with { Paths = new Dictionary<Guid, string>(created.Paths) { [otherComputer] = "/Users/anna/Projekte" } });
        var renamed = RepositoryFolderService.Update(created.Id, RepositoryFolderService.ToInput(RepositoryFolderService.Get(created.Id)!) with { Name = "Code" });
        Assert.Equal(("Code", "projects"), (renamed.Name, renamed.Group));
        var notHere = RepositoryFolderService.Update(created.Id, RepositoryFolderService.ToInput(renamed) with { LocalPath = "" });
        Assert.Equal((null, "/Users/anna/Projekte"), (RepositoryFolderService.LocalPath(notHere), notHere.PathOn(otherComputer)));
        Assert.Throws<BusinessException>(() => RepositoryFolderService.Update(Guid.NewGuid(), Valid()));
    }

    [Fact]
    public async Task A_folder_not_set_here_is_a_problem_and_a_deleted_profile_leaves_the_folder()
    {
        var profile = ProfileService.Create(new ProfileInput { DisplayName = "Arbeit", UserName = "Anna", Email = "anna@example.com" });
        var folder = CreateFolder(input => input with { ProfileId = profile.Id });
        ProfileService.Delete(profile.Id);
        Assert.Null(RepositoryFolderService.Get(folder.Id)!.ProfileId);

        var notHere = RepositoryFolderService.Update(folder.Id, RepositoryFolderService.ToInput(RepositoryFolderService.Get(folder.Id)!) with { LocalPath = "" });
        var result = await RepositoryFolderService.ScanAsync(notHere.Id);
        Assert.Equal("Der Projektordner ist auf diesem Computer nicht eingerichtet.", result.Problem);
        Assert.Empty(await RepositoryFolderService.ScanAllAsync()); // only folders set on this computer
        await Assert.ThrowsAsync<BusinessException>(() => RepositoryFolderService.ScanAsync(Guid.NewGuid()));
    }

    [Fact]
    public async Task The_lock_stops_every_change_and_the_background_only_reports()
    {
        Repo("atlas");
        var folder = CreateFolder();
        var added = (await RepositoryFolderService.ScanAsync(folder.Id)).Added.Single();
        Repo("neu");
        AccessPolicy.UsePolicyReaderForTests(name => name == "LockConfiguration");
        try
        {
            Assert.Throws<BusinessException>(() => CreateFolder());
            Assert.Throws<BusinessException>(() => RepositoryFolderService.Update(folder.Id, RepositoryFolderService.ToInput(folder)));
            Assert.Throws<BusinessException>(() => RepositoryFolderService.Delete(folder.Id, removeRepositories: true));
            Assert.Throws<BusinessException>(() => RepositoryFolderService.IgnoreRepository(added.Id));
            await Assert.ThrowsAsync<BusinessException>(() => RepositoryFolderService.ScanAsync(folder.Id));
            await Assert.ThrowsAsync<BusinessException>(() => RepositoryFolderService.ScanAllAsync());

            var background = await RepositoryFolderService.ScanInBackgroundAsync(folder.Id, CancellationToken.None);
            Assert.Equal([GitParsers.NormalizePath(Path.Combine(_projects, "neu"))], background!.NotAdded);
            Assert.Empty(background.Added);
            Assert.True(background.IsBackground);
            Assert.Single(RepositoryService.List());
            Assert.Single(RepositoryFolderService.List());
        }
        finally
        {
            AccessPolicy.UsePolicyReaderForTests(_ => false);
        }
    }

    [Fact]
    public async Task Without_AutoAdd_the_background_only_offers_what_it_found()
    {
        Repo("atlas");
        var folder = CreateFolder(input => input with { AutoAdd = false });
        var background = await RepositoryFolderService.ScanInBackgroundAsync(folder.Id, CancellationToken.None);
        Assert.Equal([GitParsers.NormalizePath(Path.Combine(_projects, "atlas"))], background!.NotAdded);
        Assert.True(background.HasNews);
        Assert.Empty(RepositoryService.List());

        Assert.Equal(["atlas"], Names((await RepositoryFolderService.ScanAsync(folder.Id)).Added)); // the person's scan adds
    }

    [Fact]
    public void The_watcher_counts_only_what_can_change_the_list()
    {
        var repository = Repo(Path.Combine("team", "atlas"));
        using var watcher = new RepositoryFolderWatcher(_projects, 3, name => FolderWalker.IsExcluded(name, RepositoryFolder.DefaultExcludes));
        Assert.True(watcher.IsWatching);
        Assert.True(watcher.Counts(Path.Combine(_projects, "neu")));
        Assert.True(watcher.Counts(Path.Combine(_projects, "team", "neu")));
        Assert.True(watcher.Counts(Path.Combine(_projects, "a", "b", "c")));
        Assert.True(watcher.Counts(Path.Combine(_projects, "a", "b", "c", ".git"))); // a worktree's .git file, a git init
        Assert.True(watcher.Counts(Path.Combine(_projects, ".git")));
        Assert.False(watcher.Counts(Path.Combine(_projects, "a", "b", "c", "d"))); // below the depth
        Assert.False(watcher.Counts(Path.Combine(repository, "src"))); // inside a repository
        Assert.False(watcher.Counts(Path.Combine(repository, ".git", "refs")));
        Assert.False(watcher.Counts(Path.Combine(_projects, "node_modules")));
        Assert.False(watcher.Counts(Path.Combine(_projects, ".cache2", "x")));
        Assert.False(watcher.Counts(_repo.Base));
    }

    [Fact]
    public async Task The_watcher_reports_a_new_repository_once_it_is_quiet()
    {
        using var watcher = new RepositoryFolderWatcher(_projects, 3, debounce: TimeSpan.FromMilliseconds(200));
        var changes = 0;
        watcher.Changed += (_, _) => Interlocked.Increment(ref changes);
        Repo(Path.Combine("team", "neu"));
        await WaitForAsync(() => Volatile.Read(ref changes) > 0);
    }

    [Fact]
    public async Task Start_scans_at_once_and_after_a_change_and_Stop_ends_it()
    {
        Repo("atlas");
        var folder = CreateFolder();
        RepositoryFolderService.WatchDebounce = TimeSpan.FromMilliseconds(200);
        var results = new List<FolderScanResult>();
        void OnScanned(object? sender, FolderScanResult result)
        {
            lock (results)
            {
                results.Add(result);
            }
        }

        RepositoryFolderService.Scanned += OnScanned;
        try
        {
            RepositoryFolderService.Start();
            Assert.True(RepositoryFolderService.IsRunning);
            await WaitForAsync(() => RepositoryService.List().Count == 1); // the scan at start
            Repo(Path.Combine("team", "neu"));
            await WaitForAsync(() => RepositoryService.List().Count == 2); // the watcher
            // the record is saved before the scan ends: Scanned of that scan follows a moment later
            bool AddedNeu()
            {
                lock (results)
                {
                    return results.Any(result => result.FolderId == folder.Id && result.Added.Any(record => record.Name == "neu"));
                }
            }

            await WaitForAsync(AddedNeu);
            lock (results)
            {
                Assert.All(results, result => Assert.True(result.IsBackground));
            }

            RepositoryFolderService.Stop();
            Assert.False(RepositoryFolderService.IsRunning);
        }
        finally
        {
            RepositoryFolderService.Scanned -= OnScanned;
        }
    }

    [Fact]
    public async Task Repositories_already_in_the_list_join_the_folder_their_own_group_and_profile_stay()
    {
        // the usual way in: C:\Source\* is in the list by hand, then C:\Source becomes a Projektordner
        var atlas = await RepositoryService.AddExistingAsync(Repo("atlas"));
        var private_ = await RepositoryService.AddExistingAsync(Repo(Path.Combine("team", "begruesser")));
        private_ = await RepositoryService.UpdateAsync(private_.Id, RepositoryService.ToInput(private_) with { Group = "Privat" });
        var orphan = Save((await RepositoryService.AddExistingAsync(Repo("waise"))) with { FolderId = Guid.NewGuid() }); // its folder is gone
        var ignored = await RepositoryService.AddExistingAsync(Repo("eigene"));
        var profile = ProfileService.Create(new ProfileInput { DisplayName = "Arbeit", UserName = "Anna", Email = "anna@example.com" });
        var folder = CreateFolder(input => input with { ProfileId = profile.Id, Ignored = ["eigene"] });

        // a scan in the background that may not write joins nothing
        AccessPolicy.UsePolicyReaderForTests(name => name == "LockConfiguration");
        try
        {
            await RepositoryFolderService.ScanInBackgroundAsync(folder.Id, CancellationToken.None);
            Assert.Empty(RepositoryFolderService.Repositories(folder.Id));
        }
        finally
        {
            AccessPolicy.UsePolicyReaderForTests(_ => false);
        }

        var result = await RepositoryFolderService.ScanAsync(folder.Id);
        Assert.Empty(result.Added);
        Assert.Equal(["atlas", "begruesser", "eigene", "waise"], Names(result.Known));
        Assert.Equal(["atlas", "begruesser", "waise"], Names(RepositoryFolderService.Repositories(folder.Id)));
        Assert.Equal(("projects", profile.Id), (RepositoryService.Get(atlas.Id)!.Group, RepositoryService.Get(atlas.Id)!.ProfileId));
        Assert.Equal("Privat", RepositoryService.Get(private_.Id)!.Group);
        Assert.Equal(folder.Id, RepositoryService.Get(orphan.Id)!.FolderId);
        Assert.Null(RepositoryService.Get(ignored.Id)!.FolderId); // added by hand although "Nicht mehr aufnehmen": it stays the person's
        Assert.Equal(4, RepositoryService.List().Count);

        // the next scan has nothing to do
        var again = await RepositoryFolderService.ScanAsync(folder.Id);
        Assert.Equal("projects", RepositoryService.Get(atlas.Id)!.Group);
        Assert.Equal(4, again.Known.Count);
    }

    [Fact]
    public async Task Every_way_out_of_the_list_forgets_the_folded_menu_groups()
    {
        var one = Repo("eins");
        var two = Repo("zwei");
        var three = Repo("drei");
        var folder = CreateFolder();
        await RepositoryFolderService.ScanAsync(folder.Id);
        foreach (var root in new[] { one, two, three })
        {
            RepositoryService.RememberCollapsedNavGroups(root, ["Tags", "Branches"]);
        }

        RepositoryFolderService.IgnoreRepository(RepositoryService.FindByPath(one)!.Id);
        Assert.Null(RepositoryService.CollapsedNavGroups(one));
        RepositoryService.Delete(RepositoryService.FindByPath(two)!.Id);
        Assert.Null(RepositoryService.CollapsedNavGroups(two));
        RepositoryFolderService.Delete(folder.Id, removeRepositories: true);
        Assert.Null(RepositoryService.CollapsedNavGroups(three));
        Assert.Empty(RepositoryService.List());
    }

    [Fact]
    public void Update_keeps_the_stored_ignored_list_and_Unignore_takes_one_entry_off()
    {
        var folder = CreateFolder(input => input with { Ignored = ["a", "team/b"] });
        var shown = RepositoryFolderService.ToInput(folder); // a page opens …
        Assert.Null(shown.Ignored);
        Save(RepositoryFolderService.Get(folder.Id)! with { Ignored = ["a", "team/b", "c"] }); // … another computer adds one meanwhile …
        RepositoryFolderService.Update(folder.Id, shown with { Description = "Gespeichert" }); // … and the page saves
        Assert.Equal(["a", "team/b", "c"], RepositoryFolderService.Get(folder.Id)!.Ignored);

        Assert.Equal(["a", "c"], RepositoryFolderService.UnignoreRepository(folder.Id, @"team\b").Ignored);
        Assert.Equal(["a", "c"], RepositoryFolderService.UnignoreRepository(folder.Id, "nicht-da").Ignored);
        Assert.Throws<BusinessException>(() => RepositoryFolderService.UnignoreRepository(Guid.NewGuid(), "a"));
        AccessPolicy.UsePolicyReaderForTests(name => name == "LockConfiguration");
        try
        {
            Assert.Throws<BusinessException>(() => RepositoryFolderService.UnignoreRepository(folder.Id, "a"));
        }
        finally
        {
            AccessPolicy.UsePolicyReaderForTests(_ => false);
        }
    }

    [Fact]
    public void Two_project_folders_cannot_share_a_name()
    {
        var first = RepositoryFolderService.Create(new RepositoryFolderInput { LocalPath = Directory.CreateDirectory(Path.Combine(_projects, "a")).FullName, Name = "Source" });
        var second = Path.Combine(_repo.Base, "zweite", "Source");
        Directory.CreateDirectory(second);
        var twin = Assert.Throws<BusinessException>(() => RepositoryFolderService.Create(new RepositoryFolderInput { LocalPath = second, Name = " source " }));
        Assert.Equal("Name", twin.Field);
        Assert.Contains("„Source“", twin.Message);
        Assert.Equal("Name", Assert.Throws<BusinessException>(() => RepositoryFolderService.Create(new RepositoryFolderInput { LocalPath = second })).Field); // the folder's name
        var other = RepositoryFolderService.Create(new RepositoryFolderInput { LocalPath = second, Name = "Kunden" });
        Assert.Equal("Name", Assert.Throws<BusinessException>(() => RepositoryFolderService.Update(other.Id, RepositoryFolderService.ToInput(other) with { Name = "SOURCE" })).Field);
        RepositoryFolderService.Update(first.Id, RepositoryFolderService.ToInput(first) with { Description = "seinen eigenen Namen behält er" });
    }

    [Fact]
    public async Task A_write_whose_caller_scans_right_after_starts_no_second_scan_in_the_background()
    {
        Repo("atlas");
        var first = CreateFolder();
        var second = Path.Combine(_repo.Base, "zweite");
        await GitService.InitAsync(Path.Combine(second, "dotfiles"));
        await GitService.InitAsync(Path.Combine(second, "tief", "unten", "noch")); // level 3
        var results = new List<FolderScanResult>();
        void OnScanned(object? sender, FolderScanResult result)
        {
            lock (results)
            {
                results.Add(result);
            }
        }

        List<FolderScanResult> Background(Guid id)
        {
            lock (results)
            {
                return results.Where(result => result.FolderId == id && result.IsBackground).ToList();
            }
        }

        RepositoryFolderService.Scanned += OnScanned;
        try
        {
            RepositoryFolderService.Start();
            await WaitForAsync(() => Background(first.Id).Count > 0); // the scan at start is over

            // the form: Create(…, scanFollows: true), then its own scan – it adds what is there, and no background scan races it
            var created = RepositoryFolderService.Create(new RepositoryFolderInput { LocalPath = second, Name = "Zweite", ScanDepth = 1 }, scanFollows: true);
            var own = await RepositoryFolderService.ScanAsync(created.Id);
            Assert.Equal(["dotfiles"], Names(own.Added));
            await Task.Delay(1500);
            Assert.Empty(Background(created.Id));

            // the same with Update (the depth changed, then "Jetzt durchsuchen")
            RepositoryFolderService.Update(created.Id, RepositoryFolderService.ToInput(created) with { ScanDepth = 2 }, scanFollows: true);
            Assert.Empty((await RepositoryFolderService.ScanAsync(created.Id)).Added);
            await Task.Delay(1500);
            Assert.Empty(Background(created.Id));

            // a change without a scan after it (the list's Speichern, the sync) is scanned in the background as before
            RepositoryFolderService.Update(created.Id, RepositoryFolderService.ToInput(RepositoryFolderService.Get(created.Id)!) with { ScanDepth = 3 });
            await WaitForAsync(() => Background(created.Id).Count > 0);
            Assert.Equal(["noch"], Names(Background(created.Id).Single().Added));
        }
        finally
        {
            RepositoryFolderService.Scanned -= OnScanned;
        }
    }

    [Fact]
    public async Task Stop_cancels_a_scan_the_person_started_and_a_folder_removed_during_its_scan_gets_nothing_more()
    {
        Repo("atlas");
        Repo("begruesser");
        var folder = CreateFolder();

        // the app ends while the person's scan waits (or runs): it stops before the store closes
        var hold = await RepositoryFolderService.HoldScansForTestsAsync();
        Task<FolderScanResult> waiting;
        try
        {
            waiting = RepositoryFolderService.ScanAsync(folder.Id);
            RepositoryFolderService.Stop();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => waiting);
        }
        finally
        {
            hold.Dispose();
        }

        Assert.Empty(RepositoryService.List());

        // the folder goes while its scan walks: nothing is added with its id and group
        var removing = new RemoveOnFirstReport(folder.Id);
        var result = await RepositoryFolderService.ScanAsync(folder.Id, removing);
        Assert.True(removing.Removed);
        Assert.Equal("Den Projektordner gibt es nicht mehr.", result.Problem);
        Assert.Empty(result.Added);
        Assert.Empty(RepositoryService.List());
        Assert.Null(RepositoryFolderService.LastScan(folder.Id));
    }

    [Fact]
    public async Task The_join_saves_the_record_as_it_is_now_never_one_removed_or_changed_during_the_scan()
    {
        Repo("aaa"); // new: the scan waits for git here before it reaches the two below
        var renamed = await RepositoryService.AddExistingAsync(Repo("zzz-eins"));
        var removed = await RepositoryService.AddExistingAsync(Repo("zzz-zwei"));
        var folder = CreateFolder();
        RepositoryFolderService.CandidateReachedForTests = path =>
        {
            if (path.EndsWith("aaa", StringComparison.Ordinal))
            {
                // meanwhile: the person renames and favours one and removes the other ("Nicht mehr aufnehmen")
                Save(RepositoryService.Get(renamed.Id)! with { Name = "Umbenannt", IsFavorite = true });
                RepositoryFolderService.IgnoreRepository(removed.Id);
            }
        };
        try
        {
            var result = await RepositoryFolderService.ScanAsync(folder.Id);
            Assert.Equal(["aaa"], Names(result.Added));
            Assert.Equal(["Umbenannt"], Names(result.Known));
            Assert.Equal(["zzz-zwei"], result.Ignored);
        }
        finally
        {
            RepositoryFolderService.CandidateReachedForTests = null;
        }

        var joined = RepositoryService.Get(renamed.Id)!;
        Assert.Equal(("Umbenannt", true, folder.Id), (joined.Name, joined.IsFavorite, joined.FolderId));
        Assert.Null(RepositoryService.Get(removed.Id)); // the tombstone stays a tombstone
        Assert.True(ThixGitStore.StateOf(EntityKind.Repository, removed.Id)!.Value.IsDeleted);
        Assert.Equal(["zzz-zwei"], RepositoryFolderService.Get(folder.Id)!.Ignored);
        Assert.Equal(["Umbenannt", "aaa"], Names(RepositoryService.List()));
    }

    [Fact]
    public async Task A_folder_removed_while_its_scan_runs_joins_nothing_and_keeps_no_repository()
    {
        Repo("aaa");
        var byHand = await RepositoryService.AddExistingAsync(Repo("zzz"));
        var folder = CreateFolder();
        RepositoryFolderService.CandidateReachedForTests = path =>
        {
            if (path.EndsWith("zzz", StringComparison.Ordinal))
            {
                RepositoryFolderService.Delete(folder.Id, removeRepositories: true); // "aaa" was added a moment ago
            }
        };
        try
        {
            var result = await RepositoryFolderService.ScanAsync(folder.Id);
            Assert.Equal("Den Projektordner gibt es nicht mehr.", result.Problem);
        }
        finally
        {
            RepositoryFolderService.CandidateReachedForTests = null;
        }

        var left = Assert.Single(RepositoryService.List());
        Assert.Equal((byHand.Id, null), (left.Id, left.FolderId)); // not joined to the folder that is gone
        Assert.DoesNotContain(RepositoryService.List(), record => record.FolderId == folder.Id);
    }

    [Fact]
    public async Task A_folder_that_is_itself_a_repository_is_refused_and_one_from_before_is_a_problem()
    {
        var root = Repo("mutter");
        Repo(Path.Combine("mutter", "kind"));
        var refused = Assert.Throws<BusinessException>(() => RepositoryFolderService.Create(new RepositoryFolderInput { LocalPath = root }));
        Assert.Equal(("LocalPath", "Der Ordner ist selbst ein Repository – wähle den Ordner, in dem deine Repositories liegen."), (refused.Field, refused.Message));

        // a folder synced from before the check: the scan says why and touches nothing; the walk never takes the root
        var old = Save(new RepositoryFolder { Name = "Alt", Paths = new Dictionary<Guid, string> { [SettingsService.ComputerId] = root } });
        var result = await RepositoryFolderService.ScanAsync(old.Id);
        Assert.Equal(refused.Message, result.Problem);
        Assert.Empty(RepositoryService.List());
        Assert.Empty(FolderWalker.Walk(old.Id, root, 3, [], null, CancellationToken.None).Repositories);
        Assert.Equal("LocalPath", Assert.Throws<BusinessException>(() => RepositoryFolderService.Update(old.Id, RepositoryFolderService.ToInput(old))).Field);
    }

    [Fact]
    public async Task A_link_inside_the_folder_names_the_repository_by_its_real_folder_so_Nicht_mehr_aufnehmen_holds()
    {
        var deep = Repo(Path.Combine("team", "web", "konflikt")); // level 3: beyond the depth of 1
        var link = Path.Combine(_projects, "abkuerzung");
        Link(link, deep);
        try
        {
            var folder = CreateFolder(input => input with { ScanDepth = 1 });
            var added = Assert.Single((await RepositoryFolderService.ScanAsync(folder.Id)).Added);
            Assert.Equal(deep, RepositoryService.LocalPath(added)); // the real folder, as git names it
            Assert.Equal("team/web/konflikt", RepositoryFolderService.RelativePath(folder, added));

            RepositoryService.Delete(added.Id);
            Assert.Equal(["team/web/konflikt"], RepositoryFolderService.Get(folder.Id)!.Ignored);
            var again = await RepositoryFolderService.ScanAsync(folder.Id);
            Assert.Empty(again.Added);
            Assert.Equal(["team/web/konflikt"], again.Ignored);
            Assert.Empty(RepositoryService.List());
        }
        finally
        {
            if (OperatingSystem.IsWindows())
            {
                Directory.Delete(link);
            }
            else
            {
                File.Delete(link);
            }
        }
    }

    [Fact]
    public async Task With_RemoveMissing_a_repository_renamed_inside_the_folder_keeps_its_record()
    {
        var otherComputer = Guid.NewGuid();
        var alone = Repo("atlas-web", origin: "https://github.com/anna/atlas-web.git");
        var shared = Repo("begruesser", origin: "https://github.com/anna/begruesser.git");
        var folder = CreateFolder(input => input with { RemoveMissing = true });
        await RepositoryFolderService.ScanAsync(folder.Id);
        var aloneRecord = RepositoryService.FindByPath(alone)!;
        Save(aloneRecord with { IsFavorite = true, Color = "#10B094", Description = "Die Website" });
        var sharedRecord = RepositoryService.FindByPath(shared)!;
        Save(sharedRecord with { Paths = new Dictionary<Guid, string>(sharedRecord.Paths) { [otherComputer] = "/Users/anna/Code/begruesser" } });

        Directory.Move(alone, Path.Combine(_projects, "atlas"));
        Directory.CreateDirectory(Path.Combine(_projects, "team"));
        Directory.Move(shared, Path.Combine(_projects, "team", "begruesser-neu"));
        var result = await RepositoryFolderService.ScanAsync(folder.Id);
        Assert.Empty(result.Added);
        Assert.Empty(result.Removed);
        Assert.Equal(new[] { aloneRecord.Id, sharedRecord.Id }.Order(), result.Adopted.Select(record => record.Id).Order());

        Assert.Equal(2, RepositoryService.List().Count); // no second record on any computer
        var moved = RepositoryService.Get(aloneRecord.Id)!;
        Assert.Equal((GitParsers.NormalizePath(Path.Combine(_projects, "atlas")), true, "#10B094", "Die Website", false),
            (RepositoryService.LocalPath(moved), moved.IsFavorite, moved.Color, moved.Description, moved.IsMissingHere));
        var movedShared = RepositoryService.Get(sharedRecord.Id)!;
        Assert.Equal((GitParsers.NormalizePath(Path.Combine(_projects, "team", "begruesser-neu")), "/Users/anna/Code/begruesser"),
            (RepositoryService.LocalPath(movedShared), movedShared.PathOn(otherComputer)));
        Assert.Equal(folder.Id, movedShared.FolderId);
    }

    [Fact]
    public async Task With_RemoveMissing_and_AutoAdd_off_the_background_moves_a_renamed_repository_and_only_offers_new_ones()
    {
        var alone = Repo("atlas-web", origin: "https://github.com/anna/atlas-web.git");
        var folder = CreateFolder(input => input with { RemoveMissing = true, AutoAdd = false });
        await RepositoryFolderService.ScanAsync(folder.Id); // the person's scan adds
        var record = RepositoryService.FindByPath(alone)!;
        Save(record with { IsFavorite = true, Color = "#10B094", Description = "Die Website" });

        Directory.Move(alone, Path.Combine(_projects, "atlas"));
        Repo("neu", origin: "https://github.com/anna/neu.git");
        var background = await RepositoryFolderService.ScanInBackgroundAsync(folder.Id, CancellationToken.None);
        Assert.Equal((0, 0, 0), (background!.Added.Count, background.Removed.Count, background.Missing.Count));
        Assert.Equal(record.Id, background.Adopted.Single().Id);
        Assert.Equal([GitParsers.NormalizePath(Path.Combine(_projects, "neu"))], background.NotAdded); // a new one is still only offered

        var moved = Assert.Single(RepositoryService.List());
        Assert.Equal((record.Id, GitParsers.NormalizePath(Path.Combine(_projects, "atlas")), true, "#10B094", "Die Website", folder.Id),
            (moved.Id, RepositoryService.LocalPath(moved), moved.IsFavorite, moved.Color, moved.Description, moved.FolderId));
    }

    [Fact]
    public void Speichern_with_a_profile_gone_elsewhere_saves_and_clears_it()
    {
        var profile = ProfileService.Create(new ProfileInput { DisplayName = "Arbeit", UserName = "Anna", Email = "anna@example.com" });
        var folder = CreateFolder(input => input with { ProfileId = profile.Id });
        ProfileService.Delete(profile.Id);
        // another computer saved the folder with the profile while this one deleted it: the newer folder wins, the profile stays gone
        Save(RepositoryFolderService.Get(folder.Id)! with { ProfileId = profile.Id });

        // the page shows "Standardprofil" (no ProfileId) – a change of another field must save
        var shown = RepositoryFolderService.ToInput(RepositoryFolderService.Get(folder.Id)!) with { ProfileId = null };
        var saved = RepositoryFolderService.UpdateChanges(folder.Id, shown, shown with { Description = "Alles von der Arbeit" });
        Assert.Equal(("Alles von der Arbeit", (Guid?)null), (saved.Description, saved.ProfileId));
        Assert.Null(RepositoryFolderService.Get(folder.Id)!.ProfileId);
    }

    [Fact]
    public void Speichern_of_the_form_writes_only_the_fields_the_person_changed()
    {
        var folder = CreateFolder(input => input with { Name = "Source", Excludes = ["node_modules"] });
        var loaded = RepositoryFolderService.ToInput(folder); // the page opens …
        var synced = Save(RepositoryFolderService.Get(folder.Id)! with { Name = "Code", AutoAdd = false, Excludes = ["bin"] }); // … another computer changes it …

        // … a click on "Jetzt durchsuchen" without a change writes nothing (and syncs nothing)
        var unchanged = RepositoryFolderService.UpdateChanges(folder.Id, loaded, loaded with { Excludes = loaded.Excludes.ToList() }, scanFollows: true);
        Assert.Equal(("Code", false, "bin"), (unchanged.Name, unchanged.AutoAdd, unchanged.Excludes.Single()));
        Assert.Equal(synced.UpdateDate, RepositoryFolderService.Get(folder.Id)!.UpdateDate);

        // … the person changed the depth: only the depth is written, the other computer's changes stay
        var saved = RepositoryFolderService.UpdateChanges(folder.Id, loaded, loaded with { ScanDepth = 5 });
        Assert.Equal(("Code", false, "bin", 5), (saved.Name, saved.AutoAdd, saved.Excludes.Single(), saved.ScanDepth));
        var stored = RepositoryFolderService.Get(folder.Id)!;
        Assert.Equal(("Code", false, 5), (stored.Name, stored.AutoAdd, stored.ScanDepth));
        Assert.Equal("Name", Assert.Throws<BusinessException>(() => RepositoryFolderService.UpdateChanges(folder.Id, loaded, loaded with { Name = new string('x', 101) })).Field);
    }

    /// <summary>A progress that removes the folder at the walk's first report (on the walk's thread, before anything is added).</summary>
    private sealed class RemoveOnFirstReport(Guid folderId) : IProgress<FolderScanProgress>
    {
        public bool Removed { get; private set; }

        public void Report(FolderScanProgress value)
        {
            if (!Removed)
            {
                Removed = true;
                RepositoryFolderService.Delete(folderId, removeRepositories: false);
            }
        }
    }

    // ---- helpers ---------------------------------------------------------------------------------------------------

    private static async Task WaitForAsync(Func<bool> condition)
    {
        var until = DateTime.UtcNow.AddSeconds(20);
        while (!condition())
        {
            Assert.True(DateTime.UtcNow < until, "timed out");
            await Task.Delay(50);
        }
    }

    private static T Save<T>(T entity) where T : ThixGitEntity
    {
        var now = AppClock.Stamp();
        var stamped = entity with { CreateDate = entity.CreateDate == default ? now : entity.CreateDate, UpdateDate = now };
        ThixGitStore.Save(stamped);
        return stamped;
    }

    /// <summary>A link to a folder: a junction on Windows (no privilege needed), a symbolic link elsewhere.</summary>
    private static void Link(string link, string target)
    {
        if (!OperatingSystem.IsWindows())
        {
            Directory.CreateSymbolicLink(link, target);
            return;
        }

        var start = new ProcessStartInfo("cmd.exe") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var argument in new[] { "/c", "mklink", "/J", link, target })
        {
            start.ArgumentList.Add(argument);
        }

        using var process = Process.Start(start)!;
        process.WaitForExit();
        Assert.True(process.ExitCode == 0 && Directory.Exists(link), process.StandardError.ReadToEnd());
    }

    private sealed class Collector<T> : IProgress<T>
    {
        public List<T> Items { get; } = [];

        public void Report(T value)
        {
            lock (Items)
            {
                Items.Add(value);
            }
        }
    }
}
