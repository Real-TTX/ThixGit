using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using MatDesktop;
using ThixGit.Controls;
using ThixGit.Controls.Graph;
using ThixGit.Core.Git;

namespace ThixGit.Views;

/// <summary>
/// The small building blocks of the repository view (toolbar buttons, section headers, the badge of a file change, the initials avatar,
/// menu items): one look for the sidebar, the panels and the menus. Colours only from MatDesktop's theme and the data palette.
/// </summary>
internal static class RepoUi
{
    /// <summary>A button of the toolbar: the icon above a short word, without a frame until the pointer is over it.</summary>
    public static Button ToolButton(string icon, string text, string? tip = null)
    {
        var label = new TextBlock { Text = text, HorizontalAlignment = HorizontalAlignment.Center, FontWeight = FontWeight.Normal }
            .Use(TextBlock.FontSizeProperty, "Mat.FontSizeXs");
        var button = new Button
        {
            Content = new StackPanel
            {
                Spacing = 3,
                Children = { new MatIcon { Icon = icon, Size = 18, HorizontalAlignment = HorizontalAlignment.Center }, label },
            },
            Padding = new Thickness(10, 5),
            MinWidth = 54,
            VerticalAlignment = VerticalAlignment.Center,
        }.Themed("MatButton.Ghost");
        AutomationProperties.SetName(button, text);
        ToolTip.SetTip(button, tip ?? text);
        return button;
    }

    /// <summary>A small square button with only an icon (copy, close, the flat/tree switch); named and with a tooltip.</summary>
    public static Button IconButton(string icon, string tip, double size = 28, double iconSize = 15)
    {
        var button = new Button
        {
            Content = new MatIcon { Icon = icon, Size = iconSize },
            Width = size,
            Height = size,
            MinHeight = size,
            Padding = new Thickness(0),
        }.Themed("MatButton.Quick");
        AutomationProperties.SetName(button, tip);
        ToolTip.SetTip(button, tip);
        return button;
    }

    /// <summary>A small button with icon and word in a header row ("Alle stagen").</summary>
    public static Button SmallButton(string icon, string text)
    {
        var button = new Button
        {
            Content = new IconLabel { Icon = icon, Text = text, IconSize = 14, Spacing = 6 },
            Padding = new Thickness(10, 0),
            MinHeight = 28,
            Height = 28,
        }.Use(TemplatedControl.FontSizeProperty, "Mat.FontSizeSm");
        AutomationProperties.SetName(button, text);
        return button;
    }

    /// <summary>A muted caption in capitals (LOKAL, REMOTE …, COMMIT).</summary>
    public static TextBlock Caption(string text) => new TextBlock
    {
        Text = text.ToUpperInvariant(),
        FontWeight = FontWeight.SemiBold,
        LetterSpacing = 0.6,
        VerticalAlignment = VerticalAlignment.Center,
    }.Use(TextBlock.FontSizeProperty, "Mat.FontSizeXs").Use(TextBlock.ForegroundProperty, "Mat.TextMuted");

    public static TextBlock Muted(string text = "", bool small = true) => new TextBlock
    {
        Text = text,
        TextTrimming = TextTrimming.CharacterEllipsis,
        VerticalAlignment = VerticalAlignment.Center,
    }.Use(TextBlock.ForegroundProperty, "Mat.TextMuted").Use(TextBlock.FontSizeProperty, small ? "Mat.FontSizeSm" : "Mat.FontSize");

    public static TextBlock Faint(string text = "") => new TextBlock
    {
        Text = text,
        TextTrimming = TextTrimming.CharacterEllipsis,
        VerticalAlignment = VerticalAlignment.Center,
    }.Use(TextBlock.ForegroundProperty, "Mat.TextFaint").Use(TextBlock.FontSizeProperty, "Mat.FontSizeXs");

    /// <summary>A hairline between areas (vertical: a column border; horizontal: under a header).</summary>
    public static Border Line(bool vertical = false) => new Border
    {
        Width = vertical ? 1 : double.NaN,
        Height = vertical ? double.NaN : 1,
        IsHitTestVisible = false,
    }.Use(Border.BackgroundProperty, "Mat.Border");

    /// <summary>The state colours of a kind of change: the tint and the text key of the theme.</summary>
    public static (string Letter, string State) KindLook(FileChangeKind kind) => kind switch
    {
        FileChangeKind.Added => ("A", "Success"),
        FileChangeKind.Untracked => ("U", "Success"),
        FileChangeKind.Deleted => ("D", "Danger"),
        FileChangeKind.Renamed => ("R", "Info"),
        FileChangeKind.Copied => ("C", "Info"),
        FileChangeKind.TypeChanged => ("T", "Warning"),
        FileChangeKind.Conflicted => ("!", "Danger"),
        _ => ("M", "Warning"),
    };

