using ThixGit.Core.Business;
using ThixGit.Core.Git;
using ThixGit.Core.Infrastructure;
using ThixGit.Core.Models;

namespace ThixGit.Tests;

/// <summary>
/// The list of repositories with real git in temporary folders (<see cref="TestRepo"/>): this computer's folder in Paths (the root git names,
/// normalized, compared without case on Windows/macOS), the checks of the form, adding an existing folder (name, origin without credentials,
/// default branch), deleting without touching files, applying the profile, groups, "zuletzt geöffnet", the open tabs and the lock.
/// </summary>
public sealed class RepositoryServiceTests : IDisposable
{
    private readonly TestRepo _repo = new();
    private readonly string _root;

    public RepositoryServiceTests()
    {
        _repo.Commit("Erster", ("README.md", "# Test\n"));
        _root = GitService.OpenAsync(_repo.Root).GetAwaiter().GetResult().Root;
    }

    public void Dispose() => _repo.Dispose();

    private static RepositoryInput Input(string name, string localPath = "") => new() { Name = name, LocalPath = localPath };

    [Fact]
    public async Task A_record_keeps_the_root_of_its_folder_for_this_computer()
    {
        Directory.CreateDirectory(Path.Combine(_root, "src", "deep"));
        var record = await RepositoryService.CreateAsync(Input(" ThixGit ", Path.Combine(_root, "src", "deep") + Path.DirectorySeparatorChar) with
        {
            Group = " Thix ",
            Color = "3",
            IsFavorite = true,
            RemoteUrl = " git@github.com:Real-TTX/ThixGit.git ",
            DefaultBranch = "dev",
        });

        var computer = SettingsService.ComputerId;
        Assert.Equal(("ThixGit", "Thix", "3", true, "git@github.com:Real-TTX/ThixGit.git", "dev"),
            (record.Name, record.Group, record.Color, record.IsFavorite, record.RemoteUrl, record.DefaultBranch));
        Assert.Equal(_root, Assert.Single(record.Paths).Value);
        Assert.Equal(_root, record.PathOn(computer));
        Assert.Equal(_root, RepositoryService.LocalPath(record));
        Assert.True(RepositoryService.ExistsHere(record));
        Assert.Equal(SyncState.Pending, RepositoryService.Get(record.Id)!.SyncState);
        Assert.Equal(_root, RepositoryService.ToInput(record).LocalPath);

        Assert.Equal(record.Id, RepositoryService.FindByPath(_root)!.Id);
        Assert.Equal(record.Id, RepositoryService.FindByPath(_root + Path.DirectorySeparatorChar)!.Id);
        if (OperatingSystem.IsWindows())
        {
            Assert.Equal(record.Id, RepositoryService.FindByPath(_root.ToUpperInvariant())!.Id);
        }

        Assert.Null(RepositoryService.FindByPath(Path.Combine(_root, "src")));
        Assert.Null(RepositoryService.FindByPath(""));

        // a second record of the same folder (also through a subfolder) is refused
        var duplicate = await Assert.ThrowsAsync<BusinessException>(() => RepositoryService.CreateAsync(Input("Nochmal", Path.Combine(_root, "src"))));
        Assert.Equal("LocalPath", duplicate.Field);
        Assert.Contains("ThixGit", duplicate.Message);

        // a record without a folder here: "nicht auf diesem Computer"
        var elsewhere = RepositoryService.Create(Input("Woanders"));
        Assert.Null(RepositoryService.LocalPath(elsewhere));
        Assert.False(RepositoryService.ExistsHere(elsewhere));
        Assert.Empty(elsewhere.Paths);

        // the folder gone: still in the list, but not here
        var gone = record with { Paths = new Dictionary<Guid, string> { [computer] = Path.Combine(_repo.Base, "weg") } };
        Assert.False(RepositoryService.ExistsHere(gone));
    }

