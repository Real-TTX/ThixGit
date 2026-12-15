using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Shapes;
using Avalonia.Controls.Templates;
using Avalonia.Data;
using Avalonia.Layout;
using Avalonia.Media;
using MatDesktop;

namespace ThixGit.Controls;

/// <summary>
/// An item of ThixGit's menu built on MatDesktop's <see cref="MatNavItem"/> (its looks for hover, current, folded and focus apply: the parts keep
/// the names of MatDesktop's template – Frame, Icon, Label) with a slot at its right for numbers, ↑/↓ badges or a chevron, and a small dot
/// on the icon that shows while the menu is folded (Änderungen with changes). Unlike MatDesktop's own template the label is trimmed with "…"
/// where the slot needs the room; the whole name is the tooltip.
/// </summary>
public static class NavEntry
{
    /// <summary>A menu item with <paramref name="right"/> at its right (hidden while folded) and an optional dot on the icon (shown only while folded).</summary>
    public static MatNavItem Create(string icon, string label, Control? right = null, Ellipse? foldedDot = null, bool small = false)
    {
        var item = new MatNavItem(icon, label);
        if (small)
        {
            item.MinHeight = 30;
            item.FontWeight = FontWeight.Normal;
        }

        item.Template = new FuncControlTemplate<MatNavItem>((owner, scope) =>
        {
            var iconControl = new MatIcon { Name = "Icon", Size = small ? 16 : 18, VerticalAlignment = VerticalAlignment.Center };
            iconControl.Bind(MatIcon.IconProperty, owner.GetObservable(MatNavItem.IconProperty));
            iconControl.Bind(MatIcon.ForegroundProperty, iconControl.GetResourceObservable("Mat.TextMuted"), BindingPriority.Template);
            iconControl.RegisterInNameScope(scope);
            var iconHost = new Panel { VerticalAlignment = VerticalAlignment.Center, Children = { iconControl } };
            if (foldedDot is not null)
            {
                Detach(foldedDot);
                foldedDot.HorizontalAlignment = HorizontalAlignment.Right;
                foldedDot.VerticalAlignment = VerticalAlignment.Top;
                foldedDot.Margin = new Thickness(0, -2, -3, 0);
                iconHost.Children.Add(foldedDot);
            }

            var text = new TextBlock { Name = "Label", TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
            text.Bind(TextBlock.TextProperty, owner.GetObservable(MatNavItem.LabelProperty));
            if (small)
            {
                text.Use(TextBlock.FontSizeProperty, "Mat.FontSizeSm");
            }

            text.RegisterInNameScope(scope);
            var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"), ColumnSpacing = small ? 10 : 12, VerticalAlignment = VerticalAlignment.Center };
            grid.Children.Add(iconHost);
            Grid.SetColumn(text, 1);
            grid.Children.Add(text);
            if (right is not null)
            {
                Detach(right);
                right.VerticalAlignment = VerticalAlignment.Center;
                Grid.SetColumn(right, 2);
                grid.Children.Add(right);
            }

            var frame = new Border { Name = "Frame", BorderThickness = new Thickness(2), Child = grid };
            // template priority (like MatDesktop's TemplateBinding): the theme's styles for :current and :pointerover tint the frame
            frame.Bind(Border.BackgroundProperty, owner.GetObservable(TemplatedControl.BackgroundProperty), BindingPriority.Template);
            frame.Bind(Border.CornerRadiusProperty, owner.GetObservable(TemplatedControl.CornerRadiusProperty), BindingPriority.Template);
            frame.Bind(Decorator.PaddingProperty, owner.GetObservable(TemplatedControl.PaddingProperty), BindingPriority.Template);
            frame.Bind(Layoutable.MinHeightProperty, owner.GetObservable(Layoutable.MinHeightProperty), BindingPriority.Template);
            frame.RegisterInNameScope(scope);
            return frame;
        });

        void ApplyFolded()
        {
            if (right is not null)
            {
                right.IsVisible = !item.IsFolded;
            }

            if (foldedDot is not null)
            {
                foldedDot.IsVisible = item.IsFolded && foldedDot.Tag is true;
            }
        }

        item.PropertyChanged += (_, e) =>
        {
            if (e.Property == MatNavItem.IsFoldedProperty)
            {
                ApplyFolded();
            }
        };
        ApplyFolded();
        return item;
    }

    /// <summary>A quiet number at the right of an item ("3").</summary>
    public static TextBlock Count(string text = "") => new TextBlock { Text = text, VerticalAlignment = VerticalAlignment.Center }
        .Use(TextBlock.FontSizeProperty, "Mat.FontSizeSm").Use(TextBlock.ForegroundProperty, "Mat.TextMuted");

    /// <summary>A small pill ("↑2", "Entwurf"): quiet, or tinted (Accent, Warning).</summary>
    public static Border Pill(string text, string? tip = null, TabBadgeState state = TabBadgeState.Quiet)
    {
        var label = new TextBlock { Text = text, FontWeight = FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Center };
        var pill = new Border { Padding = new Thickness(6, 1), Child = label, VerticalAlignment = VerticalAlignment.Center };
        SetPill(pill, text, state);
        pill.Use(Border.CornerRadiusProperty, "Mat.RadiusPill");
        if (tip is not null)
        {
            ToolTip.SetTip(pill, tip);
        }

        return pill;
    }

    /// <summary>Changes the text and tint of a pill made by <see cref="Pill"/>.</summary>
    public static void SetPill(Border pill, string text, TabBadgeState state)
    {
        var label = (TextBlock)pill.Child!;
        label.Text = text;
        // quiet = the surface with a hairline: it stands out from the menu's background in light and dark alike (Surface3 vanished on NavBg)
        var (background, foreground) = state switch
        {
            TabBadgeState.Accent => ("Mat.AccentSoft", "Mat.AccentText"),
            TabBadgeState.Warning => ("Mat.WarningBg", "Mat.WarningText"),
            TabBadgeState.Info => ("Mat.InfoBg", "Mat.InfoText"),
            _ => ("Mat.Surface", "Mat.TextMuted"),
        };
        label.Use(TextBlock.FontSizeProperty, "Mat.FontSizeXs").Use(TextBlock.ForegroundProperty, foreground);
        pill.Use(Border.BackgroundProperty, background);
        pill.BorderThickness = new Thickness(state == TabBadgeState.Quiet ? 1 : 0);
        pill.Use(Border.BorderBrushProperty, "Mat.Border");
    }

    /// <summary>The dot on a folded item's icon (shown while <c>Tag</c> is true).</summary>
    public static Ellipse Dot(string brush = "Mat.Accent") => new Ellipse { Width = 8, Height = 8, IsHitTestVisible = false, Tag = false }.Use(Shape.FillProperty, brush);

    private static void Detach(Control control)
    {
        if (control.Parent is Panel panel)
        {
            panel.Children.Remove(control);
        }
    }
}