    public static string KindName(FileChangeKind kind) => kind switch
    {
        FileChangeKind.Added => T("Neu", "New"),
        FileChangeKind.Untracked => T("Neu (nicht verfolgt)", "New (untracked)"),
        FileChangeKind.Deleted => T("Gelöscht", "Deleted"),
        FileChangeKind.Renamed => T("Umbenannt", "Renamed"),
        FileChangeKind.Copied => T("Kopiert", "Copied"),
        FileChangeKind.TypeChanged => T("Typ geändert", "Type changed"),
        FileChangeKind.Conflicted => T("Konflikt", "Conflict"),
        _ => T("Geändert", "Modified"),
    };

    public static string ConflictName(ConflictKind kind) => kind switch
    {
        ConflictKind.BothAdded => T("beide hinzugefügt", "both added"),
        ConflictKind.DeletedByUs => T("bei uns gelöscht", "deleted by us"),
        ConflictKind.DeletedByThem => T("bei ihnen gelöscht", "deleted by them"),
        ConflictKind.AddedByUs => T("von uns hinzugefügt", "added by us"),
        ConflictKind.AddedByThem => T("von ihnen hinzugefügt", "added by them"),
        ConflictKind.BothDeleted => T("beide gelöscht", "both deleted"),
        _ => T("beide geändert", "both modified"),
    };

    /// <summary>The letter of a change in a small tinted square (A green, M amber, D red, R blue).</summary>
    public static Border KindBadge(FileChangeKind kind)
    {
        var (letter, state) = KindLook(kind);
        var text = new TextBlock
        {
            Text = letter,
            FontWeight = FontWeight.Bold,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        }.Use(TextBlock.ForegroundProperty, $"Mat.{state}Text").Use(TextBlock.FontSizeProperty, "Mat.FontSizeXs");
        var badge = new Border { Width = 18, Height = 18, Child = text, VerticalAlignment = VerticalAlignment.Center }
            .Use(Border.BackgroundProperty, $"Mat.{state}Bg").Use(Border.CornerRadiusProperty, "Mat.RadiusSm");
        ToolTip.SetTip(badge, KindName(kind));
        return badge;
    }

    /// <summary>The initials of a person on a circle of a data colour (the lane colour of the commit, as the graph draws its node).</summary>
    public static Border Avatar(string? name, int color, double size = 36)
    {
        var initials = new TextBlock
        {
            Text = GraphText.Initials(name),
            Foreground = DataColors.LabelOnFill(),
            FontWeight = FontWeight.SemiBold,
            FontSize = size * 0.38,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };
        return new Border
        {
            Width = size,
            Height = size,
            CornerRadius = new CornerRadius(size / 2),
            Background = DataColors.Brush(color),
            Child = initials,
            VerticalAlignment = VerticalAlignment.Top,
        };
    }

    /// <summary>"+12" in the success colour and "−3" in the danger colour (binary files: "binär").</summary>
    public static StackPanel Counts(int additions, int deletions)
    {
        var panel = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, VerticalAlignment = VerticalAlignment.Center };
        if (additions < 0)
        {
            panel.Children.Add(Faint(T("binär", "binary")));
            return panel;
        }

        if (additions > 0)
        {
            panel.Children.Add(new TextBlock { Text = $"+{additions}" }.Use(TextBlock.ForegroundProperty, "Mat.SuccessText").Use(TextBlock.FontSizeProperty, "Mat.FontSizeXs"));
        }

        if (deletions > 0)
        {
            panel.Children.Add(new TextBlock { Text = $"−{deletions}" }.Use(TextBlock.ForegroundProperty, "Mat.DangerText").Use(TextBlock.FontSizeProperty, "Mat.FontSizeXs"));
        }

        return panel;
    }

    /// <summary>A menu item with an optional icon; the action runs on click (errors are the action's job).</summary>
    public static MenuItem Item(string header, string? icon, Action? click, bool enabled = true)
    {
        var item = new MenuItem { Header = header, IsEnabled = enabled && click is not null };
        if (icon is not null)
        {
            item.Icon = new MatIcon { Icon = icon, Size = 15 };
        }

        if (click is not null)
        {
            item.Click += (_, _) => click();
        }

        return item;
    }

    /// <summary>A menu item with sub items.</summary>
    public static MenuItem Sub(string header, string? icon, params Control[] items)
    {
        var item = Item(header, icon, () => { });
        item.ItemsSource = items;
        return item;
    }

    public static Separator Separator() => new();

    /// <summary>The last segment of a path ("src/app/Main.cs" → "Main.cs") and the folder before it ("src/app").</summary>
    public static (string Name, string Folder) SplitPath(string path)
    {
        var slash = path.LastIndexOf('/');
        return slash < 0 ? (path, "") : (path[(slash + 1)..], path[..slash]);
    }
}
