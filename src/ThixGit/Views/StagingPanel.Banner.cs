using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using MatDesktop;
using ThixGit.Controls;
using ThixGit.Core.Git;

namespace ThixGit.Views;

/// <summary>
/// The banner while git is in the middle of something (merge, rebase, cherry-pick, revert): what runs, how many conflicts are left, and
/// Fortsetzen (once the conflicts are solved) / Überspringen (rebase, cherry-pick) / Abbrechen. Hidden when nothing runs.
/// </summary>
public sealed class OperationBanner : Border
{
    private readonly MatIcon _icon = new() { Icon = "alert", Size = 18, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _title = new() { FontWeight = FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _detail = new() { VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
    private bool _busy;
    private bool _canContinue = true;

    public OperationBanner()
    {
        IsVisible = false;
        Padding = new Thickness(16, 8, 10, 8);
        BorderThickness = new Thickness(0, 0, 0, 1);
        this.Use(BackgroundProperty, "Mat.WarningBg").Use(BorderBrushProperty, "Mat.Border");
        _icon.Use(MatIcon.ForegroundProperty, "Mat.WarningText");
        _title.Use(TextBlock.ForegroundProperty, "Mat.Text");
        _detail.Use(TextBlock.ForegroundProperty, "Mat.TextMuted").Use(TextBlock.FontSizeProperty, "Mat.FontSizeSm");
        ContinueButton = PageLayout.Primary("play", "Fortsetzen");
        SkipButton = PageLayout.Button("chevron-right", "Überspringen");
        AbortButton = PageLayout.Button("x", "Abbrechen");
        ContinueButton.Click += (_, _) => ContinueRequested?.Invoke(this, EventArgs.Empty);
        SkipButton.Click += (_, _) => SkipRequested?.Invoke(this, EventArgs.Empty);
        AbortButton.Click += (_, _) => AbortRequested?.Invoke(this, EventArgs.Empty);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center, Children = { ContinueButton, SkipButton, AbortButton } };
        var text = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, VerticalAlignment = VerticalAlignment.Center, Children = { _icon, _title, _detail } };
        var dock = new DockPanel();
        DockPanel.SetDock(buttons, Dock.Right);
        dock.Children.Add(buttons);
        dock.Children.Add(text);
        Child = dock;
        AutomationProperties.SetName(this, "Laufender Vorgang");
    }

    public Button ContinueButton { get; }

    public Button SkipButton { get; }

    public Button AbortButton { get; }

    public string Title => _title.Text ?? "";

    public string Detail => _detail.Text ?? "";

    public event EventHandler? ContinueRequested;

    public event EventHandler? SkipRequested;

    public event EventHandler? AbortRequested;

    /// <summary>A write of the view runs (a pull --rebase, a commit …): Fortsetzen / Überspringen / Abbrechen wait for it.</summary>
    public void SetBusy(bool busy)
    {
        _busy = busy;
        ApplyEnabled();
    }

    private void ApplyEnabled()
    {
        ContinueButton.IsEnabled = !_busy && _canContinue;
        SkipButton.IsEnabled = AbortButton.IsEnabled = !_busy;
    }

    public void Update(WorkingTreeStatus status)
    {
        var operation = status.Operation;
        IsVisible = operation is not RepositoryOperation.None and not RepositoryOperation.Bisect;
        if (!IsVisible)
        {
            return;
        }

        var conflicts = status.Conflicted.Count;
        var step = status.OperationDetail is { Length: > 0 } detail && operation is RepositoryOperation.Rebase or RepositoryOperation.RebaseInteractive ? $" ({detail})" : "";
        _title.Text = operation switch
        {
            RepositoryOperation.Merge => "Merge läuft",
            RepositoryOperation.Rebase => "Rebase läuft" + step,
            RepositoryOperation.RebaseInteractive => "Interaktives Rebase läuft" + step,
            RepositoryOperation.CherryPick => "Cherry-Pick läuft",
            RepositoryOperation.Revert => "Revert läuft",
            _ => "Ein Vorgang läuft",
        };
        _detail.Text = conflicts > 0
            ? $"{Texts.Count(conflicts, "Konflikt", "Konflikte")} – lös sie unter „Konflikte“, dann „Fortsetzen“."
            : operation == RepositoryOperation.Merge ? "Alle Konflikte gelöst – „Fortsetzen“ committet den Merge." : "Keine Konflikte mehr – „Fortsetzen“ macht weiter.";
        _canContinue = conflicts == 0;
        ApplyEnabled();
        ToolTip.SetTip(ContinueButton, conflicts > 0 ? "Erst alle Konflikte lösen" : "Fortsetzen");
        SkipButton.IsVisible = operation is RepositoryOperation.Rebase or RepositoryOperation.RebaseInteractive or RepositoryOperation.CherryPick or RepositoryOperation.Revert;
    }
}
