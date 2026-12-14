using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Styling;
using Avalonia.Threading;
using ThixGit.Controls;
using ThixGit.Controls.Graph;
using ThixGit.Core.Git;

namespace ThixGit.Tests;

/// <summary>
/// The drawn commit graph (CommitGraphView) headless with Skia: painting in light and dark, the keyboard, paging (NearEnd), hit testing of the
/// chips, the pointer (select, activate, context, drag a branch, resize a column) and speed at 100 000 rows.
/// </summary>
public sealed class GraphViewTests
{
    private static readonly string? ShotFolder = Environment.GetEnvironmentVariable("THIXGIT_SCREENSHOTS");
    private static readonly DateTimeOffset Now = new(2026, 11, 30, 14, 32, 0, TimeSpan.FromHours(1));

    [AvaloniaFact]
    public void The_sample_renders_in_light_and_dark_and_two_graphs_keep_their_own_state()
    {
        try
        {
            foreach (var theme in new[] { ThemeVariant.Light, ThemeVariant.Dark })
            {
                Application.Current!.RequestedThemeVariant = theme;
                var left = new CommitGraphView { Items = GraphSampleData.Create(Now), Highlight = "Graph" };
                var right = new CommitGraphView { Items = GraphSampleData.Generate(500, Now) };
                var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,*") };
                Grid.SetColumn(right, 1);
                grid.Children.Add(left);
                grid.Children.Add(right);
                var window = Show(grid, 1600, 560);

                left.SelectedSha = left.Items[3].Sha;
                right.SelectedSha = right.Items[10].Sha;
                Settle(window);
                Save(window, $"graph-{theme}");

                Assert.Equal(left.Items[3].Sha, left.SelectedSha);
                Assert.Equal(right.Items[10].Sha, right.SelectedSha);
                Assert.Equal(left.Items.Count, left.RenderedRowCount);
                Assert.InRange(right.RenderedRowCount, 10, 25);
                window.Close();
            }
        }
        finally
        {
            Application.Current!.RequestedThemeVariant = null;
        }
    }

    [AvaloniaFact]
    public void The_keyboard_moves_the_selection_and_Enter_activates()
    {
        var view = new CommitGraphView { Items = GraphSampleData.Generate(1_000, Now) };
        var window = Show(view);
        var changes = new List<GraphEntry?>();
        var activated = new List<GraphEntry>();
        view.SelectionChanged += (_, entry) => changes.Add(entry);
        view.ItemActivated += (_, entry) => activated.Add(entry);
        view.Focus();

        Press(window, Key.Down);
        Assert.Equal(view.Items[0].Sha, view.SelectedSha);
        Press(window, Key.Down);
        Assert.Equal(view.Items[1].Sha, view.SelectedSha);
        Press(window, Key.Up);
        Assert.Equal(view.Items[0].Sha, view.SelectedSha);
        Assert.Equal(3, changes.Count);

        Press(window, Key.PageDown);
        var page = view.IndexOf(view.SelectedSha!);
        Assert.InRange(page, 10, 20);
        Press(window, Key.End);
        Assert.Equal(view.Items[^1].Sha, view.SelectedSha);
        Assert.InRange(view.FirstVisibleIndex, view.Items.Count - view.VisibleRowCount - 1, view.Items.Count - 1);
        Press(window, Key.Home);
        Assert.Equal(view.Items[0].Sha, view.SelectedSha);
        Assert.Equal(0, view.Offset);

        Press(window, Key.Enter);
        Assert.Equal([view.Items[0]], activated);

        // ScrollIntoView centres a row far away
        view.ScrollIntoView(view.Items[500].Sha);
        Settle(window);
        Assert.InRange(500 - view.FirstVisibleIndex, 2, view.VisibleRowCount - 2);
        window.Close();
    }

    [AvaloniaFact]
    public void NearEnd_fires_once_per_list_when_the_last_rows_come_close()
    {
        var view = new CommitGraphView { Items = GraphSampleData.Generate(1_000, Now) };
        var window = Show(view);
        var nearEnd = 0;
        view.NearEnd += (_, _) => nearEnd++;
        Settle(window);
        Assert.Equal(0, nearEnd);

        // scrolling with the wheel to row ~700: within 200 rows of the end
        while (view.FirstVisibleIndex + view.VisibleRowCount < 805)
        {
            window.MouseWheel(new Point(400, 200), new Vector(0, -10));
            Settle(window);
        }

        Assert.Equal(1, nearEnd);
        window.MouseWheel(new Point(400, 200), new Vector(0, -10));
        Settle(window);
        Assert.Equal(1, nearEnd);

        // the next page arrives: armed again, fires when its end comes close
        var longer = GraphSampleData.Generate(2_000, Now);
        view.Items = longer;
        Settle(window);
        Assert.Equal(1, nearEnd);
        view.ScrollIntoView(longer[^1].Sha);
        Settle(window);
        Assert.Equal(2, nearEnd);

        // a short list is near its end at once
        var small = new CommitGraphView { Items = GraphSampleData.Create(Now) };
        var fired = 0;
        small.NearEnd += (_, _) => fired++;
        var second = Show(small);
        Assert.Equal(1, fired);
        second.Close();
        window.Close();
    }

