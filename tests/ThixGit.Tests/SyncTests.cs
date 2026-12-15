using MatCloud.Contract;
using ThixGit.Core.Business;
using ThixGit.Core.Infrastructure;
using ThixGit.Core.Models;

namespace ThixGit.Tests;

/// <summary>
/// The sync with MatCloud's general sync (app "git") against <see cref="FakeCloud"/>: two computers of one account (two data folders) that see
/// the same repositories, profiles and accounts – each computer with its own folder of a repository – while the token of an account stays on the
/// computer it was typed on; the sign-in in the browser and the hand-over of MatLauncher.
/// </summary>
public sealed class SyncTests : IDisposable
{
    private const string Server = "https://cloud.example.test";

    private readonly TestData _data = new();
    private readonly FakeCloud _cloud = new();
    private readonly Device _anna;
    private readonly Device _laptop;

    public SyncTests()
    {
        CloudClient.HandlerForTests = () => _cloud;
        _anna = new Device(Path.Combine(_data.Folder, "anna-pc"), "ANNA-PC");
        _laptop = new Device(Path.Combine(_data.Folder, "laptop"), "LAPTOP");
    }

    public void Dispose()
    {
        GitCli.EnvironmentForTests = null;
        AppInfo.Pin(null);
        _data.Dispose();
    }

    private const string Token = "ghp_bleibt-auf-anna-pc-42";

    [Fact]
    public async Task What_the_services_add_on_one_computer_arrives_on_the_other_with_its_deletes_but_never_the_token()
    {
        await _anna.ConnectAsync();
        var annaComputer = SettingsService.ComputerId;
        var profile = ProfileService.Create(new ProfileInput { DisplayName = "Privat", UserName = "Anna Berger", Email = "anna@example.com" });
        var account = AccountService.Create(new AccountInput { Name = "GitHub", Kind = HostingKind.GitHub, UserName = "anna", Token = Token });
        var annaRoot = InitRepository("anna-thixgit");
        var added = await RepositoryService.AddExistingAsync(annaRoot);
        var repository = await RepositoryService.UpdateAsync(added.Id, RepositoryService.ToInput(added) with
        {
            ProfileId = profile.Id,
            RemoteUrl = "https://github.com/Real-TTX/ThixGit.git",
            Group = "Thix",
        });
        await _anna.SyncAsync();

        // the laptop: the repository "nicht auf diesem Computer", ANNA-PC's folder kept; the profile; the account without its token
        await _laptop.ConnectAsync();
        await _laptop.SyncAsync();
        var laptopComputer = SettingsService.ComputerId;
        var seen = Assert.Single(RepositoryService.List());
        Assert.Equal(("anna-thixgit", "Thix", profile.Id), (seen.Name, seen.Group, seen.ProfileId));
        Assert.Null(RepositoryService.LocalPath(seen));
        Assert.False(RepositoryService.ExistsHere(seen));
        Assert.Equal(annaRoot, seen.PathOn(annaComputer));
        Assert.Equal((profile.Id, "anna@example.com"), (ProfileService.Default()!.Id, ProfileService.Default()!.Email));
        var accountHere = Assert.Single(AccountService.List());
        Assert.Equal((account.Id, "anna", "https://github.com"), (accountHere.Id, accountHere.UserName, accountHere.BaseUrl));
        Assert.False(AccountService.HasToken(accountHere)); // "Token fehlt auf diesem Computer"
        Assert.Null(AccountService.Token(accountHere));
        Assert.Equal(account.Id, HostingService.Match(seen.RemoteUrl)!.Account.Id);

        // cloned on the laptop: its folder joins, ANNA-PC keeps its own
        var laptopRoot = InitRepository("laptop-thixgit");
        await RepositoryService.UpdateAsync(seen.Id, RepositoryService.ToInput(seen) with { LocalPath = laptopRoot });
        await _laptop.SyncAsync();
        await _anna.SyncAsync();
        var back = RepositoryService.Get(repository.Id)!;
        Assert.Equal((annaRoot, laptopRoot), (RepositoryService.LocalPath(back), back.PathOn(laptopComputer)));
        Assert.Equal(Token, AccountService.Token(AccountService.Get(account.Id)!));

        // deleted on ANNA-PC: gone on the laptop, the repository uses the default profile
        AccountService.Delete(account.Id);
        ProfileService.Delete(profile.Id);
        await _anna.SyncAsync();
        await _laptop.SyncAsync();
        Assert.Empty(AccountService.List());
        Assert.Empty(ProfileService.List());
        Assert.Null(RepositoryService.Get(repository.Id)!.ProfileId);

        // removed from the list on the laptop: gone on ANNA-PC, the folders stay
        RepositoryService.Delete(repository.Id);
        await _laptop.SyncAsync();
        await _anna.SyncAsync();
        Assert.Empty(RepositoryService.List());
        Assert.True(Directory.Exists(Path.Combine(annaRoot, ".git")) && Directory.Exists(Path.Combine(laptopRoot, ".git")));

        // the token: in no item of the cloud, in no log of either computer
        Assert.NotEmpty(_cloud.Items);
        Assert.DoesNotContain(_cloud.Items.Values, item => item.Data?.Contains("ghp_", StringComparison.Ordinal) == true);
        var logs = Directory.GetFiles(_data.Folder, "*.log", SearchOption.AllDirectories);
        Assert.NotEmpty(logs);
        Assert.All(logs, log => Assert.DoesNotContain(Token, File.ReadAllText(log)));
    }