    [Fact]
    public async Task The_form_is_checked_field_by_field()
    {
        async Task<string?> FieldOf(RepositoryInput input) => (await Assert.ThrowsAsync<BusinessException>(() => RepositoryService.CreateAsync(input))).Field;

        var plainFolder = Path.Combine(_repo.Base, "kein-repo");
        Directory.CreateDirectory(plainFolder);
        Assert.Equal("Name", await FieldOf(Input(" ")));
        Assert.Equal("Name", await FieldOf(Input(new string('x', 101))));
        Assert.Equal("Description", await FieldOf(Input("A") with { Description = new string('x', 2001) }));
        Assert.Equal("Group", await FieldOf(Input("A") with { Group = new string('x', 101) }));
        Assert.Equal("Color", await FieldOf(Input("A") with { Color = "8" }));
        Assert.Equal("Color", await FieldOf(Input("A") with { Color = "blau" }));
        Assert.Equal("RemoteUrl", await FieldOf(Input("A") with { RemoteUrl = "nicht gültig" }));
        Assert.Equal("RemoteUrl", await FieldOf(Input("A") with { RemoteUrl = "ftp://example.com/a.git" }));
        Assert.Equal("RemoteUrl", await FieldOf(Input("A") with { RemoteUrl = "https://anna:ghp_geheim@github.com/a/b.git" }));
        Assert.Equal("DefaultBranch", await FieldOf(Input("A") with { DefaultBranch = "nicht gültig" }));
        Assert.Equal("DefaultBranch", await FieldOf(Input("A") with { DefaultBranch = "feature..x" }));
        Assert.Equal("ProfileId", await FieldOf(Input("A") with { ProfileId = Guid.NewGuid() }));
        Assert.Equal("LocalPath", await FieldOf(Input("A", Path.Combine(_repo.Base, "gibt-es-nicht"))));
        Assert.Equal("LocalPath", await FieldOf(Input("A", plainFolder)));
        Assert.Empty(RepositoryService.List());

        foreach (var url in new[] { "https://github.com/a/b.git", "http://git.local/a/b.git", "ssh://git@host:2222/a/b.git", "git@github.com:a/b.git",
                     TestRepo.FileUrl(_repo.Base), Path.Combine(_repo.Base, "origin.git") })
        {
            Assert.Equal(url, (await RepositoryService.CreateAsync(Input("Remote") with { RemoteUrl = url })).RemoteUrl);
        }

        await Assert.ThrowsAsync<BusinessException>(() => RepositoryService.UpdateAsync(Guid.NewGuid(), Input("A")));
    }

    [Fact]
    public async Task Updating_changes_only_this_computers_folder()
    {
        var record = await RepositoryService.CreateAsync(Input("ThixGit", _root));
        var otherComputer = Guid.NewGuid();
        ThixGitStore.Save(record with { Paths = new Dictionary<Guid, string>(record.Paths) { [otherComputer] = "/Users/anna/Code/ThixGit" } });

        var moved = await RepositoryService.UpdateAsync(record.Id, RepositoryService.ToInput(RepositoryService.Get(record.Id)!) with { LocalPath = "", Name = "Umbenannt" });
        Assert.Equal("Umbenannt", moved.Name);
        Assert.Null(RepositoryService.LocalPath(moved));
        Assert.Equal("/Users/anna/Code/ThixGit", moved.PathOn(otherComputer));
        Assert.True(moved.UpdateDate > record.UpdateDate);
        Assert.Equal(record.CreateDate, moved.CreateDate);

        var back = RepositoryService.Update(record.Id, RepositoryService.ToInput(moved) with { LocalPath = _root });
        Assert.Equal((_root, "/Users/anna/Code/ThixGit"), (RepositoryService.LocalPath(back), back.PathOn(otherComputer)));

        // its own folder again is no duplicate
        RepositoryService.Update(record.Id, RepositoryService.ToInput(back) with { Description = "Git-Client" });
        Assert.Equal("Git-Client", RepositoryService.Get(record.Id)!.Description);
    }

