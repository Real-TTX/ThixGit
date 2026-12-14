using System.Diagnostics;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Avalonia.Threading;
using MatCloud.Contract;
using ThixGit.Core.Business;
using ThixGit.Core.Infrastructure;
using ThixGit.Core.Models;

namespace ThixGit;

/// <summary>
/// "ThixGit.exe --self-test &lt;report file&gt;": the published program checks itself – everything trimming or single-file packaging could
/// break silently: JSON of settings, sync and update manifest, SQLite and the store of repositories, profiles and accounts (with the items of
/// the general sync), the install options, the protected token store, Windows shortcuts (COM), and the windows of the app. It runs in a fresh temporary data folder (Program sets it), writes a report and ends with exit code 0 (all passed) or 1. CI runs
/// it on every Windows build.
/// </summary>
internal static class SelfTest
{
    public const string Argument = "--self-test";

    public static async Task<int> RunAsync(string reportPath)
    {
        var report = new StringBuilder($"ThixGit {AppInfo.Version} self test, data folder {AppPaths.DataDirectory}{Environment.NewLine}");
        var failures = 0;
        TokenStore.UseMemoryForTests(true);

        async Task Check(string name, Func<Task<string>> check)
        {
            var watch = Stopwatch.StartNew();
            try
            {
                var note = await check();
                report.AppendLine($"ok    {name} ({watch.ElapsedMilliseconds} ms){(note.Length > 0 ? " – " + note : "")}");
            }
            catch (Exception exception)
            {
                failures++;
                report.AppendLine($"FAIL  {name}: {exception}");
            }
        }

        await Check("settings (JSON)", () =>
        {
            SettingsService.Update(settings => settings with { Theme = ThemeChoice.Dark, InstallUpdatesAutomatically = false });
            SettingsStore.Reset();
            var read = SettingsService.Get();
            Ensure(read is { Theme: ThemeChoice.Dark, InstallUpdatesAutomatically: false }, "settings did not survive a save");
            SettingsService.Update(settings => settings with { Theme = ThemeChoice.System, InstallUpdatesAutomatically = true });
            return Task.FromResult("");
        });

        await Check("update manifest (JSON)", () =>
        {
            const string json = """{"version":"0.1.9-20261115","channel":"release","buildNumber":9,"setup":"ThixGitSetup.exe","sha256":"AB","packages":{"win-x64":{"file":"ThixGitSetup.exe","sha256":"AB"}}}""";
            var manifest = new HttpResponseMessage { Content = new StringContent(json, Encoding.UTF8, "application/json") }.Content
                .ReadFromJsonAsync<UpdateManifest>().GetAwaiter().GetResult();
            Ensure(manifest is { BuildNumber: 9 } && UpdateService.PackageFor(manifest, "win-x64")?.File == "ThixGitSetup.exe", "manifest not read");
            return Task.FromResult("");
        });

        await Check("MatCloud contract (JSON)", () =>
        {
            var now = DateTimeOffset.UtcNow;
            var item = new SyncItemDto { Collection = "repositories", Key = Guid.NewGuid().ToString("D"), Data = "{\"name\":\"x\"}", UpdatedAt = now, Revision = 3 };
            var json = JsonSerializer.Serialize(new SyncChangeSet([item], 3, false), CloudContract.Json);
            var back = JsonSerializer.Deserialize<SyncChangeSet>(json, CloudContract.Json);
            Ensure(back is { Latest: 3 } && back.Items[0].Key == item.Key, "change set not read back");
            Ensure(CloudApps.All.Count > 0, "no apps in the contract");
            return Task.FromResult(CloudApps.IsKnown(AppInfo.CloudAppId) ? $"app id {AppInfo.CloudAppId}" : throw new InvalidOperationException($"app id {AppInfo.CloudAppId} unknown to the contract copy"));
        });

        await Check("store (SQLite: repositories, profiles, accounts) and sync items", () =>
        {
            var computer = SettingsService.ComputerId;
            var now = AppClock.Stamp();
            var profile = new GitProfile { DisplayName = "Selbsttest", UserName = "Selbst Test", Email = "test@example.com", IsDefault = true, CreateDate = now, UpdateDate = now };
            var account = new HostingAccount { Name = "GitHub", Kind = HostingKind.GitHub, UserName = "selbsttest", CreateDate = now, UpdateDate = now };
            var repository = new RepositoryRecord
            {
                Name = "ThixGit",
                RemoteUrl = "https://github.com/Real-TTX/ThixGit.git",
                ProfileId = profile.Id,
                Paths = new Dictionary<Guid, string> { [computer] = AppPaths.DataDirectory },
                CreateDate = now,
                UpdateDate = now,
            };
            ThixGitStore.Save(profile);
            ThixGitStore.Save(account);
            ThixGitStore.Save(repository);
            Ensure(ThixGitStore.Find<RepositoryRecord>(repository.Id)?.PathOn(computer) == AppPaths.DataDirectory, "repository not read back");
            Ensure(ThixGitStore.Find<GitProfile>(profile.Id)?.Email == profile.Email && ThixGitStore.Find<HostingAccount>(account.Id) is not null, "profile or account not read back");
            var items = ThixGitStore.Pending(10).Select(ThixGitSyncItems.ToItem).OfType<SyncItemDto>().ToList();
            Ensure(items.Count == 3 && items.Select(item => item.Collection).Order().SequenceEqual(["accounts", "profiles", "repositories"]), "sync items");
            Ensure(items.All(item => !item.Data!.Contains("token", StringComparison.OrdinalIgnoreCase)), "a token in an item");
            ThixGitStore.Delete(EntityKind.Repository, repository.Id, AppClock.Stamp(), keepTombstone: true);
            Ensure(ThixGitStore.Load<RepositoryRecord>().Count == 0 && ThixGitStore.Pending(10).Any(row => row.IsDeleted), "tombstone");
            return Task.FromResult($"{items.Count} items");
        });

        await Check("install options (installer.json, arguments)", () =>
        {
            Ensure(InstallerOptions.Config is { Autostart: not null, DesktopShortcut: not null, AutomaticUpdates: not null }, "installer.json not read");
            var request = InstallerOptions.Parse([InstallerOptions.QuietArgument, "--autostart=no", "--desktop-shortcut=yes"]);
            Ensure(request is { Action: SetupAction.Install, Choices: { Autostart: false, DesktopShortcut: true } }, "arguments not read");
            return Task.FromResult("");
        });

        await Check("token store", () =>
        {
            TokenStore.UseMemoryForTests(false);
            try
            {
                var stored = TokenStore.Save("self-test", "geheim");
                Ensure(TokenStore.Read("self-test", stored) == "geheim", "token not read back");
                TokenStore.Delete("self-test");
            }
            finally
            {
                TokenStore.UseMemoryForTests(true);
            }

            return Task.FromResult("");
        });

        if (OperatingSystem.IsWindows())
        {
            await Check("shortcut (COM)", () =>
            {
                var link = Path.Combine(AppPaths.DataDirectory, "ThixGit.lnk");
                Core.Platform.Windows.ShellLink.Write(link, App.ExecutablePath, AppPaths.DataDirectory, "Selbsttest", App.ExecutablePath);
                Ensure(File.Exists(link) && new FileInfo(link).Length > 0, "no .lnk written");
                return Task.FromResult("");
            });
        }

        await Check("windows and bindings", async () =>
        {
            var window = new MainWindow();
            window.Show();
            await Settle();
            Ensure(window.CurrentPage == window.RepositoriesPage && window.RepositoriesPage.Message is not null, "the repositories page is not shown");
            window.ShowProfiles();
            await Settle();
            window.ShowAccounts();
            await Settle();
            foreach (var tab in new[] { Pages.SettingsPage.GeneralTab, Pages.SettingsPage.GitTab, Pages.SettingsPage.AppearanceTab, Pages.SettingsPage.CloudTab, Pages.SettingsPage.UpdatesTab, Pages.SettingsPage.AdvancedTab })
            {
                window.ShowSettings(tab);
                await Settle();
            }

            window.ShowAbout();
            await Settle();
            var dialog = Dialogs.ConfirmDialog.Create("Selbsttest", "Ein Dialog im getrimmten Programm.", "OK");
            dialog.Show();
            await Settle();
            dialog.Close();
            window.IsExiting = true;
            window.Close();
            return "";
        });

        await File.WriteAllTextAsync(reportPath, report.AppendLine(failures == 0 ? "PASSED" : $"FAILED ({failures})").ToString());

        // The temporary data folder goes again (unless the report was written into it).
        ThixGitStore.Close();
        if (!Path.GetFullPath(reportPath).StartsWith(Path.GetFullPath(AppPaths.DataDirectory), StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                Directory.Delete(AppPaths.DataDirectory, recursive: true);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
            }
        }

        return failures == 0 ? 0 : 1;
    }

    private static void Ensure(bool condition, string message)
    {
        if (!condition)
        {
            throw new InvalidOperationException(message);
        }
    }

    private static async Task Settle()
    {
        for (var round = 0; round < 10; round++)
        {
            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
            await Task.Delay(30);
        }
    }
}
