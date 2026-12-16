using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using MatDesktop;
using ThixGit.Controls;
using ThixGit.Core.Git;
using ThixGit.Core.Infrastructure;
using ThixGit.Core.Models;

namespace ThixGit.Views;

/// <summary>
/// The message of a repository view: an <see cref="InfoBar"/> (the German message of a GitException or BusinessException, a result, a
/// hint) with a "Details" expander for git's own words and a close button. Hidden until shown.
/// </summary>
public sealed class RepositoryMessage : Grid
{
    private readonly InfoBar _bar = new() { Margin = new Thickness(0) };
    private readonly Expander _details = new() { Header = "Details", Margin = new Thickness(0, 6, 0, 0), HorizontalAlignment = HorizontalAlignment.Stretch };
    private readonly SelectableTextBlock _detailsText = new() { TextWrapping = TextWrapping.Wrap };
    private readonly Button _close = RepoUi.IconButton("x", T("Meldung schließen", "Close message"), 26, 14);

    public RepositoryMessage()
    {
        IsVisible = false;
        RowDefinitions = new RowDefinitions("Auto,Auto");
        _detailsText.Use(SelectableTextBlock.FontFamilyProperty, "Mat.Mono").Use(SelectableTextBlock.FontSizeProperty, "Mat.FontSizeXs")
            .Use(SelectableTextBlock.ForegroundProperty, "Mat.TextMuted");
        _details.Content = new ScrollViewer { MaxHeight = 160, Content = _detailsText };
        _close.HorizontalAlignment = HorizontalAlignment.Right;
        _close.VerticalAlignment = VerticalAlignment.Top;
        _close.Margin = new Thickness(0, 6, 6, 0);
        _close.Click += (_, _) => Hide();
        _bar.Padding = new Thickness(MatTokens.Size.Space4, MatTokens.Size.Space3, 40, MatTokens.Size.Space3);
        Children.Add(_bar);
        Children.Add(_close);
        SetRow(_details, 1);
        Children.Add(_details);
    }

    /// <summary>The message shown (tests).</summary>
    public string? Text => IsVisible ? _bar.Text : null;

    /// <summary>git's own words under "Details" (null when there are none).</summary>
    public string? Details => _details.IsVisible ? _detailsText.Text : null;

    public InfoSeverity Severity { get; private set; }

    public void Show(string message, InfoSeverity severity, string? details = null)
    {
        Severity = severity;
        _bar.Show(message, severity);
        _detailsText.Text = details?.Trim();
        _details.IsVisible = !string.IsNullOrWhiteSpace(details);
        _details.IsExpanded = false;
        IsVisible = true;
    }

    /// <summary>An exception of an action: GitException with git's stderr as details, BusinessException with its message, anything else logged.</summary>
    public void ShowError(Exception exception)
    {
        switch (exception)
        {
            case GitException git:
                Show(git.Message, InfoSeverity.Error, git.Details);
                break;
            case BusinessException business:
                Show(business.Message, InfoSeverity.Error);
                break;
            default:
                Log.Error($"Repository view: {exception}");
                Show(F("Das hat nicht geklappt: {0}", "That didn’t work: {0}", exception.Message), InfoSeverity.Error);
                break;
        }
    }

    public void Hide() => IsVisible = false;
}
