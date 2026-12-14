using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using MatDesktop;
using ThixGit.Controls;
using ThixGit.Core.Business;
using ThixGit.Core.Infrastructure;
using ThixGit.Core.Models;
using ThixGit.Pages;

[assembly: AvaloniaTestApplication(typeof(ThixGit.Tests.UiTestApp))]

namespace ThixGit.Tests;

/// <summary>The real app (App.axaml, themes, pages) rendered headless with Skia: real pixels, no screen needed.</summary>
public static class UiTestApp
{
    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<App>()
            .UseSkia()
            .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false });
}

/// <summary>
/// The main window driven like a person would (the sections and their keys, the tabs of the settings, About from the version, the tray) and
/// screenshots of every page in light and dark (set THIXGIT_SCREENSHOTS to a folder to keep them; docs/images has the ones of the README, from
/// the snapshot command).
/// </summary>
public sealed class UiTests
{
    private static readonly string? ShotFolder = Environment.GetEnvironmentVariable("THIXGIT_SCREENSHOTS");

    [AvaloniaFact]
    public void Anwendung_ins_Tray_minimieren_turned_off_takes_the_tray_icon_away_and_closing_ends_ThixGit()
    {
        using var data = new TestData();
        var icon = new Avalonia.Controls.TrayIcon();
        Avalonia.Controls.TrayIcon.SetIcons(Application.Current!, [icon]);
        var window = Open();
        var exits = 0;
        window.ExitRequested += (_, _) => exits++;
        try
        {
            // on by default (the tray standard of 13.12.2026): the icon is there, the X only hides
            Assert.True(SettingsService.Get().MinimizeToTray);
            TrayBehavior.ApplyTrayIcon();
            Assert.True(icon.IsVisible);
            window.CloseToTrayOrExit();
            Settle(window);
            Assert.False(window.IsVisible);
            Assert.Equal(0, exits);

            // turned off in Einstellungen › Allgemein: no icon, the X ends ThixGit instead of hiding into a tray that is not there
            window.ShowFromTray();
            window.ShowSettings();
            Settle(window);
            var page = window.SettingsPage;
            Assert.True(page.TraySwitch.IsChecked);
            Assert.Contains("Schließen beendet ThixGit", page.TrayRow.Description);
            page.TraySwitch.IsChecked = false;
            Settle(window);
            Assert.False(SettingsService.Get().MinimizeToTray);
            TrayBehavior.ApplyTrayIcon();
            Assert.False(icon.IsVisible);
            window.Close();
            Settle(window);
            Assert.Equal(1, exits);
            Assert.True(window.IsVisible);

            // on again: the icon comes back, the X hides
            page.TraySwitch.IsChecked = true;
            Settle(window);
            TrayBehavior.ApplyTrayIcon();
            Assert.True(icon.IsVisible);
            window.Close();
            Settle(window);
            Assert.False(window.IsVisible);
            Assert.Equal(1, exits);
        }
        finally
        {
            Avalonia.Controls.TrayIcon.SetIcons(Application.Current!, []);
            icon.Dispose();
        }
    }

    [AvaloniaFact]
    public void The_sections_are_placeholders_with_their_title_and_say_they_come_soon()
    {
        using var data = new TestData();
        var window = Open();
        Assert.Same(window.RepositoriesPage, window.CurrentPage);
        foreach (var (show, page, title) in new (Action, PlaceholderPage, string)[]
                 {
                     (window.ShowRepositories, window.RepositoriesPage, "Repositories"),
                     (window.ShowProfiles, window.ProfilesPage, "Profile"),
                     (window.ShowAccounts, window.AccountsPage, "Konten"),
                 })
        {
            show();
            Settle(window);
            Assert.Same(page, window.CurrentPage);
            Assert.Equal(title, page.PageTitle);
            Assert.Contains(title, TextsOf(page));
            Assert.StartsWith("Kommt gleich", page.Message);
        }

        // two of the same page side by side work (the UI rule: several instances of a control on one page)
        var first = new PlaceholderPage("Eins", "");
        var second = new PlaceholderPage("Zwei", "");
        var host = new Window { Content = new Grid { ColumnDefinitions = new ColumnDefinitions("*,*"), Children = { first, second } } };
        Grid.SetColumn(second, 1);
        host.Show();
        Settle(host);
        Assert.Contains("Eins", TextsOf(first));
        Assert.Contains("Zwei", TextsOf(second));
        host.Close();
        window.Close();
    }

