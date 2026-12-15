using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using MatDesktop;
using ThixGit.Controls;
using ThixGit.Core.Git;
using ThixGit.Core.Models;

namespace ThixGit.Views;

/// <summary>
/// An <see cref="InfoBar"/> for what an action of the diff, the conflict editor or the rebase dialog reports: a <see cref="BusinessException"/>
/// with its German message, a <see cref="GitException"/> with its German message and a "Details" expander with git's own words, anything
/// else with its message. Hidden until shown; one per view.
/// </summary>
internal sealed class GitErrorBar : StackPanel
{
    private readonly InfoBar _bar = new() { Margin = new Thickness(0) };
    private readonly Expander _details = new() { Header = "Details", IsVisible = false, Margin = new Thickness(0, 6, 0, 0), HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Stretch };
    private readonly SelectableTextBlock _detailsText = new() { TextWrapping = TextWrapping.Wrap, FontSize = 12 };

    public GitErrorBar()
    {
        IsVisible = false;
        _detailsText.FontFamily = MatTheme.MonoFont();
        _detailsText.Use(SelectableTextBlock.ForegroundProperty, "Mat.TextMuted");
        _details.Content = _detailsText;
        Children.Add(_bar);
        Children.Add(_details);
    }

    /// <summary>The message shown (tests).</summary>
    public string? Text => IsVisible ? _bar.Text : null;

    /// <summary>The details shown under "Details" (git's stderr), or null.</summary>
    public string? DetailsText => _details.IsVisible ? _detailsText.Text : null;

    public void Show(Exception exception)
    {
        var details = exception is GitException git ? git.Details.Trim() : "";
        Show(exception.Message, InfoSeverity.Error, details);
    }

    public void Show(string message, InfoSeverity severity, string? details = null)
    {
        _bar.Show(message, severity);
        _detailsText.Text = details ?? "";
        _details.IsVisible = !string.IsNullOrWhiteSpace(details);
        _details.IsExpanded = false;
        IsVisible = true;
    }

    public void Hide()
    {
        _bar.Hide();
        _details.IsVisible = false;
        IsVisible = false;
    }
}
