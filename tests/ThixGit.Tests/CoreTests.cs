using ThixGit.Core.Business;
using ThixGit.Core.Infrastructure;
using ThixGit.Core.Models;

namespace ThixGit.Tests;

/// <summary>
/// The data layer without the cloud: the store of repositories, profiles and accounts (SQLite, the record as JSON, tombstones), the secrets of an
/// account (never in its record), the settings and the policies of an administrator (switches and the list of protected branches).
/// </summary>
public sealed class CoreTests : IDisposable
{
    private readonly TestData _data = new();

    public void Dispose() => _data.Dispose();

    [Fact]
    public void The_store_keeps_every_kind_as_json_with_the_folders_of_each_computer()
    {
        var thisComputer = SettingsService.ComputerId;
        var otherComputer = Guid.NewGuid();
        var profile = new GitProfile { DisplayName = "Arbeit", UserName = "Anna Berger", Email = "anna@example.com", SigningFormat = SigningFormat.Ssh, SigningKey = "ssh-ed25519 AAAA", IsDefault = true };
        var account = new HostingAccount { Name = "Firma", Kind = HostingKind.Gitea, BaseUrl = "https://git.example.com", UserName = "anna" };
        var repository = new RepositoryRecord
        {
            Name = "ThixGit",
            Group = "Thix",
            Color = "2",
            IsFavorite = true,
            RemoteUrl = "https://github.com/Real-TTX/ThixGit.git",
            DefaultBranch = "dev",
            ProfileId = profile.Id,
            Paths = new Dictionary<Guid, string> { [thisComputer] = @"C:\Code\ThixGit", [otherComputer] = "/Users/anna/Code/ThixGit" },
            LastOpened = new DateTimeOffset(2026, 12, 14, 9, 30, 0, TimeSpan.Zero),
        };
        ThixGitStore.Save(profile);
        ThixGitStore.Save(account);
        ThixGitStore.Save(repository);
        ThixGitStore.Save(repository with { Id = Guid.NewGuid(), Name = "Alpha", Paths = new Dictionary<Guid, string>() });

        ThixGitStore.Close(); // read back from disk
        var read = ThixGitStore.Find<RepositoryRecord>(repository.Id)!;
        Assert.Equal(("ThixGit", "Thix", "2", true, "dev", profile.Id), (read.Name, read.Group, read.Color, read.IsFavorite, read.DefaultBranch, read.ProfileId));
        Assert.Equal(@"C:\Code\ThixGit", read.PathOn(thisComputer));
        Assert.Equal("/Users/anna/Code/ThixGit", read.PathOn(otherComputer));
        Assert.Null(read.PathOn(Guid.NewGuid()));
        Assert.Equal(repository.LastOpened, read.LastOpened);
        Assert.Equal(["Alpha", "ThixGit"], ThixGitStore.Load<RepositoryRecord>().Select(item => item.Name)); // by name
        Assert.Equal((SigningFormat.Ssh, true), (ThixGitStore.Find<GitProfile>(profile.Id)!.SigningFormat, ThixGitStore.Find<GitProfile>(profile.Id)!.IsDefault));
        Assert.Equal((HostingKind.Gitea, "https://git.example.com"), (ThixGitStore.Find<HostingAccount>(account.Id)!.Kind, ThixGitStore.Find<HostingAccount>(account.Id)!.BaseUrl));

        var json = ThixGitStore.ReadData(EntityKind.Repository, repository.Id)!;
        Assert.Contains("\"paths\"", json);
        Assert.Contains(thisComputer.ToString("D"), json);
        Assert.DoesNotContain("syncState", json, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("\"signingFormat\":\"Ssh\"", ThixGitStore.ReadData(EntityKind.Profile, profile.Id)); // enums as text

        // a delete leaves a tombstone until the cloud has it
        ThixGitStore.Delete(EntityKind.Repository, repository.Id, AppClock.Stamp(), keepTombstone: true);
        Assert.Null(ThixGitStore.Find<RepositoryRecord>(repository.Id));
        Assert.Contains(ThixGitStore.Pending(10), row => row.Id == repository.Id && row.IsDeleted);
        Assert.Null(ThixGitStore.ReadData(EntityKind.Repository, repository.Id));
    }

    [Fact]
    public void The_kinds_have_their_tables_and_collections_and_profiles_come_before_repositories()
    {
        Assert.Equal(["repositories", "profiles", "accounts", "folders"], EntityKinds.All.Select(EntityKinds.Collection));
        Assert.Equal(["Repository", "Profile", "Account", "Folder"], EntityKinds.All.Select(EntityKinds.Table));
        Assert.All(EntityKinds.All.Select(EntityKinds.Collection), collection => Assert.True(MatCloud.Contract.SyncContract.IsValidCollection(collection)));
        Assert.Equal(EntityKind.Account, EntityKinds.FromCollection("accounts"));
        Assert.Equal(EntityKind.Folder, EntityKinds.FromCollection("folders"));
        Assert.Null(EntityKinds.FromCollection("computers"));
        Assert.Equal(EntityKind.Profile, EntityKinds.Of<GitProfile>());
        Assert.Equal(EntityKind.Folder, EntityKinds.Of<RepositoryFolder>());
        Assert.Equal([EntityKind.Profile, EntityKind.Account, EntityKind.Folder, EntityKind.Repository], EntityKinds.Synced);
        Assert.True(EntityKinds.SyncOrder(EntityKind.Profile) < EntityKinds.SyncOrder(EntityKind.Repository));
        Assert.True(EntityKinds.SyncOrder(EntityKind.Account) < EntityKinds.SyncOrder(EntityKind.Repository));
        Assert.True(EntityKinds.SyncOrder(EntityKind.Folder) < EntityKinds.SyncOrder(EntityKind.Repository));
        Assert.Equal("git", AppInfo.CloudAppId);
    }

    [Fact]
    public void The_token_of_an_account_lives_in_the_secrets_of_this_computer_never_in_its_record()
    {
        var account = new HostingAccount { Name = "GitHub", Kind = HostingKind.GitHub, UserName = "anna" };
        ThixGitStore.Save(account);
        Assert.Equal($"account:{account.Id:D}", account.SecretKey);
        SecretService.Save(account.SecretKey, "ghp_geheim");

        Assert.Equal("ghp_geheim", SecretService.Read(account.SecretKey));
        Assert.True(SecretService.Has(account.SecretKey));
        Assert.DoesNotContain("ghp_geheim", ThixGitStore.ReadData(EntityKind.Account, account.Id));
        Assert.DoesNotContain("secretKey", ThixGitStore.ReadData(EntityKind.Account, account.Id), StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("ghp_geheim", File.ReadAllText(AppPaths.SettingsFile)); // protected, not in clear

        SecretService.Forget(account.SecretKey);
        Assert.Null(SecretService.Read(account.SecretKey));
        Assert.False(SecretService.Has(account.SecretKey));
    }

    [Fact]
    public void The_settings_check_their_values_keep_this_computer_and_the_policy_locks_them()
    {
        var id = SettingsService.ComputerId;
        Assert.NotEqual(Guid.Empty, id);
        SettingsStore.Reset();
        Assert.Equal(id, SettingsService.ComputerId);
        Assert.Equal("ANNA-PC", SettingsService.ComputerName);

        // the defaults of the tray standard (13.12.2026) and the updates
        var defaults = new AppSettings();
        Assert.True(defaults.MinimizeToTray && defaults.CheckForUpdates && defaults.InstallUpdatesAutomatically);

        SettingsService.Update(settings => settings with { Theme = ThemeChoice.Dark, ComputerId = Guid.NewGuid() });
        Assert.Equal((ThemeChoice.Dark, id), (SettingsService.Get().Theme, SettingsService.Get().ComputerId)); // the id is not the form's to change
        Assert.Throws<BusinessException>(() => SettingsService.Update(settings => settings with { Theme = (ThemeChoice)7 }));
        Assert.Equal("AutoFetchMinutes", Assert.Throws<BusinessException>(() => SettingsService.Update(settings => settings with { AutoFetchMinutes = -1 })).Field);
        Assert.Throws<BusinessException>(() => SettingsService.Update(settings => settings with { AutoFetchMinutes = SettingsService.MaxAutoFetchMinutes + 1 }));

        AccessPolicy.UsePolicyReaderForTests(name => name == "LockConfiguration");
        Assert.Throws<BusinessException>(() => SettingsService.Update(settings => settings with { Theme = ThemeChoice.Light }));
        SettingsService.Remember(settings => settings with { WindowWidth = 1400 }); // remembered by the app itself: no lock
        Assert.Equal(1400, SettingsService.Get().WindowWidth);
    }

    [Fact]
    public void Settings_of_version_0_1_with_repository_tabs_become_one_open_repository_and_the_old_fields_go()
    {
        // layout 2 opens one repository at a time: the tab shown last becomes the open repository
        Directory.CreateDirectory(AppPaths.DataDirectory);
        File.WriteAllText(AppPaths.SettingsFile, """
            {
              "Theme": "Dark",
              "OpenRepositories": [ "C:\\Git\\eins", "C:\\Git\\zwei" ],
              "LastSelectedRepository": "C:\\Git\\zwei",
              "RepositorySidebarWidth": 300,
              "RepositoryPanelWidth": 420,
              "IsRepositoryPanelCollapsed": true
            }
            """);
        SettingsStore.Reset();
        var settings = SettingsService.Get();
        Assert.Equal(@"C:\Git\zwei", settings.CurrentRepository);
        Assert.Null(settings.OpenRepositories);
        Assert.Null(settings.LastSelectedRepository);
        Assert.Equal(ThemeChoice.Dark, settings.Theme);
        Assert.Equal(0.4, settings.HistoryDetailsShare); // the widths of the old columns mean nothing now: the defaults

        // the next write leaves the old fields out (read once, never written again)
        SettingsService.Remember(current => current with { WindowWidth = 1500 });
        var written = File.ReadAllText(AppPaths.SettingsFile);
        Assert.DoesNotContain("OpenRepositories", written, StringComparison.Ordinal);
        Assert.DoesNotContain("LastSelectedRepository", written, StringComparison.Ordinal);
        Assert.Contains("CurrentRepository", written, StringComparison.Ordinal);
        SettingsStore.Reset();
        Assert.Equal(@"C:\Git\zwei", SettingsService.Get().CurrentRepository);

        // without the tab shown last: the first tab; an open repository already there stays
        Assert.Equal(@"C:\Git\eins", SettingsStore.Migrate(new AppSettings { OpenRepositories = [" ", @"C:\Git\eins"], LastSelectedRepository = "" }).CurrentRepository);
        Assert.Equal(@"C:\Git\drei", SettingsStore.Migrate(new AppSettings { CurrentRepository = @"C:\Git\drei", OpenRepositories = [@"C:\Git\eins"] }).CurrentRepository);
        Assert.Equal("", SettingsStore.Migrate(new AppSettings { OpenRepositories = [] }).CurrentRepository);
        var current = new AppSettings { CurrentRepository = "x" };
        Assert.Same(current, SettingsStore.Migrate(current)); // nothing to migrate
    }

    [Fact]
    public async Task Settings_changes_of_two_threads_never_write_each_other_back_and_a_change_without_effect_says_nothing()
    {
        // the sync loop counts its revision up while the window remembers its size: no step of either may get lost
        const int Rounds = 400;
        var sync = Task.Run(() =>
        {
            for (var round = 0; round < Rounds; round++)
            {
                SettingsService.UpdateCloud(cloud => cloud with { LastRevision = cloud.LastRevision + 1 });
            }
        });
        var window = Task.Run(() =>
        {
            for (var round = 0; round < Rounds; round++)
            {
                SettingsService.Remember(settings => settings with { WindowWidth = 800 + round });
                SettingsService.Update(settings => settings with { AutoFetchMinutes = 1 + round % 30 });
            }
        });
        await Task.WhenAll(sync, window);
        Assert.Equal(Rounds, SettingsService.Get().Cloud.LastRevision);
        Assert.Equal(800 + Rounds - 1, SettingsService.Get().WindowWidth);

        // nothing changed (the long poll saves the same revision, a tab switch the same tabs): no Changed, the file stays
        var changes = 0;
        void Count(object? sender, AppSettings settings) => changes++;
        SettingsService.Changed += Count;
        try
        {
            var written = File.GetLastWriteTimeUtc(AppPaths.SettingsFile);
            SettingsService.UpdateCloud(cloud => cloud with { LastRevision = Rounds });
            SettingsService.Remember(settings => settings with { WindowWidth = settings.WindowWidth });
            Assert.Equal(0, changes);
            Assert.Equal(written, File.GetLastWriteTimeUtc(AppPaths.SettingsFile));
            SettingsService.UpdateCloud(cloud => cloud with { LastRevision = Rounds + 1 });
            Assert.Equal(1, changes);
        }
        finally
        {
            SettingsService.Changed -= Count;
        }
    }

    [Fact]
    public void The_policies_switch_off_cloud_updates_network_and_force_push_and_protect_branches()
    {
        Assert.Empty(AccessPolicy.ProtectedBranches);
        AccessPolicy.EnsureNetworkAllowed();
        AccessPolicy.EnsureForcePushAllowed("main");
        AccessPolicy.EnsureBranchChangeAllowed("main");

        AccessPolicy.UsePolicyReaderForTests(name => name is "DisableCloud" or "DisableUpdates" or "DisableNetwork" or "DisableForcePush");
        Assert.True(AccessPolicy.IsCloudDisabled && AccessPolicy.AreUpdatesDisabled && AccessPolicy.IsNetworkDisabled && AccessPolicy.IsForcePushDisabled);
        Assert.Contains("DisableCloud", Assert.Throws<BusinessException>(AccessPolicy.EnsureCloudAllowed).Message);
        Assert.Contains("DisableUpdates", Assert.Throws<BusinessException>(AccessPolicy.EnsureUpdatesAllowed).Message);
        Assert.Contains("DisableNetwork", Assert.Throws<BusinessException>(AccessPolicy.EnsureNetworkAllowed).Message);
        Assert.Contains("DisableForcePush", Assert.Throws<BusinessException>(() => AccessPolicy.EnsureForcePushAllowed("feature/x")).Message);

        // the list: REG_MULTI_SZ lines or one string separated by ';', a trailing '*' matches the rest
        var branches = AccessPolicy.ParseList(["main", " release/* ; dev ", "", "main"]);
        Assert.Equal(["main", "release/*", "dev"], branches);
        AccessPolicy.UsePolicyReaderForTests(_ => false, name => name == "ProtectedBranches" ? branches : []);
        Assert.True(AccessPolicy.IsBranchProtected("main") && AccessPolicy.IsBranchProtected("release/1.2") && AccessPolicy.IsBranchProtected("dev"));
        Assert.False(AccessPolicy.IsBranchProtected("feature/main") || AccessPolicy.IsBranchProtected("Main") || AccessPolicy.IsBranchProtected(""));
        Assert.Contains("ProtectedBranches", Assert.Throws<BusinessException>(() => AccessPolicy.EnsureForcePushAllowed("release/2.0")).Message);
        Assert.Contains("ProtectedBranches", Assert.Throws<BusinessException>(() => AccessPolicy.EnsureBranchChangeAllowed("main")).Message);
        AccessPolicy.EnsureForcePushAllowed("feature/x");
        AccessPolicy.EnsureBranchChangeAllowed("feature/x");
    }

    [Fact]
    public async Task The_Keychain_of_macOS_is_written_and_read_by_ThixGit_itself()
    {
        if (!OperatingSystem.IsMacOS())
        {
            return; // Windows: DPAPI (the self test checks it in the published program)
        }

        // the Security framework from this process: no /usr/bin/security with the secret in its arguments; a service of the tests only
        await Task.Run(KeychainRoundTrip).WaitAsync(TimeSpan.FromSeconds(60)); // a locked Keychain must not hang the run
    }

    [System.Runtime.Versioning.SupportedOSPlatform("macos")]
    private static void KeychainRoundTrip()
    {
        const string service = "info.schmoldt.thixgit.tests";
        var account = "test:" + Guid.NewGuid().ToString("N");
        try
        {
            Assert.Null(MacKeychain.Read(service, account));
            MacKeychain.Save(service, account, "geheim ✓ 1");
            Assert.Equal("geheim ✓ 1", MacKeychain.Read(service, account));
            MacKeychain.Save(service, account, "GitHub|https://github.com:443\nghp_zwei"); // replaced, line breaks kept
            Assert.Equal("GitHub|https://github.com:443\nghp_zwei", MacKeychain.Read(service, account));
            Assert.True(MacKeychain.Delete(service, account));
            Assert.Null(MacKeychain.Read(service, account));
            Assert.False(MacKeychain.Delete(service, account));
        }
        finally
        {
            try
            {
                MacKeychain.Delete(service, account);
            }
            catch (InvalidOperationException)
            {
            }
        }
    }
}
