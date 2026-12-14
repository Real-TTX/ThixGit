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
        AppInfo.Pin(null);
        _data.Dispose();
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
        if (!CloudApps.IsKnown(AppInfo.CloudAppId))
        {
            // the contract copy 1.32.0 does not know the app id "git" yet: no hand-over can be read, nothing throws
            Assert.Null(await SyncService.ConnectFromLauncherAsync());
            return;
        }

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