    [Fact]
    public async Task A_newer_change_made_without_this_computers_folder_keeps_the_folder()
    {
        await _anna.ConnectAsync();
        var annaComputer = SettingsService.ComputerId;
        var annaRoot = InitRepository("anna");
        var repository = await RepositoryService.AddExistingAsync(annaRoot);
        await _anna.SyncAsync();
        await _laptop.ConnectAsync();
        await _laptop.SyncAsync();
        var laptopComputer = SettingsService.ComputerId;
        var start = AppClock.Stamp();

        // the laptop adds its folder; ANNA-PC renames it later without having seen that
        var laptopRoot = InitRepository("laptop");
        AppClock.Pin(start.AddHours(1));
        await RepositoryService.UpdateAsync(repository.Id, RepositoryService.ToInput(RepositoryService.Get(repository.Id)!) with { LocalPath = laptopRoot });
        await _laptop.SyncAsync();
        _anna.Use();
        AppClock.Pin(start.AddHours(2));
        RepositoryService.Update(repository.Id, RepositoryService.ToInput(RepositoryService.Get(repository.Id)!) with { Name = "Umbenannt" });
        await _anna.SyncAsync(); // the rename is newer: it wins in the cloud – without the laptop's folder

        await _laptop.SyncAsync(); // the laptop keeps its folder and sends it up again
        var onLaptop = RepositoryService.Get(repository.Id)!;
        Assert.Equal(("Umbenannt", laptopRoot, annaRoot), (onLaptop.Name, RepositoryService.LocalPath(onLaptop), onLaptop.PathOn(annaComputer)));
        await _anna.SyncAsync();
        var onAnna = RepositoryService.Get(repository.Id)!;
        Assert.Equal(("Umbenannt", annaRoot, laptopRoot), (onAnna.Name, RepositoryService.LocalPath(onAnna), onAnna.PathOn(laptopComputer)));
        Assert.Equal(SyncState.Synced, onAnna.SyncState);
    }