    [AvaloniaFact]
    public void The_settings_have_their_tabs_apply_at_once_and_the_policy_disables_them()
    {
        using var data = new TestData();
        var window = Open();
        window.ShowSettings();
        Settle(window);
        var page = window.SettingsPage;
        Assert.Equal(["Allgemein", "Git", "Darstellung", "Cloud", "Updates", "Erweitert"], page.Tabs.Items.OfType<TabItem>().Select(tab => tab.Header as string));

        // Darstellung: the theme applies at once
        window.ShowSettings(SettingsPage.AppearanceTab);
        Settle(window);
        Assert.Same(page.AppearanceTabItem, page.Tabs.SelectedItem);
        page.ThemeChoice.SelectedIndex = (int)ThemeChoice.Dark;
        Settle(window);
        Assert.Equal(ThemeChoice.Dark, SettingsService.Get().Theme);
        page.ThemeChoice.SelectedIndex = (int)ThemeChoice.System;
        Settle(window);

        // Git: comes with the git step
        window.ShowSettings(SettingsPage.GitTab);
        Settle(window);
        Assert.StartsWith("Kommt gleich", page.GitMessage.Text);

        // Updates: the full auto update is a switch of its own
        window.ShowSettings(SettingsPage.UpdatesTab);
        Settle(window);
        page.AutoInstallSwitch.IsChecked = false;
        Settle(window);
        Assert.False(SettingsService.Get().InstallUpdatesAutomatically);

        // Cloud: the sign-in in the browser first
        window.ShowSettings(SettingsPage.CloudTab);
        Settle(window);
        Assert.True(page.BrowserSignIn.IsVisible && !page.PasswordSignIn.IsVisible);

        // locked by the administrator: the switches are off, the note says why
        AccessPolicy.UsePolicyReaderForTests(name => name is "LockConfiguration" or "DisableCloud");
        SettingsService.Remember(settings => settings with { WindowWidth = 1281 }); // any change makes the page read again
        Settle(window);
        Assert.True(page.PolicyNote.IsVisible);
        Assert.False(page.ThemeChoice.IsEnabled || page.TraySwitch.IsEnabled || page.CloudLogin.IsEnabled);
        Assert.Contains("DisableCloud", page.CloudMessage.Text);
        window.Close();
    }

    [AvaloniaFact]
    public void Every_page_renders_in_light_and_dark_and_the_keys_switch_the_sections()
    {
        using var data = new TestData();
        var window = Open();
        foreach (var theme in new[] { Avalonia.Styling.ThemeVariant.Light, Avalonia.Styling.ThemeVariant.Dark })
        {
            Application.Current!.RequestedThemeVariant = theme;
            foreach (var (key, page) in new (Key, PlaceholderPage)[] { (Key.D1, window.RepositoriesPage), (Key.D2, window.ProfilesPage), (Key.D3, window.AccountsPage) })
            {
                window.KeyPressQwerty(PhysicalKey.Digit1 + (key - Key.D1), CommandModifier);
                Settle(window);
                Assert.Same(page, window.CurrentPage);
                Save(window, $"{page.PageTitle}-{theme}");
            }

            window.KeyPressQwerty(PhysicalKey.Comma, CommandModifier);
            Settle(window);
            Assert.IsType<SettingsPage>(window.CurrentPage);
            Save(window, $"Settings-{theme}");
            window.ShowAbout();
            Settle(window);
            Assert.IsType<AboutPage>(window.CurrentPage);
            Save(window, $"About-{theme}");
        }

        Application.Current!.RequestedThemeVariant = null;
        window.Close();
    }

    [AvaloniaFact]
    public void The_snapshot_draws_every_window_in_light_and_dark_at_its_natural_size()
    {
        using var data = new TestData();
        var folder = Path.Combine(data.Folder, "snapshot");
        var report = Snapshot.Render(folder);

        // Every picture is written – only the setup assistant is left out where it does not exist (macOS).
        Assert.Equal(Snapshot.FileNames.Order(), report.Written.Concat(report.Skipped.Select(skipped => skipped.File)).Order());
        Assert.All(report.Skipped, skipped => Assert.StartsWith("setup-", skipped.File));
        if (OperatingSystem.IsWindows())
        {
            Assert.Empty(report.Skipped);
        }

        foreach (var name in report.Written)
        {
            Assert.True(new FileInfo(Path.Combine(folder, name)).Length > 0, name);
        }

        // 1x, the size the windows have on screen
        Assert.Equal((1280, 840), PictureSize(folder, "main-repositories-dark.png"));
        Assert.Contains("dialog-confirm-light.png", report.Written);
        Assert.Equal((64, 64), PictureSize(folder, "tray-icon-windows.png"));

        // Clock, version and computer name run and read as before.
        Assert.Null(AppClock.Pinned);
        Assert.NotEqual(Snapshot.Version, AppInfo.Version);
    }

