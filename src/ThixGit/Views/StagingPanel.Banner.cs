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
        ContinueButton = PageLayout.Primary("play", T("Fortsetzen", "Continue"));
        SkipButton = PageLayout.Button("chevron-right", T("Überspringen", "Skip"));
        AbortButton = PageLayout.Button("x", T("Abbrechen", "Abort"));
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
        AutomationProperties.SetName(this, T("Laufender Vorgang", "Operation in progress"));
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
            RepositoryOperation.Merge => T("Merge läuft", "Merge in progress"),
            RepositoryOperation.Rebase => T("Rebase läuft", "Rebase in progress") + step,
            RepositoryOperation.RebaseInteractive => T("Interaktives Rebase läuft", "Interactive rebase in progress") + step,
            RepositoryOperation.CherryPick => T("Cherry-Pick läuft", "Cherry-pick in progress"),
            RepositoryOperation.Revert => T("Revert läuft", "Revert in progress"),
            _ => T("Ein Vorgang läuft", "An operation is in progress"),
        };
        _detail.Text = conflicts > 0
            ? F("{0} – lös sie unter „Konflikte“, dann „Fortsetzen“.", "{0} – resolve them under “Conflicts”, then “Continue”.", Texts.Count(conflicts, T("Konflikt", "conflict"), T("Konflikte", "conflicts")))
            : operation == RepositoryOperation.Merge ? T("Alle Konflikte gelöst – „Fortsetzen“ committet den Merge.", "All conflicts resolved – “Continue” commits the merge.") : T("Keine Konflikte mehr – „Fortsetzen“ macht weiter.", "No conflicts left – “Continue” goes on.");
        _canContinue = conflicts == 0;
        ApplyEnabled();
        ToolTip.SetTip(ContinueButton, conflicts > 0 ? T("Erst alle Konflikte lösen", "Resolve all conflicts first") : T("Fortsetzen", "Continue"));
        SkipButton.IsVisible = operation is RepositoryOperation.Rebase or RepositoryOperation.RebaseInteractive or RepositoryOperation.CherryPick or RepositoryOperation.Revert;
    }
}
