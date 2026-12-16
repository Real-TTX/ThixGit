using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using MatDesktop;
using ThixGit.Controls;

namespace ThixGit.Dialogs;

/// <summary>
/// A yes/no question (clear the history, sign out), optionally with one switch (remove a project folder: "Seine Repositories auch aus der
/// Liste nehmen"). Buttons from positive to negative; Esc cancels.
/// </summary>
public sealed class ConfirmDialog : MatWindow
{
    private readonly CheckBox? _option;
    private bool _confirmed;

    private ConfirmDialog(string title, string message, string confirmText, bool isDestructive, bool hasCancel, string? option = null)
    {
        Title = title;
        Width = 440;
        SizeToContent = SizeToContent.Height;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        this.Use(BackgroundProperty, "Mat.Surface");

        var confirm = new Button
        {
            Content = new IconLabel { Icon = isDestructive ? "trash" : "check", Text = confirmText },
            IsDefault = !isDestructive,
            Theme = Ui.Theme(isDestructive ? "MatButton.Danger" : "MatButton.Primary"),
        };
        confirm.Click += (_, _) =>
        {
            _confirmed = true;
            Close();
        };

        var actions = new ActionBar { Children = { confirm } };
        if (hasCancel)
        {
            var cancel = new Button { Content = new IconLabel { Icon = "x", Text = T("Abbrechen", "Cancel") }, IsCancel = true, IsDefault = isDestructive };
            cancel.Click += (_, _) => Close();
            actions.Children.Add(cancel);
        }

        var heading = new TextBlock { Text = title, FontSize = MatTokens.Type.FsLg, FontWeight = FontWeight.SemiBold, Margin = new Thickness(0, 0, 0, 8), TextWrapping = TextWrapping.Wrap };
        var text = new SelectableTextBlock { Text = message, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 22) }.Use(SelectableTextBlock.ForegroundProperty, "Mat.TextMuted");

        var body = new StackPanel { Margin = new Thickness(24, 22), Children = { heading, text } };
        if (option is not null)
        {
            _option = new CheckBox { Content = option, Margin = new Thickness(0, -8, 0, 18) };
            Avalonia.Automation.AutomationProperties.SetName(_option, option);
            body.Children.Add(_option);
        }

        body.Children.Add(actions);
        Content = body;
        Opened += (_, _) => (hasCancel && isDestructive ? actions.Children[1] : confirm).Focus();
    }

    /// <summary>Asks the question; true when the user confirmed.</summary>
    public static Task<bool> AskAsync(Window? owner, string title, string message, string confirmText, bool isDestructive = false) =>
        ShowAsync(new ConfirmDialog(title, message, confirmText, isDestructive, hasCancel: true), owner);

    /// <summary>Asks the question with a switch under it (off at first); the answer and whether the switch was on.</summary>
    public static async Task<(bool Confirmed, bool Option)> AskWithOptionAsync(Window? owner, string title, string message, string confirmText, string? option,
        bool isDestructive = false)
    {
        var dialog = new ConfirmDialog(title, message, confirmText, isDestructive, hasCancel: true, option);
        var confirmed = await ShowAsync(dialog, owner);
        return (confirmed, confirmed && dialog._option?.IsChecked == true);
    }

    /// <summary>The dialog itself, not shown yet (self test, snapshots).</summary>
    internal static ConfirmDialog Create(string title, string message, string confirmText, bool isDestructive = false) =>
        new(title, message, confirmText, isDestructive, hasCancel: true);

    /// <summary>A message with only an "OK" button.</summary>
    public static Task ShowMessageAsync(Window? owner, string title, string message) =>
        ShowAsync(new ConfirmDialog(title, message, "OK", isDestructive: false, hasCancel: false), owner);

    private static async Task<bool> ShowAsync(ConfirmDialog dialog, Window? owner)
    {
        if (owner is { IsVisible: true })
        {
            await dialog.ShowDialog(owner);
            return dialog._confirmed;
        }

        // No visible window (tray): an own window in the middle of the screen.
        var closed = new TaskCompletionSource();
        dialog.WindowStartupLocation = WindowStartupLocation.CenterScreen;
        dialog.Topmost = true;
        dialog.ShowInTaskbar = true;
        dialog.Closed += (_, _) => closed.TrySetResult();
        dialog.Show();
        dialog.Activate();
        await closed.Task;
        return dialog._confirmed;
    }
}