    [AvaloniaFact]
    public void The_word_mark_reads_ThixGit_in_the_title_bar_on_About_and_in_the_setup()
    {
        using var data = new TestData();
        var window = Open();
        Assert.Equal(["ThixGit"], WordMarks(window));
        window.ShowAbout();
        Settle(window);
        Assert.Equal(["ThixGit", "ThixGit"], WordMarks(window));
        window.Close();

        if (OperatingSystem.IsWindows())
        {
            var setup = Setup.ThixGitSetup.Create(false, false, AppInfo.Version, @"C:\Users\Anna\AppData\Local\Programs\ThixGit", _ => Task.CompletedTask);
            setup.Show();
            Settle(setup);
            Assert.Equal(["ThixGit"], WordMarks(setup));
            setup.Close();
        }
    }

    [AvaloniaFact]
    public void The_version_reads_the_same_everywhere()
    {
        using var data = new TestData();
        var expected = MatVersion.Format(AppInfo.Version, AppInfo.Channel);
        Assert.Matches(@"^Version \S+ · (release|nightly|local)$", expected);

        // SETUP-07: at the foot of the menu (it opens About), in About and in the footer of the setup.
        var window = Open();
        window.VersionButton.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        Settle(window);
        Assert.Equal(expected, Assert.IsType<AboutPage>(window.CurrentPage).VersionText.Text);
        window.Close();

        if (OperatingSystem.IsWindows())
        {
            foreach (var (uninstall, update) in new[] { (false, false), (false, true), (true, false) })
            {
                var setup = Setup.ThixGitSetup.Create(uninstall, update, AppInfo.Version, @"C:\Users\Anna\AppData\Local\Programs\ThixGit", _ => Task.CompletedTask);
                Assert.Equal(expected, setup.VersionText.Text);
            }
        }
    }

    [AvaloniaFact]
    public void The_tray_menu_has_the_order_of_every_tray()
    {
        using var data = new TestData();
        using var tray = new Tray.TrayIcon(App.Instance);
        var roles = tray.Menu.Build().Select(entry => entry.Role).ToList();

        // TRAY-01: name and version, the state, Open, Settings and the log folder, Quit last; no Uninstall.
        Assert.Equal([MatTrayRole.Title, MatTrayRole.State, MatTrayRole.Separator, MatTrayRole.Open, MatTrayRole.Separator], roles.Take(5));
        Assert.Equal([MatTrayRole.Settings, MatTrayRole.LogFolder, MatTrayRole.Separator, MatTrayRole.Quit], roles.TakeLast(4));
        var entries = tray.Menu.Build();
        Assert.Equal($"ThixGit {AppInfo.Version}", entries[0].Text);
        Assert.Equal("ThixGit öffnen", entries[3].Text);
        Assert.Equal("Beenden", entries[^1].Text);
        Assert.Equal(MatState.Running, Tray.TrayIcon.State);

        // An update waiting adds "Update installieren …" before the separator above Quit.
        tray.SetUpdateAvailable(true);
        Assert.Equal(MatTrayRole.InstallUpdate, tray.Menu.Build()[^3].Role);
    }

    [Fact]
    public void No_window_writes_a_colour_of_its_own()
    {
        // DESK-02: every colour of the chrome comes from MatDesktop's theme; the one value ThixGit gives is its accent (App.Accent).
        // The data palette (Models/DataPalette.cs in Core: the lane colours of the graph) is data, not chrome.
        var source = Path.Combine(Repository.Root, "src", "ThixGit");
        var files = Directory.EnumerateFiles(source, "*.*", SearchOption.AllDirectories)
            .Where(file => file.EndsWith(".cs", StringComparison.Ordinal) || file.EndsWith(".axaml", StringComparison.Ordinal))
            .Where(file => !file.Contains($"{Path.DirectorySeparatorChar}MatDesktop{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                           && !file.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                           && !file.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal));
        var literal = new System.Text.RegularExpressions.Regex(@"#[0-9A-Fa-f]{6}\b|#[0-9A-Fa-f]{8}\b|\bColor\.(Parse|FromRgb|FromArgb)|\bColors\.\w+|\bBrushes\.\w+");
        var findings = files
            .SelectMany(file => File.ReadAllLines(file).Select((line, index) => (file, line, index)))
            .Where(item => literal.IsMatch(item.line) && !item.line.Contains("public const string Accent", StringComparison.Ordinal))
            .Select(item => $"{Path.GetRelativePath(source, item.file)}:{item.index + 1}: {item.line.Trim()}")
            .ToList();
        Assert.Empty(findings);
    }

    [Fact]
    public void The_copy_of_MatDesktop_is_unchanged()
    {
        // MatDesktop is copied from MatDesign and never edited here: every file matches the hash its manifest names.
        var folder = Path.Combine(Repository.Root, "src", "ThixGit", "MatDesktop");
        var lines = File.ReadAllLines(Path.Combine(folder, "matdesktop.version"));
        Assert.StartsWith("MatDesktop ", lines[0]);
        foreach (var line in lines.Skip(1).Where(line => line.Length > 0))
        {
            var (hash, file) = (line[..64], line[66..]);
            var text = File.ReadAllText(Path.Combine(folder, file)).Replace("\r\n", "\n", StringComparison.Ordinal);
            var actual = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(text)));
            Assert.True(hash == actual, $"MatDesktop/{file} was changed: copy it again from MatDesign instead of editing it");
        }
    }