    [AvaloniaFact]
    public void Chips_are_hit_tested_merged_with_their_upstream_and_folded_into_plus_n()
    {
        var view = new CommitGraphView { Items = GraphSampleData.Create(Now) };
        var window = Show(view);
        var refs = view.Slots().First(slot => slot.Column == GraphColumn.Refs);

        // row 1: main with origin/main merged into one pill, then the tag
        var chips = view.LayoutChips(1, refs);
        Assert.Equal(["main", "v0.3.0"], chips.Select(chip => chip.Chip.Text));
        Assert.Equal("origin/main", chips[0].Chip.Upstream?.Name);
        var hit = view.HitTest(chips[0].Bounds.Center);
        Assert.Equal((1, GraphColumn.Refs), (hit.Index, hit.Column));
        Assert.Equal("main", hit.Chip?.Label?.Name);
        Assert.Equal("v0.3.0", view.HitTest(chips[1].Bounds.Center).Chip?.Label?.Name);
        Assert.Null(view.HitTest(new Point(chips[1].Bounds.Right + 6, chips[1].Bounds.Center.Y)).Chip);

        // the current branch is bold with its check; the message column has no chips
        var current = view.LayoutChips(2, refs)[0].Chip;
        Assert.True(current.IsCurrent);
        Assert.Equal("feature/graph  ↔  origin/feature/graph", current.ToolTip);
        var message = view.Slots().First(slot => slot.Column == GraphColumn.Message);
        var messageHit = view.HitTest(new Point(message.X + 40, CommitGraphView.HeaderHeight + 2.5 * CommitGraphView.RowHeight));
        Assert.Equal((2, GraphColumn.Message, (GraphChip?)null), (messageHit.Index, messageHit.Column, messageHit.Chip));

        // a narrow column: the first chip is shortened, the rest is "+n" with every label in its tooltip
        view.Columns = view.Columns with { RefsWidth = 120 };
        Settle(window);
        var narrow = view.LayoutChips(1, view.Slots().First(slot => slot.Column == GraphColumn.Refs));
        Assert.Equal(GraphChipKind.More, narrow[^1].Chip.Kind);
        Assert.Equal("+1", narrow[^1].Chip.Text);
        Assert.Equal(string.Join(Environment.NewLine, "main", "origin/main", "v0.3.0"), narrow[^1].Chip.ToolTip);
        Assert.True(narrow[^1].Bounds.Right <= 120);
        Assert.Equal(GraphChipKind.More, view.HitTest(narrow[^1].Bounds.Center).Chip?.Kind);

        // the header: the edge of the refs column is a resize grip
        Assert.Equal(GraphColumn.Refs, view.HitTest(new Point(120, CommitGraphView.HeaderHeight / 2)).ResizeColumn);
        Assert.True(view.HitTest(new Point(60, CommitGraphView.HeaderHeight / 2)).IsHeader);
        window.Close();
    }

    [AvaloniaFact]
    public void The_pointer_selects_activates_asks_for_a_menu_drags_a_branch_and_resizes_a_column()
    {
        var view = new CommitGraphView { Items = GraphSampleData.Create(Now) };
        var window = Show(view);
        var context = new List<(GraphEntry Entry, GraphRefLabel? Label, Point Where)>();
        var activated = new List<GraphEntry>();
        var dropped = new List<(GraphRefLabel Dragged, GraphEntry Target, GraphRefLabel? TargetLabel)>();
        var columns = new List<GraphColumns>();
        view.ContextRequested += (_, args) => context.Add(args);
        view.ItemActivated += (_, entry) => activated.Add(entry);
        view.RefDropped += (_, args) => dropped.Add(args);
        view.ColumnsChanged += (_, value) => columns.Add(value);
        var message = view.Slots().First(slot => slot.Column == GraphColumn.Message);
        Point RowPoint(int index, double x) => new(x, CommitGraphView.HeaderHeight + (index + 0.5) * CommitGraphView.RowHeight);

        // click selects, a second click right after activates
        Click(window, RowPoint(4, message.X + 50));
        Assert.Equal(view.Items[4].Sha, view.SelectedSha);
        Click(window, RowPoint(4, message.X + 50));
        Assert.Equal([view.Items[4]], activated);

        // right click on a row and on a chip
        window.MouseDown(RowPoint(5, message.X + 50), MouseButton.Right);
        window.MouseUp(RowPoint(5, message.X + 50), MouseButton.Right);
        var refs = view.Slots().First(slot => slot.Column == GraphColumn.Refs);
        var tag = view.LayoutChips(1, refs)[1].Bounds.Center;
        window.MouseDown(tag, MouseButton.Right);
        window.MouseUp(tag, MouseButton.Right);
        Assert.Equal(2, context.Count);
        Assert.Equal((view.Items[5], (GraphRefLabel?)null), (context[0].Entry, context[0].Label));
        Assert.Equal("v0.3.0", context[1].Label?.Name);
        Assert.Equal(tag, context[1].Where);
        Assert.Equal(view.Items[1].Sha, view.SelectedSha);

        // drag the hotfix branch onto the row of "Erster Commit"
        var hotfixIndex = view.Items.ToList().FindIndex(entry => entry.Refs.Any(label => label.Name == "hotfix/start-crash"));
        var hotfix = view.LayoutChips(hotfixIndex, refs)[0].Bounds.Center;
        var target = view.Items.Count - 1;
        window.MouseDown(hotfix, MouseButton.Left);
        for (var step = 1; step <= 6; step++)
        {
            var y = hotfix.Y + (RowPoint(target, 0).Y - hotfix.Y) * step / 6;
            window.MouseMove(new Point(hotfix.X + 30, y));
            Settle(window);
        }

        Save(window, "graph-drag");
        window.MouseUp(new Point(hotfix.X + 30, RowPoint(target, 0).Y), MouseButton.Left);
        var drop = Assert.Single(dropped);
        Assert.Equal(("hotfix/start-crash", RefKind.LocalBranch), (drop.Dragged.Name, drop.Dragged.Kind));
        Assert.Equal(view.Items[target], drop.Target);
        Assert.Null(drop.TargetLabel);

        // a tag cannot be dragged
        window.MouseDown(tag, MouseButton.Left);
        window.MouseMove(RowPoint(8, tag.X));
        window.MouseUp(RowPoint(8, tag.X), MouseButton.Left);
        Assert.Single(dropped);

        // drag the edge of the refs column in the header
        var edge = new Point(refs.Right, CommitGraphView.HeaderHeight / 2);
        window.MouseMove(edge);
        window.MouseDown(edge, MouseButton.Left);
        window.MouseMove(new Point(refs.Right + 60, edge.Y));
        window.MouseUp(new Point(refs.Right + 60, edge.Y), MouseButton.Left);
        Assert.Equal(refs.Width + 60, Assert.Single(columns).RefsWidth);
        Assert.Equal(refs.Width + 60, view.Columns.RefsWidth);
        window.Close();
    }

