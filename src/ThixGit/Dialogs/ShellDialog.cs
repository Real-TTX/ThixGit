using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using MatDesktop;
using ThixGit.Controls;
using ThixGit.Core.Git;
using ThixGit.Core.Models;

namespace ThixGit.Dialogs;

/// <summary>
/// The frame of the shell's dialogs (Klonen, Neues Repository, Anmeldung): a heading, a muted sentence, the content, the actions below left
/// (positive to negative); Esc cancels. Shown over its owner – or alone in the middle of the screen when ThixGit has no window open (tray).
/// </summary>
public abstract class ShellDialog : MatWindow
{
    protected ShellDialog(string title, double width = 540)
    {
        Title = title;
        Width = width;
        SizeToContent = SizeToContent.Height;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        this.Use(BackgroundProperty, "Mat.Surface");
        PickFolder = Pickers.For(this, T("Ordner wählen", "Choose folder"));
    }

    /// <summary>Picks a folder, starting at the given one (tests give their own; null = cancelled). Default: the system's folder dialog.</summary>
    public Func<string, Task<string?>> PickFolder { get; set; }

    protected static TextBlock Heading(string text) =>
        new() { Text = text, FontSize = MatTokens.Type.FsLg, FontWeight = FontWeight.SemiBold, Margin = new Thickness(0, 0, 0, 6), TextWrapping = TextWrapping.Wrap };

    protected static TextBlock Muted(string text) =>
        new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 18) }.Themed("MatText.Muted");

    /// <summary>"Abbrechen" (Esc).</summary>
    protected static Button CancelButton(string? text = null)
    {
        text ??= T("Abbrechen", "Cancel");
        return PageLayout.Named(new Button { Content = new IconLabel { Icon = "x", Text = text }, IsCancel = true }, text);
    }

    /// <summary>A text box with a "Auswählen …" button at its right (a folder).</summary>
    protected static Grid WithPicker(TextBox box, Button pick)
    {
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 8 };
        grid.Children.Add(box);
        Grid.SetColumn(pick, 1);
        grid.Children.Add(pick);
        return grid;
    }

    /// <summary>The progress of a long git run: the bar (git's percent, else running) and the phase in words.</summary>
    protected static void ShowProgress(ProgressBar bar, TextBlock text, GitProgress progress)
    {
        bar.IsIndeterminate = progress.Percent is null;
        if (progress.Percent is { } percent)
        {
            bar.Value = percent;
        }

        text.Text = Phase(progress);
    }

    /// <summary>git's phase in German ("Objekte empfangen 45 %").</summary>
    public static string Phase(GitProgress progress)
    {
        var phase = progress.Phase switch
        {
            "Receiving objects" => T("Objekte empfangen", "Receiving objects"),
            "Resolving deltas" => T("Deltas auflösen", "Resolving deltas"),
            "Counting objects" => T("Objekte zählen", "Counting objects"),
            "Compressing objects" => T("Objekte komprimieren", "Compressing objects"),
            "Enumerating objects" => T("Objekte auflisten", "Enumerating objects"),
            "Updating files" => T("Dateien schreiben", "Writing files"),
            "Checking out files" => T("Dateien auschecken", "Checking out files"),
            "Writing objects" => T("Objekte senden", "Sending objects"),
            "" => T("Verbinde …", "Connecting …"),
            _ => progress.Phase,
        };
        return progress.Percent is { } percent ? F("{0} {1} %", "{0} {1}%", phase, percent) : phase;
    }

    /// <summary>Shows the dialog over its owner, or alone in the middle of the screen when ThixGit has no window open (tray).</summary>
    public async Task ShowOverAsync(Window? owner)
    {
        if (owner is { IsVisible: true })
        {
            await ShowDialog(owner);
            return;
        }

        var closed = new TaskCompletionSource();
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Topmost = true;
        ShowInTaskbar = true;
        Closed += (_, _) => closed.TrySetResult();
        Show();
        Activate();
        await closed.Task;
    }
}