    [Fact]
    public async Task Adding_a_folder_takes_its_name_origin_and_default_branch()
    {
        // no origin: the current branch
        var plain = await RepositoryService.AddExistingAsync(Path.Combine(_root));
        Assert.Equal((Path.GetFileName(_root), "", "main", _root), (plain.Name, plain.RemoteUrl, plain.DefaultBranch, RepositoryService.LocalPath(plain)));
        Assert.Equal(plain.Id, (await RepositoryService.AddExistingAsync(_root + Path.DirectorySeparatorChar)).Id); // no second record
        Assert.Single(RepositoryService.List());

        // a clone: origin's address and origin/HEAD, even with another branch checked out
        var bare = _repo.Bare();
        await GitService.AddRemoteAsync(_root, "origin", TestRepo.FileUrl(bare));
        await GitService.PushAsync(_root, new PushRequest("origin", "main", SetUpstream: true), null);
        var clone = await GitService.CloneAsync(TestRepo.FileUrl(bare), Path.Combine(_repo.Base, "klon"), null);
        await GitService.CreateBranchAsync(clone, "feature/x", "HEAD", checkout: true);
        var cloned = await RepositoryService.AddExistingAsync(clone);
        Assert.Equal(("klon", TestRepo.FileUrl(bare), "main"), (cloned.Name, cloned.RemoteUrl, cloned.DefaultBranch));

        // a token in origin's address never reaches the record (it would go to the cloud)
        var secret = _repo.Init("geheim");
        _repo.GitIn(secret, "remote", "add", "origin", "https://anna:ghp_geheim@example.com/team/geheim.git");
        var withoutToken = await RepositoryService.AddExistingAsync(secret);
        Assert.Equal("https://example.com/team/geheim.git", withoutToken.RemoteUrl);
        Assert.DoesNotContain("ghp_", ThixGitStore.ReadData(EntityKind.Repository, withoutToken.Id));

        // a record another computer added (same origin, no folder here) gets this folder instead of a second record
        var otherComputer = Guid.NewGuid();
        var fromLaptop = new RepositoryRecord
        {
            Name = "Notizen",
            RemoteUrl = "git@github.com:anna/notes.git",
            Paths = new Dictionary<Guid, string> { [otherComputer] = "/Users/anna/notes" },
        };
        ThixGitStore.Save(fromLaptop);
        var notes = _repo.Init("notes-hier");
        _repo.GitIn(notes, "remote", "add", "origin", "https://github.com/anna/notes");
        var joined = await RepositoryService.AddExistingAsync(notes);
        Assert.Equal(fromLaptop.Id, joined.Id);
        Assert.Equal(("Notizen", "/Users/anna/notes"), (joined.Name, joined.PathOn(otherComputer)));
        Assert.Equal((await GitService.OpenAsync(notes)).Root, RepositoryService.LocalPath(joined));
        Assert.Equal(4, RepositoryService.List().Count);

        Assert.Equal("path", (await Assert.ThrowsAsync<BusinessException>(() => RepositoryService.AddExistingAsync(Path.Combine(_repo.Base, "home")))).Field);
    }

    [Fact]
    public async Task Deleting_removes_the_record_never_the_files()
    {
        var record = await RepositoryService.AddExistingAsync(_root);
        var changes = new List<DataChange>();
        void Record(object? sender, DataChange change) => changes.Add(change);
        DataEvents.Changed += Record;
        try
        {
            RepositoryService.Delete(record.Id);
            RepositoryService.Delete(record.Id); // gone already: nothing happens
        }
        finally
        {
            DataEvents.Changed -= Record;
        }

        Assert.Null(RepositoryService.Get(record.Id));
        Assert.Contains(ThixGitStore.Pending(10), row => row.Id == record.Id && row.IsDeleted);
        Assert.Equal(new DataChange(EntityKind.Repository, record.Id), Assert.Single(changes));
        Assert.True(File.Exists(Path.Combine(_root, "README.md")));
        Assert.True(Directory.Exists(Path.Combine(_root, ".git")));
    }

    [Fact]
    public async Task Applying_the_profile_writes_the_identity_into_the_local_config()
    {
        var record = await RepositoryService.AddExistingAsync(_root);
        Assert.Equal("ProfileId", (await Assert.ThrowsAsync<BusinessException>(() => RepositoryService.ApplyProfileAsync(record.Id))).Field); // no profile yet

        var standard = ProfileService.Create(new ProfileInput { DisplayName = "Privat", UserName = "Anna Privat", Email = "anna@privat.example" });
        var work = ProfileService.Create(new ProfileInput
        {
            DisplayName = "Arbeit",
            UserName = "Anna Berger",
            Email = "anna@firma.example",
            SigningFormat = SigningFormat.Ssh,
            SigningKey = "ssh-ed25519 AAAAC3NzaC1lZDI1NTE5AAAAIExample anna@firma",
        });

        await RepositoryService.ApplyProfileAsync(record.Id); // none named: the default
        Assert.Equal("anna@privat.example", await LocalConfigAsync("user.email"));
        Assert.Null(await LocalConfigAsync("user.signingkey"));

        await RepositoryService.UpdateAsync(record.Id, RepositoryService.ToInput(record) with { ProfileId = work.Id });
        await RepositoryService.ApplyProfileAsync(record.Id);
        Assert.Equal(("Anna Berger", "anna@firma.example", "ssh-ed25519 AAAAC3NzaC1lZDI1NTE5AAAAIExample anna@firma", "ssh"),
            (await LocalConfigAsync("user.name"), await LocalConfigAsync("user.email"), await LocalConfigAsync("user.signingkey"), await LocalConfigAsync("gpg.format")));
        Assert.Equal(standard.Id, ProfileService.Default()!.Id);

        var elsewhere = RepositoryService.Create(new RepositoryInput { Name = "Woanders" });
        Assert.Equal("LocalPath", (await Assert.ThrowsAsync<BusinessException>(() => RepositoryService.ApplyProfileAsync(elsewhere.Id))).Field);
        await Assert.ThrowsAsync<BusinessException>(() => RepositoryService.ApplyProfileAsync(Guid.NewGuid()));
    }

