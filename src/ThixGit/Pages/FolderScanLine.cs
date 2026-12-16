using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using MatDesktop;
using ThixGit.Controls;
using ThixGit.Core.Models;

namespace ThixGit.Pages;

/// <summary>
/// The progress of a project folder's scan (the list's "Jetzt durchsuchen" and the folder page's tab Repositories): a running bar, where the
/// scan is ("Durchsuche Source · 120 Ordner · 3 Repositories") and Abbrechen. <see cref="RunAsync"/> runs the scans of the business layer OFF the
/// UI thread (their writes, the DataEvents of every record they add, the checks of the folders – a NAS may take its time) and hides the line
/// again; a second run while one runs is refused (the business layer scans one at a time anyway).
/// </summary>
public sealed class FolderScanLine : Border
{
    private readonly ProgressBar _bar = new ProgressBar { IsIndeterminate = true, MinWidth = 160, VerticalAlignment = VerticalAlignment.Center }.Themed("MatProgress");
    private readonly TextBlock _text = new() { TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
    private readonly Button _cancel = PageLayout.Button("x", MatLanguage.T("Abbrechen", "Cancel"));
    private CancellationTokenSource? _running;
    private TaskCompletionSource? _idle;

    public FolderScanLine()
    {
        IsVisible = false;
        Margin = new Thickness(0, 0, 0, 12);
        Padding = new Thickness(MatTokens.Size.Space4, MatTokens.Size.Space3);
        this.Use(CornerRadiusProperty, "Mat.Radius").Use(BackgroundProperty, "Mat.InfoBg");
        _text.Use(TextBlock.ForegroundProperty, "Mat.Text");
        _cancel.Click += (_, _) => Cancel();
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"), ColumnSpacing = 14 };
        grid.Children.Add(_bar);
        Grid.SetColumn(_text, 1);
        grid.Children.Add(_text);
        Grid.SetColumn(_cancel, 2);
        grid.Children.Add(_cancel);
        Child = grid;
    }

    /// <summary>A run began or ended (the pages enable and disable their actions).</summary>
    public event EventHandler? RunningChanged;

    /// <summary>Whether a scan runs (the pages disable their scan buttons meanwhile).</summary>
    public bool IsRunning => _running is not null;

    /// <summary>The line shown (tests).</summary>
    public string Text => _text.Text ?? "";

    public Button CancelButton => _cancel;

    /// <summary>How often the line moved on (tests: the progress arrived on the UI thread).</summary>
    public int Reports { get; private set; }

    /// <summary>Asks the running scan to stop (Abbrechen, or the page moved to another folder); <see cref="RunAsync"/> then gives null.</summary>
    public void Cancel() => _running?.Cancel();

    /// <summary>Completes once no scan runs any more (at once when none does).</summary>
    public Task WhenIdleAsync() => _idle?.Task ?? Task.CompletedTask;

    /// <summary>
    /// Runs a scan with this line as its progress; null when cancelled (or one runs already). <paramref name="names"/>: the folders' names for
    /// the line (no read of the store per report).
    /// </summary>
    public async Task<T?> RunAsync<T>(string what, IReadOnlyDictionary<Guid, string> names, Func<IProgress<FolderScanProgress>, CancellationToken, Task<T>> scan)
        where T : class
    {
        if (_running is not null)
        {
            return null;
        }

        using var running = new CancellationTokenSource();
        var idle = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _running = running;
        _idle = idle;
        Reports = 0;
        _text.Text = MatLanguage.F("Durchsuche {0} …", "Scanning {0} …", what);
        IsVisible = true;
        RunningChanged?.Invoke(this, EventArgs.Empty);
        var progress = new Progress<FolderScanProgress>(report =>
        {
            // posted to the UI thread: a report may arrive after the scan ended – it counts, but the line is gone
            Reports++;
            if (_running != running)
            {
                return;
            }

            var folder = names.TryGetValue(report.FolderId, out var name) ? name : what;
            _text.Text = MatLanguage.F("Durchsuche {0} · {1} · {2}", "Scanning {0} · {1} · {2}", folder, Texts.Count(report.FoldersSeen, MatLanguage.T("Ordner", "folder"), MatLanguage.T("Ordner", "folders")), Texts.Count(report.RepositoriesFound, MatLanguage.T("Repository", "repository"), MatLanguage.T("Repositories", "repositories")));
        });
        try
        {
            var token = running.Token;
            return await Task.Run(() => scan(progress, token), CancellationToken.None);
        }
        catch (OperationCanceledException)
        {
            return null;
        }
        finally
        {
            _running = null;
            _idle = null;
            IsVisible = false;
            idle.TrySetResult();
            RunningChanged?.Invoke(this, EventArgs.Empty);
        }
    }
}
