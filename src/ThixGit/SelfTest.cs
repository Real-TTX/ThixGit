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
        // the self test looks for German texts, whatever the system speaks
        App.ApplyLanguage(MatDesktop.MatLanguage.German);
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

        await Check("store (SQLite: repositories, profiles, accounts, project folders) and sync items", () =>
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
            var folder = new RepositoryFolder
            {
                Name = "Source",
                Paths = new Dictionary<Guid, string> { [computer] = AppPaths.DataDirectory },
                Ignored = ["archiv/alt"],
                CreateDate = now,
                UpdateDate = now,
            };
            ThixGitStore.Save(profile);
            ThixGitStore.Save(account);
            ThixGitStore.Save(folder);
            ThixGitStore.Save(repository with { FolderId = folder.Id });
            Ensure(ThixGitStore.Find<RepositoryRecord>(repository.Id)?.PathOn(computer) == AppPaths.DataDirectory, "repository not read back");
            Ensure(ThixGitStore.Find<GitProfile>(profile.Id)?.Email == profile.Email && ThixGitStore.Find<HostingAccount>(account.Id) is not null, "profile or account not read back");
            Ensure(ThixGitStore.Find<RepositoryFolder>(folder.Id) is { Ignored: ["archiv/alt"], ScanDepth: RepositoryFolder.DefaultScanDepth } read
                   && read.PathOn(computer) == AppPaths.DataDirectory && ThixGitStore.Find<RepositoryRecord>(repository.Id)?.FolderId == folder.Id,
                "project folder not read back");
            var items = ThixGitStore.Pending(10).Select(ThixGitSyncItems.ToItem).OfType<SyncItemDto>().ToList();
            Ensure(items.Count == 4 && items.Select(item => item.Collection).Order().SequenceEqual(["accounts", "folders", "profiles", "repositories"]), "sync items");
            Ensure(items.All(item => !item.Data!.Contains("token", StringComparison.OrdinalIgnoreCase)), "a token in an item");
            ThixGitStore.Delete(EntityKind.Repository, repository.Id, AppClock.Stamp(), keepTombstone: true);
            ThixGitStore.Delete(EntityKind.Folder, folder.Id, AppClock.Stamp(), keepTombstone: true);
            Ensure(ThixGitStore.Load<RepositoryRecord>().Count == 0 && ThixGitStore.Load<RepositoryFolder>().Count == 0 && ThixGitStore.Pending(10).Any(row => row.IsDeleted), "tombstone");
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

        // git: a build machine without git still passes (a warning); with git the engine runs once in the trimmed program
        if (GitService.Installation is not { } git)
        {
            report.AppendLine($"WARN  git: {GitService.MissingGitReason} – the engine check is skipped");
        }
        else
        {
            await Check($"git {git.Version} ({git.Source}): init, commit, status, log, diff, partial staging, interactive rebase", CheckGitAsync);
        }

        await Check("askpass (pipe, this program as git's askpass)", CheckAskpassAsync);
        await Check("credential helper (pipe, this program as git's credential helper)", CheckCredentialHelperAsync);

        await Check("windows and bindings", async () =>
        {
            var window = new MainWindow();
            window.Show();
            await Settle();
            Ensure(window.IsGitMissing ? window.CurrentPage == window.GitSetupPage : window.CurrentPage == window.RepositoriesPage, "the repositories page is not shown");
            window.RepositoriesPage.ShowNew();
            await Settle();
            window.RepositoriesPage.ShowList();
            window.ShowProfiles();
            await Settle();
            window.ProfilesPage.ShowNew();
            await Settle();
            window.ProfilesPage.ShowList();
            window.ShowAccounts();
            await Settle();
            window.AccountsPage.ShowNew(HostingKind.Gitea);
            await Settle();
            window.AccountsPage.ShowList();
            window.ApplyGitInstallation(null);
            await Settle();
            Ensure(window.CurrentPage == window.GitSetupPage, "the page Git einrichten is not shown without git");
            window.ApplyGitInstallation(GitService.Installation);
            await Settle();
            foreach (var shell in new Dialogs.ShellDialog[]
                     {
                         new Dialogs.CloneDialog("https://example.com/team/demo.git"), new Dialogs.InitDialog(),
                         new Dialogs.CredentialDialog(new Core.Git.CredentialPrompt("Password for 'https://anna@example.com': ", "example.com", true, false)),
                     })
            {
                shell.Show();
                await Settle();
                shell.Close();
            }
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

        if (GitService.Installation is not null)
        {
            await Check("repository view, diff, blame, history and the dialogs of a repository", CheckRepositoryWindowsAsync);
            await Check("Projektordner: two repositories found by a scan, the list, the page and the picker", CheckFoldersAsync);
        }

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

    /// <summary>
    /// The askpass round trip as git runs it: this executable started with only the prompt as argument and the pipe in its environment must
    /// print the answer of the pipe (and nothing else) and end with 0 – without starting any UI.
    /// </summary>
    private static async Task<string> CheckAskpassAsync()
    {
        var executable = Environment.ProcessPath ?? throw new InvalidOperationException("no process path");
        if (!Path.GetFileNameWithoutExtension(executable).Equals(AppInfo.ProductName, StringComparison.OrdinalIgnoreCase))
        {
            return "skipped (not the ThixGit executable)";
        }

        const string prompt = "Password for 'https://selbsttest.invalid': ";
        using var pipe = AskpassPipe.Start((question, _, _) => Task.FromResult<string?>(question == prompt ? "geheim-✓" : null));
        var start = new ProcessStartInfo(executable)
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            StandardOutputEncoding = new UTF8Encoding(false),
            CreateNoWindow = true,
        };
        start.ArgumentList.Add(prompt);
        start.Environment[AskpassPipe.PipeVariable] = pipe.Name;
        using var process = Process.Start(start) ?? throw new InvalidOperationException("askpass did not start");
        var output = await process.StandardOutput.ReadToEndAsync();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        await process.WaitForExitAsync(timeout.Token);
        Ensure(process.ExitCode == 0, $"askpass ended with {process.ExitCode}");
        Ensure(output == "geheim-✓\n", "askpass printed something else than the answer");
        return "";
    }

    /// <summary>
    /// git's credential helper as git runs it: this executable with "--credential-helper get", git's request on standard input and the pipe in
    /// its environment prints the app's answer (and nothing else) and ends with 0 – without starting any UI.
    /// </summary>
    private static async Task<string> CheckCredentialHelperAsync()
    {
        var executable = Environment.ProcessPath ?? throw new InvalidOperationException("no process path");
        if (!Path.GetFileNameWithoutExtension(executable).Equals(AppInfo.ProductName, StringComparison.OrdinalIgnoreCase))
        {
            return "skipped (not the ThixGit executable)";
        }

        using var pipe = AskpassPipe.Start((_, _, _) => Task.FromResult<string?>(null),
            (request, _) => Task.FromResult<string?>(request == "protocol=https\nhost=selbsttest.invalid\n" ? "username=selbst\npassword=geheim-✓\n" : null));
        var start = new ProcessStartInfo(executable)
        {
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            StandardOutputEncoding = new UTF8Encoding(false),
            CreateNoWindow = true,
        };
        start.ArgumentList.Add(AskpassPipe.CredentialHelperArgument);
        start.ArgumentList.Add("get");
        start.Environment[AskpassPipe.PipeVariable] = pipe.Name;
        using var process = Process.Start(start) ?? throw new InvalidOperationException("the credential helper did not start");
        await process.StandardInput.BaseStream.WriteAsync(new UTF8Encoding(false).GetBytes("protocol=https\nhost=selbsttest.invalid\n\n"));
        process.StandardInput.Close();
        var output = await process.StandardOutput.ReadToEndAsync();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        await process.WaitForExitAsync(timeout.Token);
        Ensure(process.ExitCode == 0, $"the credential helper ended with {process.ExitCode}");
        Ensure(output == "username=selbst\npassword=geheim-✓\n", "the credential helper printed something else than the answer");
        return "";
    }

    /// <summary>The git engine in a temporary repository with an isolated configuration (never the person's): every parser once.</summary>
    private static async Task<string> CheckGitAsync()
    {
        var folder = Path.Combine(AppPaths.DataDirectory, "git-self-test");
        Directory.CreateDirectory(folder);
        var config = Path.Combine(folder, "gitconfig");
        await File.WriteAllTextAsync(config, "[user]\n\tname = Selbst Test\n\temail = selbsttest@example.com\n[core]\n\tautocrlf = false\n[commit]\n\tgpgsign = false\n");
        var clock = new DateTimeOffset(2026, 12, 15, 9, 0, 0, TimeSpan.Zero);
        GitCli.EnvironmentForTests = () => new Dictionary<string, string>
        {
            ["GIT_CONFIG_GLOBAL"] = config,
            ["GIT_CONFIG_NOSYSTEM"] = "1",
            ["GIT_AUTHOR_DATE"] = clock.ToString("yyyy-MM-ddTHH:mm:sszzz", System.Globalization.CultureInfo.InvariantCulture),
            ["GIT_COMMITTER_DATE"] = clock.ToString("yyyy-MM-ddTHH:mm:sszzz", System.Globalization.CultureInfo.InvariantCulture),
        };
        try
        {
            var root = await GitService.InitAsync(Path.Combine(folder, "repo"));
            await File.WriteAllTextAsync(Path.Combine(root, "a.txt"), "eins\nzwei\ndrei\n");
            await GitService.StageAllAsync(root);
            var first = await GitService.CreateCommitAsync(root, new Core.Git.CommitRequest("Erster Commit"));

            await File.WriteAllTextAsync(Path.Combine(root, "a.txt"), "eins\nZWEI\ndrei\nvier\n");
            var status = await GitService.StatusAsync(root);
            Ensure(status is { Branch: "main", Unstaged.Count: 1 } && status.Unstaged[0].Additions == 2, "status not read");
            var diff = await GitService.DiffAsync(root, new Core.Git.DiffRequest(Core.Git.DiffSource.WorkingTree, "a.txt"));
            var vier = diff.Hunks.Single().Lines.ToList().FindIndex(line => line.Text == "vier");
            Ensure(vier > 0, "diff not read");
            await GitService.StagePatchAsync(root, diff, new Core.Git.PatchSelection([], [(0, vier)]));
            var staged = Encoding.UTF8.GetString(await GitService.ShowFileAsync(root, ":", "a.txt"));
            Ensure(staged == "eins\nzwei\ndrei\nvier\n", "partial staging");
            clock = clock.AddMinutes(1);
            await GitService.CreateCommitAsync(root, new Core.Git.CommitRequest("Zweiter Commit"));
            await GitService.StageAllAsync(root);
            clock = clock.AddMinutes(1);
            await GitService.CreateCommitAsync(root, new Core.Git.CommitRequest("Dritter Commit"));

            var plan = await GitService.RebasePlanAsync(root, first);
            var rebase = await GitService.InteractiveRebaseAsync(root, first, [plan[0] with { Action = Core.Git.RebaseAction.Reword, NewMessage = "Zweiter, umbenannt" }, plan[1]]);
            Ensure(rebase.Success, "interactive rebase: " + rebase.Output);
            var log = await GitService.LogAsync(root, new Core.Git.LogQuery());
            Ensure(log.Count == 3 && log[1].Subject == "Zweiter, umbenannt" && log[2].Sha == first, "log after the rebase");
            var refs = await GitService.RefsAsync(root);
            Ensure(refs.Any(entry => entry is { Name: "main", IsCurrent: true }), "refs");
            var details = await GitService.CommitDetailsAsync(root, "HEAD");
            Ensure(details.Files.Single() is { Path: "a.txt", Additions: 1, Deletions: 1 }, "commit details");
            return $"{log.Count} commits, sequence editor {InteractiveRebase.SequenceEditorCommand("plan").Split(' ')[0]}";
        }
        finally
        {
            GitCli.EnvironmentForTests = null;
            foreach (var file in Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories))
            {
                File.SetAttributes(file, FileAttributes.Normal);
            }

            Directory.Delete(folder, recursive: true);
        }
    }

    /// <summary>
    /// The windows of an open repository in the trimmed program: a small repository (two branches, a merge stopped by a conflict) as the open repository of
    /// the main window (layout 2) – the menu with the branches, Verlauf with the diff below the graph, blame, file history and a commit as tabs, the picker,
    /// the folded menu, Änderungen with the banner and the conflicted file –, and every dialog of the repository view.
    /// </summary>
    private static async Task<string> CheckRepositoryWindowsAsync()
    {
        var folder = Path.Combine(AppPaths.DataDirectory, "selftest-view");
        Directory.CreateDirectory(folder);
        var config = Path.Combine(folder, "gitconfig");
        await File.WriteAllTextAsync(config, "[user]\n\tname = Selbst Test\n\temail = selbsttest@example.com\n[core]\n\tautocrlf = false\n[commit]\n\tgpgsign = false\n[init]\n\tdefaultBranch = main\n");
        GitCli.EnvironmentForTests = () => new Dictionary<string, string> { ["GIT_CONFIG_GLOBAL"] = config, ["GIT_CONFIG_NOSYSTEM"] = "1" };
        var window = new MainWindow();
        var opened = new List<Avalonia.Controls.Window>();
        try
        {
            var root = await GitService.InitAsync(Path.Combine(folder, "repo"));
            await File.WriteAllTextAsync(Path.Combine(root, "a.txt"), "eins\nzwei\ndrei\n");
            await GitService.StageAllAsync(root);
            var first = await GitService.CreateCommitAsync(root, new Core.Git.CommitRequest("Erster Commit"));
            await GitService.CreateBranchAsync(root, "seite", "main", checkout: true);
            await File.WriteAllTextAsync(Path.Combine(root, "a.txt"), "eins\nZWEI\ndrei\n");
            await GitService.StageAllAsync(root);
            await GitService.CreateCommitAsync(root, new Core.Git.CommitRequest("Seite"));
            await GitService.CheckoutAsync(root, "main");
            await File.WriteAllTextAsync(Path.Combine(root, "a.txt"), "eins\nzwo\ndrei\n");
            await GitService.StageAllAsync(root);
            var head = await GitService.CreateCommitAsync(root, new Core.Git.CommitRequest("Haupt"));

            window.Show();
            var view = window.OpenRepository(root);
            await view.Loading;
            await Settle();
            Ensure(view.Commits.Count == 3 && !view.HasLoadError, "the repository view did not load the history");
            view.SelectCommit(head);
            await Settle();
            await view.ShowFileDiffAsync(new Core.Git.FileChange { Path = "a.txt", Kind = Core.Git.FileChangeKind.Modified, Additions = 1, Deletions = 1 }, Views.ChangeListKind.Commit, head);
            await Settle();
            Ensure(view.IsHistoryShown && view.IsDiffShown && view.DiffPane.Mode == Views.DiffPaneMode.Diff, "the diff below the graph is not shown");
            Ensure(view.Nav.Counts.GetValueOrDefault(Views.SidebarSection.Local) == 2, "the menu does not list the branches");

            // the tabs: blame, a file's history and a commit open as closable tabs, Ctrl/Cmd+W's way closes them again
            await view.ShowBlameAsync("a.txt", head);
            await Settle();
            await view.ShowFileHistoryAsync("a.txt");
            await Settle();
            await view.OpenCommitTabAsync(first);
            await Settle();
            Ensure(view.Tabs.Tabs.Count(tab => tab.IsClosable) == 3, "blame, file history and the commit did not open as tabs");
            while (view.Tabs.CloseSelected())
            {
                await Settle();
            }

            Ensure(view.Tabs.Tabs.Count == 2, "the tabs did not close");

            // the picker of the title bar
            window.OpenPicker();
            await Settle();
            Ensure(window.IsPickerOpen, "the repository picker did not open");
            window.ClosePicker();
            window.ToggleSidebar();
            await Settle();
            window.ToggleSidebar();
            await Settle();

            var rebase = Dialogs.InteractiveRebaseDialog.Create(root, first);
            await rebase.LoadAsync();
            opened.Add(rebase);
            opened.Add(new Dialogs.BranchDialog(root, head, "Haupt", ["main", "seite"]));
            opened.Add(new Dialogs.RenameBranchDialog(root, "seite"));
            opened.Add(new Dialogs.TagDialog(root, head, "Haupt", []));
            opened.Add(new Dialogs.PushDialog(root, ["origin"], "main", null));
            opened.Add(new Dialogs.ResetDialog(root, first, "Erster Commit", "main"));
            opened.Add(new Dialogs.StashDialog(root, 1));
            opened.Add(new Dialogs.MergeDialog(root, "main", ["seite"]));
            opened.Add(new Dialogs.PullRequestDialog(root, new HostedRepository(new HostingAccount { Name = "GitHub", Kind = HostingKind.GitHub }, "team", "demo"),
                ["main", "seite"], "seite", "main", "Seite"));

            var merge = await GitService.MergeAsync(root, new Core.Git.MergeRequest("seite"));
            Ensure(merge.HasConflicts, "the merge did not stop at the conflict");
            var conflict = Dialogs.ConflictEditorDialog.Create(root, "a.txt");
            await conflict.LoadAsync();
            opened.Add(conflict);
            foreach (var dialog in opened)
            {
                dialog.Show();
                await Settle();
                dialog.Close();
            }

            await view.RefreshAsync();
            view.SelectWorkInProgress();
            await Settle();
            Ensure(view.IsStagingShown && view.Banner.IsVisible, "the tab Änderungen or the banner of the merge is not shown");
            if (view.Status?.Conflicted.FirstOrDefault() is { } conflicted)
            {
                await view.ShowFileDiffAsync(conflicted, Views.ChangeListKind.Conflicted, null);
                await Settle();
                Ensure(view.Changes.IsConflictShown && view.Changes.Conflict.BlockCount > 0, "the conflicted file's blocks are not shown beside the lists");
            }
            window.CloseRepository(root);
            return $"{opened.Count} dialogs";
        }
        finally
        {
            window.IsExiting = true;
            window.Close();
            GitCli.EnvironmentForTests = null;
            foreach (var file in Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories))
            {
                File.SetAttributes(file, FileAttributes.Normal);
            }

            try
            {
                Directory.Delete(folder, recursive: true);
            }
            catch (IOException)
            {
                // the watcher may still hold the folder for a moment; the data folder goes at the end anyway
            }
        }
    }

    /// <summary>
    /// A Projektordner in the trimmed program: a temporary folder with two repositories (one nested), created through RepositoryFolderService,
    /// scanned with progress, its tab and its page (every tab, the repositories with their state) and the picker grouped by it; removed again
    /// with its repositories.
    /// </summary>
    private static async Task<string> CheckFoldersAsync()
    {
        var folder = Path.Combine(AppPaths.DataDirectory, "selftest-folders");
        var projects = Path.Combine(folder, "Projekte");
        Directory.CreateDirectory(projects);
        var config = Path.Combine(folder, "gitconfig");
        await File.WriteAllTextAsync(config, "[user]\n\tname = Selbst Test\n\temail = selbsttest@example.com\n[core]\n\tautocrlf = false\n[commit]\n\tgpgsign = false\n[init]\n\tdefaultBranch = main\n");
        GitCli.EnvironmentForTests = () => new Dictionary<string, string> { ["GIT_CONFIG_GLOBAL"] = config, ["GIT_CONFIG_NOSYSTEM"] = "1" };
        var window = new MainWindow();
        try
        {
            foreach (var relative in new[] { "eins", Path.Combine("team", "zwei") })
            {
                var root = await GitService.InitAsync(Path.Combine(projects, relative));
                await File.WriteAllTextAsync(Path.Combine(root, "a.txt"), "eins\n");
                await GitService.StageAllAsync(root);
                await GitService.CreateCommitAsync(root, new Core.Git.CommitRequest("Erster Commit"));
            }

            var created = RepositoryFolderService.Create(new RepositoryFolderInput { LocalPath = projects });
            var reports = 0;
            var result = await RepositoryFolderService.ScanAsync(created.Id, new Progress<FolderScanProgress>(_ => reports++));
            Ensure(result is { Problem: null, Added.Count: 2, Errors.Count: 0 }, $"the scan found {result.Added.Count} repositories ({result.Problem})");
            Ensure(RepositoryFolderService.Repositories(created.Id).Count == 2 && RepositoryFolderService.LastScan(created.Id) is not null, "the folder's repositories");

            window.Show();
            window.ShowRepositories();
            window.RepositoriesPage.ShowFolders();
            await Settle();
            Ensure(window.RepositoriesPage.Folders.Table.Items.OfType<RepositoryFolder>().Count() == 1, "the tab Projektordner does not list the folder");
            window.ShowFolderRepositories(created.Id);
            await Settle();
            Ensure(window.RepositoriesPage.Table.Items.OfType<RepositoryRecord>().Count() == 2, "the list filtered to the folder");
            window.ShowFolder(created.Id);
            for (var tab = 0; tab < 3; tab++)
            {
                window.RepositoriesPage.FolderForm.Tabs.SelectedIndex = tab;
                await Settle();
            }

            Ensure(window.RepositoriesPage.FolderForm.Rows.Count(row => row is { Section: "Repositories", State: "vorhanden" }) == 2, "the folder's page does not show its repositories");
            window.OpenPicker();
            await Settle();
            Ensure(window.RepositoryPicker.Sections.Contains(created.Name), "the picker is not grouped by the folder");
            window.ClosePicker();
            RepositoryFolderService.Delete(created.Id, removeRepositories: true);
            Ensure(RepositoryService.List().Count(record => record.FolderId == created.Id) == 0, "the folder's repositories did not go with it");
            return $"{result.Added.Count} repositories, {reports} progress reports";
        }
        finally
        {
            window.IsExiting = true;
            window.Close();
            GitCli.EnvironmentForTests = null;
            foreach (var file in Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories))
            {
                File.SetAttributes(file, FileAttributes.Normal);
            }

            try
            {
                Directory.Delete(folder, recursive: true);
            }
            catch (IOException)
            {
                // the data folder goes at the end anyway
            }
        }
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