    [Fact]
    public async Task Groups_last_opened_open_tabs_and_the_clone_folder()
    {
        RepositoryService.Create(Input("A") with { Group = "Thix" });
        RepositoryService.Create(Input("B") with { Group = "arbeit" });
        RepositoryService.Create(Input("C") with { Group = "thix" });
        var record = await RepositoryService.CreateAsync(Input("D", _root));
        Assert.Equal(["arbeit", "Thix"], RepositoryService.Groups());

        Assert.Null(record.LastOpened);
        AppClock.Pin(new DateTimeOffset(2026, 12, 15, 10, 0, 0, TimeSpan.Zero));
        RepositoryService.MarkOpened(record.Id);
        Assert.Equal(new DateTimeOffset(2026, 12, 15, 10, 0, 0, TimeSpan.Zero), RepositoryService.Get(record.Id)!.LastOpened);
        RepositoryService.MarkOpened(Guid.NewGuid()); // gone: nothing

        // the open repository (one at a time): normalized as git writes it (macOS: /private/var), blank = none
        RepositoryService.RememberCurrentRepository(_root + Path.DirectorySeparatorChar);
        Assert.Equal(_root, SettingsService.Get().CurrentRepository);
        RepositoryService.RememberCurrentRepository(Path.Combine(_repo.Base, "zwei"));
        Assert.Equal(GitParsers.NormalizePath(Path.Combine(_repo.Base, "zwei")), SettingsService.Get().CurrentRepository);
        RepositoryService.RememberCurrentRepository(" ");
        Assert.Equal("", SettingsService.Get().CurrentRepository);

        // the folded groups of the menu per repository
        Assert.Null(RepositoryService.CollapsedNavGroups(_root));
        RepositoryService.RememberCollapsedNavGroups(_root + Path.DirectorySeparatorChar, ["Tags", "remote:origin", "Tags"]);
        Assert.Equal(["Tags", "remote:origin"], RepositoryService.CollapsedNavGroups(_root));
        RepositoryService.RememberCollapsedNavGroups(_root, []);
        Assert.Empty(RepositoryService.CollapsedNavGroups(_root)!);

        // settings.json does not grow for ever: a removed repository takes its folds along; beyond the limit only the list's repositories keep theirs
        var listed = await RepositoryService.AddExistingAsync(_root);
        RepositoryService.RememberCollapsedNavGroups(_root, ["Tags"]);
        RepositoryService.Delete(listed.Id);
        Assert.Null(RepositoryService.CollapsedNavGroups(_root));
        for (var number = 0; number < RepositoryService.MaxRememberedNavGroups + 5; number++)
        {
            RepositoryService.RememberCollapsedNavGroups(Path.Combine(_repo.Base, $"worktree-{number}"), ["Tags"]);
        }

        Assert.True(SettingsService.Get().CollapsedNavGroups.Count <= RepositoryService.MaxRememberedNavGroups);

        Assert.Equal(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Git"), RepositoryService.CloneFolder());
        SettingsService.Update(settings => settings with { CloneFolder = _repo.Base });
        Assert.Equal(_repo.Base, RepositoryService.CloneFolder());
        Assert.Equal("CloneFolder", Assert.Throws<BusinessException>(() => SettingsService.Update(settings => settings with { CloneFolder = "relativ" })).Field);
    }

    [Fact]
    public async Task The_policy_LockConfiguration_makes_the_list_read_only_but_remembers_what_was_opened()
    {
        var record = await RepositoryService.AddExistingAsync(_root);
        AccessPolicy.UsePolicyReaderForTests(name => name == "LockConfiguration");
        Assert.Contains("LockConfiguration", (await Assert.ThrowsAsync<BusinessException>(() => RepositoryService.CreateAsync(Input("X")))).Message);
        await Assert.ThrowsAsync<BusinessException>(() => RepositoryService.UpdateAsync(record.Id, RepositoryService.ToInput(record) with { Name = "Y" }));
        await Assert.ThrowsAsync<BusinessException>(() => RepositoryService.AddExistingAsync(_root));
        Assert.Throws<BusinessException>(() => RepositoryService.Delete(record.Id));
        RepositoryService.MarkOpened(record.Id);
        RepositoryService.RememberCurrentRepository(_root);
        RepositoryService.RememberCollapsedNavGroups(_root, ["Tags"]);
        Assert.NotNull(RepositoryService.Get(record.Id)!.LastOpened);
        Assert.Equal(_root, SettingsService.Get().CurrentRepository);
    }

    private async Task<string?> LocalConfigAsync(string key)
    {
        var result = await GitCli.RunAsync(_root, ["config", "--local", "--get", key], new GitRunOptions { IsRead = true, Check = false });
        return result.Succeeded ? result.Output.Trim() : null;
    }
}