/// <summary>
/// A message of a dialog or page with git's own words behind "Details": a BusinessException shows its message, a GitException its German
/// message and – folded – git's stderr; anything else of an action its message. Hidden until shown.
/// </summary>
public sealed class ShellMessage : StackPanel
{
    private readonly InfoBar _bar = new() { Margin = new Thickness(0) };
    private readonly SelectableTextBlock _details = new() { TextWrapping = TextWrapping.Wrap, FontSize = MatTokens.Type.FsSm };
    private readonly Expander _expander = new() { Header = "Details", IsVisible = false, HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Stretch };

    public ShellMessage()
    {
        IsVisible = false;
        Spacing = 6;
        Margin = new Thickness(0, 0, 0, 14);
        _details.Use(SelectableTextBlock.FontFamilyProperty, "Mat.Mono");
        _details.Use(SelectableTextBlock.ForegroundProperty, "Mat.TextMuted");
        _expander.Content = _details;
        Children.Add(_bar);
        Children.Add(_expander);
    }

    public string? Text => IsVisible ? _bar.Text : null;

    public string? Details => _expander.IsVisible ? _details.Text : null;

    public void Show(string message, InfoSeverity severity, string? details = null)
    {
        _bar.Show(message, severity);
        _details.Text = details ?? "";
        _expander.IsVisible = !string.IsNullOrWhiteSpace(details);
        _expander.IsExpanded = false;
        IsVisible = true;
    }

    /// <summary>The error of an action: git's message with its details, or the message of anything else.</summary>
    public void ShowError(Exception exception)
    {
        if (exception is GitException git)
        {
            Show(git.Message, InfoSeverity.Error, git.Details);
            return;
        }

        Show(exception.Message, InfoSeverity.Error);
    }

    public void Hide() => IsVisible = false;
}

/// <summary>The system's pickers for folders and files (an empty result = cancelled).</summary>
internal static class Pickers
{
    public static async Task<string?> FolderAsync(Control owner, string title, string? start = null)
    {
        if (TopLevel.GetTopLevel(owner)?.StorageProvider is not { CanPickFolder: true } storage)
        {
            return null;
        }

        var options = new FolderPickerOpenOptions { Title = title, AllowMultiple = false };
        if (!string.IsNullOrWhiteSpace(start) && Directory.Exists(start))
        {
            options.SuggestedStartLocation = await storage.TryGetFolderFromPathAsync(start);
        }

        var folders = await storage.OpenFolderPickerAsync(options);
        return folders.Count > 0 ? folders[0].TryGetLocalPath() : null;
    }

    public static async Task<string?> FileAsync(Control owner, string title)
    {
        if (TopLevel.GetTopLevel(owner)?.StorageProvider is not { CanOpen: true } storage)
        {
            return null;
        }

        var files = await storage.OpenFilePickerAsync(new FilePickerOpenOptions { Title = title, AllowMultiple = false });
        return files.Count > 0 ? files[0].TryGetLocalPath() : null;
    }

    /// <summary>The folder picker of a control's window (the default of the pages' and dialogs' <c>PickFolder</c>).</summary>
    public static Func<string, Task<string?>> For(Control owner, string title) => start => FolderAsync(owner, title, start);
}

internal static class ShellNames
{
    public static T Named<T>(this T control, string name) where T : Control
    {
        AutomationProperties.SetName(control, name);
        return control;
    }

    /// <summary>A text box for a secret (token, password, passphrase).</summary>
    public static TextBox SecretBox(string? watermark = null) => new() { PasswordChar = '●', Watermark = watermark, RevealPassword = false };

    public static HostingKind GuessKind(string host) => host.ToLowerInvariant() switch
    {
        "github.com" => HostingKind.GitHub,
        "gitlab.com" => HostingKind.GitLab,
        _ => HostingKind.Gitea,
    };
}