    [AvaloniaFact]
    public void A_hundred_thousand_rows_render_fast_and_only_the_visible_ones()
    {
        var items = GraphSampleData.Generate(100_000, Now);
        var view = new CommitGraphView();
        var window = Show(view);

        var watch = Stopwatch.StartNew();
        view.Items = items;
        Settle(window);
        for (var step = 1; step <= 20; step++)
        {
            view.ScrollIntoView(items[step * 4_999].Sha);
            Dispatcher.UIThread.RunJobs();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        }

        Assert.NotNull(window.CaptureRenderedFrame());
        watch.Stop();
        Assert.True(watch.ElapsedMilliseconds < 5_000, $"100 000 rows took {watch.ElapsedMilliseconds} ms");
        Assert.InRange(view.RenderedRowCount, 10, 30);
        Assert.InRange(view.FirstVisibleIndex, 99_950 - 30, 99_980);
        window.Close();
    }

    [Fact]
    public void Dates_read_relative_in_German_and_initials_take_two_letters()
    {
        var now = new DateTimeOffset(2026, 12, 15, 14, 0, 0, TimeZoneInfo.Local.GetUtcOffset(new DateTime(2026, 12, 15, 14, 0, 0)));
        Assert.Equal("gerade eben", GraphText.Relative(now.AddSeconds(-20), now));
        Assert.Equal("vor 5 Min.", GraphText.Relative(now.AddMinutes(-5), now));
        Assert.Equal("vor 3 Std.", GraphText.Relative(now.AddHours(-3), now));
        Assert.Equal("gestern", GraphText.Relative(now.AddHours(-20), now));
        Assert.Equal("vor 4 Tagen", GraphText.Relative(now.AddDays(-4), now));
        Assert.Equal("1. Dez.", GraphText.Relative(now.AddDays(-14), now));
        Assert.Equal("15. März 2025", GraphText.Relative(now.AddMonths(-21), now));
        Assert.Equal("Dienstag, 15. Dezember 2026, 14:00", GraphText.Absolute(now));
        Assert.Equal("15.12.2026 14:00", GraphText.Numeric(now));

        Assert.Equal("AB", GraphText.Initials("Anna Berg"));
        Assert.Equal("LÖ", GraphText.Initials("Lena Öztürk"));
        Assert.Equal("AB", GraphText.Initials("Anna Maria Berg"));
        Assert.Equal("AN", GraphText.Initials("anna"));
        Assert.Equal("?", GraphText.Initials(" "));
    }

    private static Window Show(Control content, double width = 1100, double height = 560)
    {
        var window = new Window { Width = width, Height = height, Content = content };
        window.Show();
        Settle(window);
        return window;
    }

    private static void Press(Window window, Key key)
    {
        window.KeyPress(key, RawInputModifiers.None, PhysicalKey.None, null);
        Settle(window);
    }

    private static void Click(Window window, Point point)
    {
        window.MouseDown(point, MouseButton.Left);
        window.MouseUp(point, MouseButton.Left);
        Settle(window);
    }

    private static void Settle(Window window)
    {
        for (var round = 0; round < 4; round++)
        {
            Dispatcher.UIThread.RunJobs();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        }

        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();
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
