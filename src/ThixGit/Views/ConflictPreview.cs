using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using MatDesktop;
using ThixGit.Controls;
using ThixGit.Core.Business;
using ThixGit.Core.Git;
using ThixGit.Core.Models;

namespace ThixGit.Views;

/// <summary>
/// A conflicted file beside the lists of the tab Änderungen – instead of git's combined diff (two "+" columns, line numbers from 0, "@@@"):
/// the file's name, how many conflict blocks it has and the actions in words – "Konflikt lösen …" (the conflict editor), "Unsere Seite nehmen",
/// "Ihre Seite nehmen", "Als gelöst markieren" – and below the file as it is now: a few lines around each block, every block as a card with
/// our side and their side tinted apart (the base too in the diff3 style). Read through <c>ConflictService</c> (business layer). Raises requests
/// only – the view runs them.
/// </summary>
public sealed class ConflictPreview : UserControl
{
    /// <summary>Lines of an unchanged part shown before and after a conflict block.</summary>
    private const int ContextLines = 3;

    /// <summary>A file with more lines than this shows only the summary and the actions (the editor shows the rest).</summary>
    private const int MaxLines = 5000;

    private readonly string _root;
    private readonly TextBlock _folder = RepoUi.Muted("", small: false);
    private readonly TextBlock _name = new() { FontWeight = FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly TextBlock _summary = RepoUi.Muted();
    private readonly StackPanel _blocks = new() { Spacing = 10, Margin = new Thickness(18, 14, 18, 18) };
    private readonly GitErrorBar _message = new() { Margin = new Thickness(16, 10, 16, 0) };
    private int _version;

    public ConflictPreview(string root)
    {
        _root = root;
        _name.Use(TextBlock.FontSizeProperty, "Mat.FontSizeLg").Use(TextBlock.ForegroundProperty, "Mat.Text");
        ResolveButton = PageLayout.Primary("edit", T("Konflikt lösen …", "Resolve conflict…"));
        OursButton = PageLayout.Button("chevron-left", T("Unsere Seite nehmen", "Take ours"));
        TheirsButton = PageLayout.Button("chevron-right", T("Ihre Seite nehmen", "Take theirs"));
        ResolvedButton = PageLayout.Button("check", T("Als gelöst markieren", "Mark as resolved"));
        ToolTip.SetTip(ResolveButton, T("Im Konflikt-Editor Block für Block wählen oder von Hand ändern", "Choose block by block in the conflict editor or edit by hand"));
        ToolTip.SetTip(OursButton, T("Die ganze Datei so, wie sie auf dem aktuellen Branch war (ours)", "The whole file as it was on the current branch (ours)"));
        ToolTip.SetTip(TheirsButton, T("Die ganze Datei so, wie sie auf dem anderen Branch war (theirs)", "The whole file as it was on the other branch (theirs)"));
        ToolTip.SetTip(ResolvedButton, T("Die Datei ist von Hand gelöst – so übernehmen", "The file was resolved by hand – take it as it is"));
        ResolveButton.Click += (_, _) => Raise(ResolveRequested);
        OursButton.Click += (_, _) => RaiseSide(ConflictSide.Ours);
        TheirsButton.Click += (_, _) => RaiseSide(ConflictSide.Theirs);
        ResolvedButton.Click += (_, _) => Raise(MarkResolvedRequested);

        var icon = new Border
        {
            Width = 36,
            Height = 36,
            VerticalAlignment = VerticalAlignment.Center,
            Child = new MatIcon { Icon = "alert", Size = 18, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center }
                .Use(MatIcon.ForegroundProperty, "Mat.WarningText"),
        }.Use(Border.BackgroundProperty, "Mat.WarningBg").Use(Border.CornerRadiusProperty, "Mat.RadiusPill");
        var path = new StackPanel { Orientation = Orientation.Horizontal, Children = { _folder, _name } };
        _folder.VerticalAlignment = VerticalAlignment.Center;
        var title = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center, Children = { path, _summary } };
        var head = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12, Children = { icon, title } };
        // the actions below the title, left-aligned, the positive one first (CONCEPT §6)
        var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { ResolveButton, OursButton, TheirsButton, ResolvedButton } };
        var header = new Border
        {
            Padding = new Thickness(18, 14, 14, 14),
            BorderThickness = new Thickness(0, 0, 0, 1),
            Child = new StackPanel { Spacing = 14, Children = { head, actions } },
        }.Use(Border.BorderBrushProperty, "Mat.Border").Use(Border.BackgroundProperty, "Mat.Surface");

        var scroll = new ScrollViewer { Content = _blocks, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto };
        var grid = new Grid { RowDefinitions = new RowDefinitions("Auto,Auto,*") };
        grid.Children.Add(header);
        Grid.SetRow(_message, 1);
        grid.Children.Add(_message);
        Grid.SetRow(scroll, 2);
        grid.Children.Add(scroll);
        Content = grid;
        this.Use(BackgroundProperty, "Mat.Surface");
        AutomationProperties.SetName(this, T("Konflikt", "Conflict"));
    }

    /// <summary>The conflicted file shown (null: none).</summary>
    public FileChange? File { get; private set; }

    /// <summary>The conflict blocks of the file as read last (tests).</summary>
    public int BlockCount { get; private set; }

    public Button ResolveButton { get; }

    public Button OursButton { get; }

    public Button TheirsButton { get; }

    public Button ResolvedButton { get; }

    /// <summary>The words under the name ("2 Konfliktblöcke · beide geändert").</summary>
    public string SummaryText => _summary.Text ?? "";

    public event EventHandler<FileChange>? ResolveRequested;

    public event EventHandler<(FileChange File, ConflictSide Side)>? SideRequested;

    public event EventHandler<FileChange>? MarkResolvedRequested;

    /// <summary>Shows a conflicted file (reads it through ConflictService); a load that is overtaken by a newer one is dropped.</summary>
    public async Task ShowAsync(FileChange file)
    {
        ArgumentNullException.ThrowIfNull(file);
        var sameFile = File?.Path == file.Path;
        File = file;
        var version = ++_version;
        var (name, folder) = RepoUi.SplitPath(file.Path);
        _name.Text = name;
        _folder.Text = folder.Length > 0 ? folder + "/" : "";
        AutomationProperties.SetName(_name, file.Path);
        if (!sameFile)
        {
            // another file: nothing of the one before stays while this one loads (the same file read again keeps its look until then)
            _summary.Text = RepoUi.ConflictName(file.Conflict);
            _blocks.Children.Clear();
        }
        try
        {
            var conflict = await ConflictService.LoadAsync(_root, file.Path);
            if (version != _version)
            {
                return;
            }

            _message.Hide();
            Show(conflict, file);
        }
        catch (Exception exception) when (exception is GitException or BusinessException or IOException or UnauthorizedAccessException)
        {
            if (version == _version)
            {
                BlockCount = 0;
                _message.Show(exception);
            }
        }
    }

    /// <summary>Reads the file shown again (the repository changed – it may have been edited).</summary>
    public Task RefreshAsync() => File is { } file ? ShowAsync(file) : Task.CompletedTask;

    /// <summary>Nothing shown (a load that still runs is dropped).</summary>
    public void Clear()
    {
        ++_version;
        File = null;
        BlockCount = 0;
        _blocks.Children.Clear();
        _message.Hide();
    }

    private void Show(ConflictFile conflict, FileChange file)
    {
        _blocks.Children.Clear();
        var regions = conflict.Regions;
        BlockCount = regions.Count;
        var kind = RepoUi.ConflictName(file.Conflict);
        _summary.Text = regions.Count switch
        {
            0 => F("Keine Konfliktmarker mehr in der Datei · {0} – als gelöst markieren, wenn sie so stimmt", "No conflict markers left in the file · {0} – mark as resolved if it is right", kind),
            1 => F("1 Konfliktblock · {0}", "1 conflict block · {0}", kind),
            _ => F("{0} Konfliktblöcke · {1}", "{0} conflict blocks · {1}", regions.Count, kind),
        };

        var total = conflict.Blocks.Sum(block => block switch
        {
            CommonBlock common => common.Lines.Count,
            ConflictRegion region => region.Ours.Count + region.Theirs.Count + (region.Base?.Count ?? 0),
            _ => 0,
        });
        if (total > MaxLines)
        {
            _blocks.Children.Add(RepoUi.Muted(F("Die Datei hat {0} Zeilen – der Konflikt-Editor zeigt sie ganz.", "The file has {0} lines – the conflict editor shows all of it.", total), small: false));
            return;
        }

        var number = 0;
        for (var index = 0; index < conflict.Blocks.Count; index++)
        {
            switch (conflict.Blocks[index])
            {
                case CommonBlock common:
                    AddCommon(common.Lines, isFirst: index == 0, isLast: index == conflict.Blocks.Count - 1);
                    break;
                case ConflictRegion region:
                    _blocks.Children.Add(Region(region, ++number, regions.Count));
                    break;
            }
        }
    }

    /// <summary>The unchanged lines around the blocks: a few before and after each, the rest as "… n Zeilen …".</summary>
    private void AddCommon(IReadOnlyList<string> lines, bool isFirst, bool isLast)
    {
        if (lines.Count == 0)
        {
            return;
        }

        var head = isFirst ? 0 : Math.Min(ContextLines, lines.Count);
        var tail = isLast ? 0 : Math.Min(ContextLines, lines.Count - head);
        if (head + tail >= lines.Count - 1)
        {
            _blocks.Children.Add(Code(lines, null));
            return;
        }

        if (head > 0)
        {
            _blocks.Children.Add(Code(lines.Take(head).ToList(), null));
        }

        var hidden = lines.Count - head - tail;
        _blocks.Children.Add(RepoUi.Faint(hidden == 1 ? T("… 1 unveränderte Zeile …", "… 1 unchanged line …") : F("… {0} unveränderte Zeilen …", "… {0} unchanged lines …", hidden)));
        if (tail > 0)
        {
            _blocks.Children.Add(Code(lines.Skip(lines.Count - tail).ToList(), null));
        }
    }

    /// <summary>One conflict block as a card: our side, the base (diff3), their side – each tinted and named.</summary>
    private static Border Region(ConflictRegion region, int number, int count)
    {
        var parts = new StackPanel { Spacing = 0 };
        parts.Children.Add(Part(T("Unsere Seite", "Ours") + Label(region.OursLabel), region.Ours, "Mat.AccentSoft", "Mat.AccentText"));
        if (region.Base is { } bases)
        {
            parts.Children.Add(Part(T("Basis", "Base") + Label(region.BaseLabel), bases, "Mat.Surface2", "Mat.TextMuted"));
        }

        parts.Children.Add(Part(T("Ihre Seite", "Theirs") + Label(region.TheirsLabel), region.Theirs, "Mat.InfoBg", "Mat.InfoText"));
        var caption = RepoUi.Caption(count == 1 ? T("Konflikt", "Conflict") : F("Konflikt {0} von {1}", "Conflict {0} of {1}", number, count));
        caption.Margin = new Thickness(12, 8, 12, 6);
        var card = new Border
        {
            BorderThickness = new Thickness(1),
            ClipToBounds = true,
            Child = new StackPanel { Children = { caption, parts } },
        }.Use(Border.BorderBrushProperty, "Mat.WarningText").Use(Border.CornerRadiusProperty, "Mat.Radius").Use(Border.BackgroundProperty, "Mat.Surface");
        AutomationProperties.SetName(card, F("Konflikt {0} von {1}", "Conflict {0} of {1}", number, count));
        return card;
    }

    private static string Label(string label) => label.Trim() is { Length: > 0 } text ? $" · {text}" : "";

    private static Control Part(string title, IReadOnlyList<string> lines, string background, string foreground)
    {
        var heading = new TextBlock { Text = title, FontWeight = FontWeight.SemiBold, Margin = new Thickness(12, 6, 12, 2) }
            .Use(TextBlock.FontSizeProperty, "Mat.FontSizeXs").Use(TextBlock.ForegroundProperty, foreground);
        var code = lines.Count == 0 ? RepoUi.Faint(T("(leer)", "(empty)")) : Code(lines, null);
        code.Margin = new Thickness(12, 0, 12, 8);
        return new Border { Child = new StackPanel { Children = { heading, code } } }.Use(Border.BackgroundProperty, background);
    }

    private static Control Code(IReadOnlyList<string> lines, string? foreground)
    {
        var text = new SelectableTextBlock
        {
            Text = string.Join('\n', lines),
            FontFamily = MatTheme.MonoFont(),
            TextWrapping = TextWrapping.NoWrap,
        }.Use(SelectableTextBlock.FontSizeProperty, "Mat.FontSizeSm").Use(SelectableTextBlock.ForegroundProperty, foreground ?? "Mat.Text");
        return text;
    }

    private void Raise(EventHandler<FileChange>? handler)
    {
        if (File is { } file)
        {
            handler?.Invoke(this, file);
        }
    }

    private void RaiseSide(ConflictSide side)
    {
        if (File is { } file)
        {
            SideRequested?.Invoke(this, (file, side));
        }
    }
}