    [Fact]
    public void The_copy_of_the_MatCloud_contract_is_unchanged()
    {
        // The contract of MatCloud is copied from there (node ../MatCloud/tools/contract-copy.js src/ThixGit.Core) and never edited here.
        var folder = Path.Combine(Repository.Root, "src", "ThixGit.Core", "MatCloud");
        var lines = File.ReadAllLines(Path.Combine(folder, "matcloud.version"));
        Assert.StartsWith("MatCloud.Contract ", lines[0]);
        var listed = new List<string>();
        foreach (var line in lines.Skip(1).Where(line => line.Length > 0))
        {
            var (hash, file) = (line[..64], line[66..]);
            listed.Add(file);
            var text = File.ReadAllText(Path.Combine(folder, file)).Replace("\r\n", "\n", StringComparison.Ordinal);
            Assert.StartsWith("// MatCloud.Contract ", text);
            var actual = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(text)));
            Assert.True(hash == actual, $"MatCloud/{file} was changed: copy the contract again from MatCloud instead of editing it");
        }

        var present = Directory.GetFiles(folder, "*.cs", SearchOption.AllDirectories).Select(file => Path.GetRelativePath(folder, file).Replace('\\', '/'));
        Assert.Equal(listed.Order(), present.Order());
    }

    private static void Click(Button button) => button.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));

    /// <summary>The texts shown in a control, in their order.</summary>
    private static List<string> TextsOf(Visual root) =>
        new[] { root }.Concat(Avalonia.VisualTree.VisualExtensions.GetVisualDescendants(root)).OfType<TextBlock>()
            .Where(text => text.IsEffectivelyVisible && text.Text is { Length: > 0 })
            .Select(text => text.Text!)
            .ToList();

    private static IEnumerable<string> SelectableTextsOf(Visual root) =>
        Avalonia.VisualTree.VisualExtensions.GetVisualDescendants(root).OfType<SelectableTextBlock>().Select(text => text.Text ?? "");

    /// <summary>The texts of the word marks of a window: text blocks whose first run is "Thix".</summary>
    private static List<string> WordMarks(Window window) =>
        Avalonia.VisualTree.VisualExtensions.GetVisualDescendants(window).OfType<TextBlock>()
            .Where(text => text.Inlines?.OfType<Avalonia.Controls.Documents.Run>().FirstOrDefault()?.Text == "Thix")
            .Select(text => string.Concat(text.Inlines!.OfType<Avalonia.Controls.Documents.Run>().Select(run => run.Text)))
            .ToList();

    private static string? FieldError(Control root, string field) =>
        Avalonia.VisualTree.VisualExtensions.GetVisualDescendants(root).OfType<MatFormField>()
            .First(candidate => FormErrors.GetField(candidate) == field).Error;

    private static (int Width, int Height) PictureSize(string folder, string name)
    {
        using var codec = SkiaSharp.SKCodec.Create(Path.Combine(folder, name));
        return (codec.Info.Width, codec.Info.Height);
    }

    private static RawInputModifiers CommandModifier => OperatingSystem.IsMacOS() ? RawInputModifiers.Meta : RawInputModifiers.Control;

    private static MainWindow Open(double width = 1280, double height = 840)
    {
        SettingsService.Remember(settings => settings with { WindowWidth = width, WindowHeight = height });
        var window = new MainWindow { Width = width, Height = height };
        window.ShowFromTray();
        window.Width = width;
        window.Height = height;
        Settle(window);
        return window;
    }

    /// <summary>Waits for a task of the UI thread while the dispatcher runs (its continuations come back here), at most a minute.</summary>
    private static void Wait(Window window, Task task)
    {
        var watch = System.Diagnostics.Stopwatch.StartNew();
        while (!task.IsCompleted && watch.Elapsed < TimeSpan.FromMinutes(1))
        {
            Settle(window);
        }

        task.GetAwaiter().GetResult();
        Settle(window);
    }

    private static void Settle(Window window, bool waitLonger = false)
    {
        for (var round = 0; round < (waitLonger ? 30 : 8); round++)
        {
            Dispatcher.UIThread.RunJobs();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            Thread.Sleep(waitLonger ? 30 : 15);
        }

        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
    }

    private static void Save(Window window, string name)
    {
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        var frame = window.CaptureRenderedFrame();
        Assert.NotNull(frame);
        if (ShotFolder is null)
        {
            return;
        }

        Directory.CreateDirectory(ShotFolder);
        frame.Save(Path.Combine(ShotFolder, $"{name}.png"));
    }
}