    [Fact]
    public async Task A_project_folder_has_each_computers_own_folder_and_the_second_computer_adopts_its_repositories_by_origin()
    {
        // ANNA-PC: C:\…\anna\Source with two clones
        await _anna.ConnectAsync();
        var annaComputer = SettingsService.ComputerId;
        var annaSource = Path.Combine(_data.Folder, "repositories", "anna-source");
        InitRepository(Path.Combine("anna-source", "atlas"), "https://github.com/anna/atlas.git");
        InitRepository(Path.Combine("anna-source", "kunden", "begruesser"), "git@github.com:anna/begruesser.git");
        var folder = RepositoryFolderService.Create(new RepositoryFolderInput { Name = "Source", LocalPath = annaSource, Group = "Code" });
        var first = await RepositoryFolderService.ScanAsync(folder.Id);
        Assert.Equal(2, first.Added.Count);
        await _anna.SyncAsync();
        Assert.Contains(_cloud.Items.Keys, key => key == ("folders", folder.Id.ToString("D")));

        // the laptop: the folder without a folder here, its repositories "nicht auf diesem Computer"
        await _laptop.ConnectAsync();
        await _laptop.SyncAsync();
        var laptopComputer = SettingsService.ComputerId;
        var seen = Assert.Single(RepositoryFolderService.List());
        Assert.Equal(("Source", "Code", null), (seen.Name, seen.Group, RepositoryFolderService.LocalPath(seen)));
        Assert.Equal(GitParsers.NormalizePath(annaSource), seen.PathOn(annaComputer));
        Assert.All(RepositoryService.List(), record => Assert.Equal((folder.Id, null, false), (record.FolderId, RepositoryService.LocalPath(record), record.IsMissingHere)));
        Assert.Equal("Der Projektordner ist auf diesem Computer nicht eingerichtet.", (await RepositoryFolderService.ScanAsync(folder.Id)).Problem);

        // its own copy (other folder names, the same origins, one repository more) – adopted, not doubled
        var laptopSource = Path.Combine(_data.Folder, "repositories", "laptop-code");
        var laptopAtlas = InitRepository(Path.Combine("laptop-code", "atlas-web"), "https://github.com/anna/atlas.git");
        InitRepository(Path.Combine("laptop-code", "begruesser"), "ssh://git@github.com/anna/begruesser.git");
        InitRepository(Path.Combine("laptop-code", "nur-hier"));
        RepositoryFolderService.Update(folder.Id, RepositoryFolderService.ToInput(seen) with { LocalPath = laptopSource });
        var onLaptop = await RepositoryFolderService.ScanAsync(folder.Id);
        Assert.Equal(2, onLaptop.Adopted.Count);
        Assert.Equal("nur-hier", Assert.Single(onLaptop.Added).Name);
        Assert.Equal(3, RepositoryService.List().Count);
        var atlas = RepositoryService.List().Single(record => record.RemoteUrl == "https://github.com/anna/atlas.git");
        Assert.Equal(("atlas", laptopAtlas), (atlas.Name, RepositoryService.LocalPath(atlas)));
        await _laptop.SyncAsync();

        // back on ANNA-PC: both folders of the project folder and of the repositories, ANNA-PC's own kept
        await _anna.SyncAsync();
        var back = RepositoryFolderService.Get(folder.Id)!;
        Assert.Equal((GitParsers.NormalizePath(annaSource), GitParsers.NormalizePath(laptopSource)), (RepositoryFolderService.LocalPath(back), back.PathOn(laptopComputer)));
        var atlasHere = RepositoryService.Get(atlas.Id)!;
        Assert.Equal(laptopAtlas, atlasHere.PathOn(laptopComputer));
        Assert.StartsWith(GitParsers.NormalizePath(annaSource), RepositoryService.LocalPath(atlasHere)!, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(3, RepositoryService.List().Count); // "nur-hier" is not on ANNA-PC: no folder here, not missing
        Assert.False(RepositoryService.List().Single(record => record.Name == "nur-hier").IsMissingHere);
        var again = await RepositoryFolderService.ScanAsync(folder.Id);
        Assert.Equal((0, 0, 2), (again.Added.Count, again.Adopted.Count, again.Known.Count));
    }

    /// <summary>A git repository in the test's folder (below "repositories") with an origin.</summary>
    private string InitRepository(string name, string? origin)
    {
        var root = InitRepository(name);
        if (origin is not null)
        {
            GitCli.RunAsync(root, ["remote", "add", "origin", origin]).GetAwaiter().GetResult();
        }

        return root;
    }

    /// <summary>A git repository in the test's folder, git isolated from the person's configuration.</summary>
    private string InitRepository(string name)
    {
        var home = Path.Combine(_data.Folder, "git-home");
        Directory.CreateDirectory(home);
        var config = Path.Combine(home, ".gitconfig");
        if (!File.Exists(config))
        {
            File.WriteAllText(config, "[init]\n\tdefaultBranch = main\n[safe]\n\tdirectory = *\n[core]\n\tautocrlf = false\n");
        }

        GitCli.EnvironmentForTests = () => new Dictionary<string, string>
        {
            ["GIT_CONFIG_GLOBAL"] = config,
            ["GIT_CONFIG_NOSYSTEM"] = "1",
            ["HOME"] = home,
            ["XDG_CONFIG_HOME"] = Path.Combine(home, ".config"),
            ["GIT_AUTHOR_NAME"] = "Anna Berger",
            ["GIT_AUTHOR_EMAIL"] = "anna@example.com",
            ["GIT_COMMITTER_NAME"] = "Anna Berger",
            ["GIT_COMMITTER_EMAIL"] = "anna@example.com",
        };
        var root = GitService.InitAsync(Path.Combine(_data.Folder, "repositories", name)).GetAwaiter().GetResult();
        return GitService.OpenAsync(root).GetAwaiter().GetResult().Root;
    }

    [Fact]
    public async Task Two_computers_of_one_account_share_repositories_profiles_and_accounts_but_not_the_token()
    {
        await _anna.ConnectAsync();
        var annaComputer = SettingsService.ComputerId;
        var profile = Save(new GitProfile { DisplayName = "Privat", UserName = "Anna Berger", Email = "anna@example.com", IsDefault = true });
        var account = Save(new HostingAccount { Name = "GitHub", Kind = HostingKind.GitHub, UserName = "anna" });
        SecretService.Save(account.SecretKey, "ghp_nur-hier");
        var repository = Save(new RepositoryRecord
        {
            Name = "ThixGit",
            RemoteUrl = "https://github.com/Real-TTX/ThixGit.git",
            ProfileId = profile.Id,
            Paths = new Dictionary<Guid, string> { [annaComputer] = @"C:\Code\ThixGit" },
        });
        await _anna.SyncAsync();

        await _laptop.ConnectAsync();
        await _laptop.SyncAsync();
        var laptopComputer = SettingsService.ComputerId;
        Assert.NotEqual(annaComputer, laptopComputer);
        var seen = Assert.Single(ThixGitStore.Load<RepositoryRecord>());
        Assert.Equal(("ThixGit", profile.Id, SyncState.Synced), (seen.Name, seen.ProfileId, seen.SyncState));
        Assert.Null(seen.PathOn(laptopComputer)); // "Auf diesem Computer klonen"
        Assert.Equal("anna@example.com", Assert.Single(ThixGitStore.Load<GitProfile>()).Email);
        Assert.Equal(account.Id, Assert.Single(ThixGitStore.Load<HostingAccount>()).Id);
        Assert.Null(SecretService.Read(account.SecretKey)); // "Token fehlt auf diesem Computer"

        // cloned on the laptop: its own folder joins, ANNA-PC keeps its own
        Save(seen with { Paths = new Dictionary<Guid, string>(seen.Paths) { [laptopComputer] = "/Users/anna/Code/ThixGit" } });
        await _laptop.SyncAsync();
        await _anna.SyncAsync();
        var back = ThixGitStore.Find<RepositoryRecord>(repository.Id)!;
        Assert.Equal((@"C:\Code\ThixGit", "/Users/anna/Code/ThixGit"), (back.PathOn(annaComputer), back.PathOn(laptopComputer)));
        Assert.Equal("ghp_nur-hier", SecretService.Read(account.SecretKey));

        // removed on ANNA-PC, gone on the laptop
        ThixGitStore.Delete(EntityKind.Account, account.Id, AppClock.Stamp(), keepTombstone: true);
        await _anna.SyncAsync();
        await _laptop.SyncAsync();
        Assert.Empty(ThixGitStore.Load<HostingAccount>());
        Assert.DoesNotContain(_cloud.Items.Values, item => item.Data?.Contains("ghp_", StringComparison.Ordinal) == true);
    }

    [Fact]
    public async Task The_items_in_the_cloud_are_the_records_as_json_in_their_collections_and_the_newer_change_wins()
    {
        await _anna.ConnectAsync();
        var profile = Save(new GitProfile { DisplayName = "Arbeit", UserName = "Anna", Email = "anna@firma.example" });
        await _anna.SyncAsync();
        var item = _cloud.Items[("profiles", profile.Id.ToString("D"))];
        Assert.Contains("\"email\":\"anna@firma.example\"", item.Data);
        Assert.DoesNotContain("ProtectedSecrets", item.Data);
        Assert.All(_cloud.Items.Keys, key => Assert.Contains(key.Collection, new[] { "repositories", "profiles", "accounts" }));

        // a newer change in the cloud wins over an older one here; an older one does not
        var newer = profile with { Email = "anna@neu.example", UpdateDate = profile.UpdateDate.AddMinutes(5) };
        _cloud.Put("profiles", profile.Id.ToString("D"), System.Text.Json.JsonSerializer.Serialize(newer, ThixGitStore.Json), newer.UpdateDate);
        await _anna.SyncAsync();
        Assert.Equal("anna@neu.example", ThixGitStore.Find<GitProfile>(profile.Id)!.Email);
        _cloud.Put("profiles", profile.Id.ToString("D"), System.Text.Json.JsonSerializer.Serialize(profile, ThixGitStore.Json), profile.UpdateDate.AddMinutes(1));
        await _anna.SyncAsync();
        Assert.Equal("anna@neu.example", ThixGitStore.Find<GitProfile>(profile.Id)!.Email);

        // a profile deleted here (after the newer change) leaves a tombstone in the cloud
        ThixGitStore.Delete(EntityKind.Profile, profile.Id, newer.UpdateDate.AddMinutes(1), keepTombstone: true);
        await _anna.SyncAsync();
        Assert.True(_cloud.Items[("profiles", profile.Id.ToString("D"))].IsDeleted);
    }

    [Fact]
    public async Task The_sign_in_in_the_browser_shows_a_code_and_connects_when_it_is_approved()
    {
        _anna.Use();
        DeviceLinkStart? shown = null;
        string? opened = null;
        var signIn = SyncService.ConnectInBrowserAsync(Server, "ANNA-PC", start =>
        {
            shown = start;
            _cloud.Approve(start.Code);
        }, address => opened = address);
        Assert.True(await signIn.WaitAsync(TimeSpan.FromSeconds(20)));
        SyncService.Stop();
        Assert.NotNull(shown);
        Assert.Equal(shown!.VerificationUrl, opened);
        Assert.True(SettingsService.Get().Cloud.IsConnected);
        Assert.Equal(FakeCloud.UserName, SettingsService.Get().Cloud.UserName);
        Assert.Contains(_cloud.UserAgents, agent => agent.StartsWith("ThixGit/", StringComparison.Ordinal));

        await SyncService.DisconnectAsync();
        Assert.False(SettingsService.Get().Cloud.IsConnected);
    }

    [Fact]
    public async Task The_sign_in_MatLauncher_left_connects_once_and_is_removed()
    {
        _anna.Use();
        var pollToken = _cloud.LeaveHandoff("ANNA-PC");
        CloudHandoff.Write(AppInfo.CloudAppId, new DeviceHandoff(Server, pollToken, FakeCloud.UserName, DateTimeOffset.UtcNow.AddMinutes(5)));
        Assert.NotNull(CloudHandoff.Find(AppInfo.CloudAppId));

        Assert.Equal(FakeCloud.DisplayName, await SyncService.ConnectFromLauncherAsync());
        SyncService.Stop();
        Assert.True(SettingsService.Get().Cloud.IsConnected);
        Assert.Null(CloudHandoff.Find(AppInfo.CloudAppId));
        Assert.Null(await SyncService.ConnectFromLauncherAsync());
    }

    [Fact]
    public async Task The_policy_DisableCloud_refuses_the_sign_in()
    {
        _anna.Use();
        AccessPolicy.UsePolicyReaderForTests(name => name == "DisableCloud");
        await Assert.ThrowsAsync<BusinessException>(() => SyncService.ConnectAsync(Server, FakeCloud.UserName, FakeCloud.Password, "ANNA-PC"));
        Assert.False(SettingsService.Get().Cloud.IsConnected);
    }

    [Fact]
    public async Task An_account_changed_elsewhere_does_not_take_this_computers_token_along_and_a_delete_forgets_it()
    {
        await _anna.ConnectAsync();
        var account = AccountService.Create(new AccountInput { Name = "Firma", Kind = HostingKind.Gitea, BaseUrl = "https://git.firma.de", UserName = "anna", Token = Token });
        await _anna.SyncAsync();
        await _laptop.ConnectAsync();
        await _laptop.SyncAsync();

        // the laptop (no token there) points the account at another server; on ANNA-PC the token is not used for it
        var onLaptop = AccountService.Get(account.Id)!;
        AccountService.Update(account.Id, AccountService.ToInput(onLaptop) with { BaseUrl = "https://git.privat.example" });
        await _laptop.SyncAsync();
        await _anna.SyncAsync();
        var moved = AccountService.Get(account.Id)!;
        Assert.Equal("https://git.privat.example", moved.BaseUrl);
        Assert.Null(AccountService.Token(moved));
        Assert.True(AccountService.IsTokenForOtherAddress(moved));
        Assert.Null(CredentialService.AnswerCredential(new CredentialRequest("https", "git.privat.example", null, "anna")));

        // records of the cloud without a valid kind or address are not taken; an address is kept normalized
        var json = System.Text.Json.JsonSerializer.Serialize(moved with { BaseUrl = "ftp://git.firma.de" }, ThixGitStore.Json);
        _cloud.Put("accounts", account.Id.ToString("D"), json, moved.UpdateDate.AddMinutes(1));
        _cloud.Put("accounts", account.Id.ToString("D"), json.Replace("ftp://git.firma.de", "https://git.firma.de", StringComparison.Ordinal).Replace("\"kind\":\"Gitea\"", "\"kind\":99", StringComparison.Ordinal), moved.UpdateDate.AddMinutes(2));
        await _anna.SyncAsync();
        Assert.Equal("https://git.privat.example", AccountService.Get(account.Id)!.BaseUrl);
        var back = moved with { BaseUrl = "HTTPS://Git.Firma.DE/" };
        _cloud.Put("accounts", account.Id.ToString("D"), System.Text.Json.JsonSerializer.Serialize(back, ThixGitStore.Json), moved.UpdateDate.AddMinutes(3));
        await _anna.SyncAsync();
        Assert.Equal("https://git.firma.de", AccountService.Get(account.Id)!.BaseUrl);
        Assert.Equal(Token, AccountService.Token(AccountService.Get(account.Id)!)); // its own address again: the token works

        // deleted on the laptop: the token on ANNA-PC goes with it
        await _laptop.SyncAsync();
        AppClock.Pin(moved.UpdateDate.AddMinutes(10)); // after the changes put into the cloud above
        AccountService.Delete(account.Id);
        await _laptop.SyncAsync();
        await _anna.SyncAsync();
        Assert.Null(AccountService.Get(account.Id));
        Assert.False(SecretService.Has(HostingAccount.SecretKeyOf(account.Id)));
    }

    [Fact]
    public async Task The_policy_DisableCloud_set_while_ThixGit_runs_stops_the_loop()
    {
        await _anna.ConnectAsync();
        try
        {
            SyncService.Start();
            await WaitForAsync(() => SyncService.Status.State == CloudState.Online);

            AccessPolicy.UsePolicyReaderForTests(name => name == "DisableCloud");
            var profile = ProfileService.Create(new ProfileInput { DisplayName = "Neu", UserName = "Anna", Email = "anna@example.com" }); // kicks the loop
            await WaitForAsync(() => SyncService.Status.Message == "Durch Richtlinie deaktiviert");
            Assert.Equal(CloudState.Off, SyncService.Status.State);
            await Task.Delay(300);
            Assert.DoesNotContain(_cloud.Items.Keys, key => key.Key == profile.Id.ToString("D")); // nothing more left the computer
        }
        finally
        {
            SyncService.Stop();
            AccessPolicy.UsePolicyReaderForTests(null);
        }
    }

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

    private sealed class Device(string folder, string name)
    {
        public void Use()
        {
            SyncService.Stop();
            ThixGitStore.Close();
            AppPaths.UseDirectoryForTests(folder);
            Directory.CreateDirectory(folder);
            SettingsStore.Reset();
            AppInfo.Pin("1.0.0", "release", 1, name);
        }

        public async Task ConnectAsync()
        {
            Use();
            await SyncService.ConnectAsync(Server, FakeCloud.UserName, FakeCloud.Password, name);
            SyncService.Stop(); // the tests sync step by step
        }

        public async Task SyncAsync()
        {
            Use();
            await SyncService.SyncOnceAsync();
        }
    }
}
