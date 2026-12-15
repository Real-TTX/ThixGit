using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using MatDesktop;
using ThixGit.Controls;
using ThixGit.Core.Business;
using ThixGit.Core.Models;

namespace ThixGit.Pages;

/// <summary>
/// The progress of a project folder's scan (the list's "Jetzt durchsuchen" and the folder page's tab Repositories): a running bar, where the
/// scan is ("Durchsuche Source · 120 Ordner · 3 Repositories") and Abbrechen. <see cref="RunAsync"/> runs the scans of the business layer and
/// hides the line again; a second run while one runs is refused (the business layer scans one at a time anyway).
/// </summary>
public sealed class FolderScanLine : Border
{
    private readonly ProgressBar _bar = new ProgressBar { IsIndeterminate = true, MinWidth = 160, VerticalAlignment = VerticalAlignment.Center }.Themed("MatProgress");
    private readonly TextBlock _text = new() { TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
    private readonly Button _cancel = PageLayout.Button("x", "Abbrechen");
    private CancellationTokenSource? _running;

    public FolderScanLine()
    {
        IsVisible = false;
        Margin = new Thickness(0, 0, 0, 12);
        Padding = new Thickness(MatTokens.Size.Space4, MatTokens.Size.Space3);
        this.Use(CornerRadiusProperty, "Mat.Radius").Use(BackgroundProperty, "Mat.InfoBg");
        _text.Use(TextBlock.ForegroundProperty, "Mat.Text");
        _cancel.Click += (_, _) => _running?.Cancel();
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"), ColumnSpacing = 14 };
        grid.Children.Add(_bar);
        Grid.SetColumn(_text, 1);
        grid.Children.Add(_text);
        Grid.SetColumn(_cancel, 2);
        grid.Children.Add(_cancel);
        Child = grid;
    }

    /// <summary>Whether a scan runs (the pages disable their scan buttons meanwhile).</summary>
    public bool IsRunning => _running is not null;

    /// <summary>The line shown (tests).</summary>
    public string Text => _text.Text ?? "";

    public Button CancelButton => _cancel;

    /// <summary>How often the line moved on (tests: the progress arrived on the UI thread).</summary>
    public int Reports { get; private set; }

    /// <summary>Runs a scan with this line as its progress; null when cancelled (or one runs already).</summary>
    public async Task<T?> RunAsync<T>(string what, Func<IProgress<FolderScanProgress>, CancellationToken, Task<T>> scan) where T : class
    {
        if (_running is not null)
        {
            return null;
        }

        using var running = new CancellationTokenSource();
        _running = running;
        Reports = 0;
        _text.Text = $"Durchsuche {what} …";
        IsVisible = true;
        var progress = new Progress<FolderScanProgress>(report =>
        {
            // posted to the UI thread: a report may arrive after the scan ended – it counts, but the line is gone
            Reports++;
            if (_running != running)
            {
                return;
            }

            var folder = RepositoryFolderService.Get(report.FolderId)?.Name ?? what;
            _text.Text = $"Durchsuche {folder} · {Texts.Count(report.FoldersSeen, "Ordner", "Ordner")} · {Texts.Count(report.RepositoriesFound, "Repository", "Repositories")}";
        });
        try
        {
            return await scan(progress, running.Token);
        }
        catch (OperationCanceledException)
        {
            return null;
        }
        finally
        {
            _running = null;
            IsVisible = false;
        }
    }
}
