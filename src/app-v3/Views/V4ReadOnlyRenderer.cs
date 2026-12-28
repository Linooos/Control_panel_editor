using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using WinControlBar.App.Services;

namespace WinControlBar.App.Views;

/// <summary>
/// Builds a static, illustrative preview of v4 providers, groups and
/// primitives. Every element is non-hit-testable and non-focusable; this file
/// contains no buttons, input controls, event subscriptions, commands, network
/// calls or device calls. Pending intent is shown only as a static waiting
/// marker; authoritative checked/value data is never replaced optimistically.
/// </summary>
internal static class V4ReadOnlyRenderer
{
    private const double TileCardWidth = 300;

    private static string L(string key) => Loc.T(key);

    private static Brush ThemeBrush(string key, Brush fallback)
    {
        try
        {
            if (Application.Current.Resources.TryGetValue(key, out object value) && value is Brush brush)
                return brush;
        }
        catch
        {
        }
        return fallback;
    }

    private static Brush SecondaryBrush() =>
        ThemeBrush("TextFillColorSecondaryBrush", new SolidColorBrush(Microsoft.UI.Colors.Gray));

    private static Brush PrimaryBrush() =>
        ThemeBrush("TextFillColorPrimaryBrush", new SolidColorBrush(Microsoft.UI.Colors.Gray));

    private static T Static<T>(T element) where T : UIElement
    {
        element.IsHitTestVisible = false;
        element.IsTabStop = false;
        return element;
    }

    private static Border NewBorder() => Static(new Border());
    private static StackPanel NewStack(Orientation orientation = Orientation.Vertical) =>
        Static(new StackPanel { Orientation = orientation });
    private static Grid NewGrid() => Static(new Grid());

    private static TextBlock NewText(string text, double fontSize, Brush foreground,
        bool wrap = true, double? maxWidth = null)
    {
        var block = Static(new TextBlock
        {
            Text = text,
            FontSize = fontSize,
            Foreground = foreground,
            TextWrapping = wrap ? TextWrapping.Wrap : TextWrapping.NoWrap,
            VerticalAlignment = VerticalAlignment.Center,
        });
        if (maxWidth is double width) block.MaxWidth = width;
        return block;
    }

    private static FontIcon NewIcon(string glyph, double size, Brush foreground) =>
        Static(new FontIcon
        {
            Glyph = glyph,
            FontSize = size,
            Foreground = foreground,
            VerticalAlignment = VerticalAlignment.Center,
        });

    public static FrameworkElement BuildProviderCard(V4LiveProviderView provider)
    {
        string title = string.IsNullOrWhiteSpace(provider.Title) ? L("cg_unnamed") : provider.Title;
        string statusText = provider.Online ? L("cg_online") : L("cg_offline");
        var root = NewStack();
        root.Spacing = 10;

        var head = NewGrid();
        head.ColumnSpacing = 12;
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        TextBlock titleBlock = NewText(title, 16, PrimaryBrush());
        head.Children.Add(titleBlock);
        var statusRow = NewStack(Orientation.Horizontal);
        statusRow.Spacing = 5;
        statusRow.VerticalAlignment = VerticalAlignment.Center;
        Brush statusBrush = provider.Online
            ? ThemeBrush("SystemFillColorSuccessBrush", new SolidColorBrush(Microsoft.UI.Colors.ForestGreen))
            : SecondaryBrush();
        statusRow.Children.Add(NewIcon(provider.Online ? "\uE73E" : "\uE711", 12, statusBrush));
        statusRow.Children.Add(NewText(statusText, 12, SecondaryBrush(), wrap: false));
        Grid.SetColumn(statusRow, 1);
        head.Children.Add(statusRow);
        root.Children.Add(head);

        var groupsHost = NewStack();
        groupsHost.Spacing = 10;
        if (provider.Groups.Count == 0)
        {
            TextBlock empty = NewText(L("cg_group_empty"), 12, SecondaryBrush());
            empty.Opacity = 0.8;
            groupsHost.Children.Add(empty);
        }
        else
        {
            var rowGroups = NewStack();
            rowGroups.Spacing = 8;
            WinControlBar.App.Controls.WrapPanel? tileWrap = null;
            foreach (V4LiveGroupView group in provider.Groups)
            {
                bool tile = group.Template is V4LiveViewBuilder.TemplateActionTile
                    or V4LiveViewBuilder.TemplateSplitTile;
                if (tile)
                {
                    tileWrap ??= Static(new WinControlBar.App.Controls.WrapPanel
                    {
                        HorizontalSpacing = 10,
                        VerticalSpacing = 10,
                        HorizontalAlignment = HorizontalAlignment.Left,
                    });
                    tileWrap.Children.Add(BuildGroupCard(group, tile: true));
                }
                else
                {
                    rowGroups.Children.Add(BuildGroupCard(group, tile: false));
                }
            }
            if (rowGroups.Children.Count > 0) groupsHost.Children.Add(rowGroups);
            if (tileWrap != null && tileWrap.Children.Count > 0) groupsHost.Children.Add(tileWrap);
        }
        groupsHost.Opacity = provider.Online ? 1.0 : 0.55;
        root.Children.Add(groupsHost);

        Border card = NewBorder();
        card.Background = ThemeBrush("CardBackgroundFillColorDefaultBrush",
            new SolidColorBrush(Microsoft.UI.Colors.Transparent));
        card.BorderBrush = ThemeBrush("CardStrokeColorDefaultBrush",
            new SolidColorBrush(Microsoft.UI.Colors.Gray));
        card.BorderThickness = new Thickness(1);
        card.CornerRadius = new CornerRadius(8);
        card.Padding = new Thickness(18, 14, 18, 14);
        card.Child = root;
        AutomationProperties.SetName(card, title + " " + statusText);
        return card;
    }

    private static FrameworkElement BuildGroupCard(V4LiveGroupView group, bool tile)
    {
        string title = string.IsNullOrWhiteSpace(group.Title) ? L("cg_unnamed") : group.Title;
        Border card = NewBorder();
        card.Background = ThemeBrush("CardBackgroundFillColorSecondaryBrush",
            new SolidColorBrush(Microsoft.UI.Colors.Transparent));
        card.BorderBrush = ThemeBrush("CardStrokeColorDefaultBrush",
            new SolidColorBrush(Microsoft.UI.Colors.Gray));
        card.BorderThickness = new Thickness(1);
        card.CornerRadius = new CornerRadius(6);
        card.Padding = new Thickness(12, 10, 12, 10);
        if (tile)
        {
            card.Width = TileCardWidth;
            card.HorizontalAlignment = HorizontalAlignment.Left;
            card.Child = BuildTileGroup(group, title);
        }
        else
        {
            var root = NewStack();
            root.Spacing = 8;
            root.Children.Add(NewText(title, 14, PrimaryBrush()));
            FrameworkElement? body = BuildRowTemplate(group);
            if (body != null)
            {
                root.Children.Add(body);
            }
            else
            {
                TextBlock empty = NewText(L("cg_group_empty"), 12, SecondaryBrush());
                empty.Opacity = 0.8;
                root.Children.Add(empty);
            }
            card.Child = root;
        }
        return card;
    }

    private static V4LiveItemView? FindVisible(V4LiveGroupView group, string slot)
    {
        foreach (V4LiveItemView item in group.Items)
        {
            if (item.Visible && item.Slot == slot) return item;
        }
        return null;
    }

    private static FrameworkElement? BuildRowTemplate(V4LiveGroupView group)
    {
        return group.Template switch
        {
            V4LiveViewBuilder.TemplateSliderRow => BuildSliderRow(group, withState: false),
            V4LiveViewBuilder.TemplateSliderWithState => BuildSliderRow(group, withState: true),
            V4LiveViewBuilder.TemplateInfoRow => BuildInfoRow(group),
            _ => null,
        };
    }

    private static FrameworkElement? BuildSliderRow(V4LiveGroupView group, bool withState)
    {
        var grid = NewGrid();
        grid.ColumnSpacing = 10;
        grid.HorizontalAlignment = HorizontalAlignment.Stretch;

        V4LiveItemView? lead = FindVisible(group, "lead");
        V4LiveItemView? spacer = FindVisible(group, "spacer");
        V4LiveItemView? main = FindVisible(group, "main");
        V4LiveItemView? value = FindVisible(group, "value");
        V4LiveItemView? state = withState ? FindVisible(group, "state") : null;
        V4LiveItemView? trail = withState ? null : FindVisible(group, "trail");
        bool grow = spacer != null && spacer.SpacerGrow;
        int column = 0;

        AddSlot(grid, ref column, GridLength.Auto,
            lead == null ? null : BuildItem(lead));
        if (spacer != null)
        {
            AddSlot(grid, ref column,
                grow ? new GridLength(1, GridUnitType.Star) : GridLength.Auto,
                BuildSpacerElement(spacer));
        }
        if (main != null)
        {
            AddSlot(grid, ref column,
                grow ? new GridLength(180) : new GridLength(1, GridUnitType.Star),
                BuildItem(main));
        }
        AddSlot(grid, ref column, GridLength.Auto,
            value == null ? null : BuildItem(value, textMaxWidth: 170));
        if (state != null)
        {
            AddSlot(grid, ref column, GridLength.Auto,
                BuildItem(state, labelMaxWidth: 120));
        }
        else if (trail != null)
        {
            AddSlot(grid, ref column, GridLength.Auto, BuildItem(trail));
        }
        return grid.Children.Count == 0 ? null : grid;
    }

    private static FrameworkElement? BuildInfoRow(V4LiveGroupView group)
    {
        var grid = NewGrid();
        grid.ColumnSpacing = 10;
        grid.HorizontalAlignment = HorizontalAlignment.Stretch;

        V4LiveItemView? lead = FindVisible(group, "lead");
        V4LiveItemView? spacer = FindVisible(group, "spacer");
        V4LiveItemView? text = FindVisible(group, "text");
        V4LiveItemView? action = FindVisible(group, "action");
        bool grow = spacer != null && spacer.SpacerGrow;
        int column = 0;

        AddSlot(grid, ref column, GridLength.Auto,
            lead == null ? null : BuildItem(lead));
        if (spacer != null)
        {
            AddSlot(grid, ref column,
                grow ? new GridLength(1, GridUnitType.Star) : GridLength.Auto,
                BuildSpacerElement(spacer));
        }
        AddSlot(grid, ref column,
            grow ? GridLength.Auto : new GridLength(1, GridUnitType.Star),
            text == null ? null : BuildItem(text, textMaxWidth: grow ? 300 : 360));
        AddSlot(grid, ref column, GridLength.Auto,
            action == null ? null : BuildItem(action, labelMaxWidth: 130));
        return grid.Children.Count == 0 ? null : grid;
    }

    private static FrameworkElement BuildTileGroup(V4LiveGroupView group, string title)
    {
        var root = NewStack();
        root.Spacing = 8;
        var grid = NewGrid();
        grid.ColumnSpacing = 8;
        grid.HorizontalAlignment = HorizontalAlignment.Stretch;

        V4LiveItemView? badge = FindVisible(group, "badge");
        V4LiveItemView? spacer = FindVisible(group, "spacer");
        V4LiveItemView? action = FindVisible(group, "action");
        V4LiveItemView? label = FindVisible(group, "label");
        bool grow = spacer != null && spacer.SpacerGrow;
        int column = 0;

        AddSlot(grid, ref column, GridLength.Auto,
            badge == null ? null : BuildItem(badge));
        TextBlock titleBlock = NewText(title, 14, PrimaryBrush(), maxWidth: grow ? 104 : null);
        titleBlock.VerticalAlignment = VerticalAlignment.Center;
        AddSlot(grid, ref column,
            grow ? GridLength.Auto : new GridLength(1, GridUnitType.Star), titleBlock);
        if (spacer != null)
        {
            AddSlot(grid, ref column,
                grow ? new GridLength(1, GridUnitType.Star) : GridLength.Auto,
                BuildSpacerElement(spacer));
        }
        AddSlot(grid, ref column, GridLength.Auto,
            action == null ? null : BuildItem(action, labelMaxWidth: 104));
        if (grid.Children.Count > 0) root.Children.Add(grid);
        if (label != null)
        {
            FrameworkElement? labelElement = BuildItem(label, textMaxWidth: 276);
            if (labelElement != null) root.Children.Add(labelElement);
        }
        bool anyVisibleControl = group.Items.Any(i => i.Visible && i.Kind != "v4.spacer");
        if (!anyVisibleControl)
        {
            TextBlock empty = NewText(L("cg_group_empty"), 12, SecondaryBrush());
            empty.Opacity = 0.8;
            root.Children.Add(empty);
        }
        return root;
    }

    private static void AddSlot(Grid grid, ref int column, GridLength width, FrameworkElement? child)
    {
        if (child == null) return;
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = width });
        Grid.SetColumn(child, column);
        grid.Children.Add(child);
        column++;
    }

    private static FrameworkElement? BuildItem(V4LiveItemView item, double textMaxWidth = 300,
        double labelMaxWidth = 150)
    {
        if (!item.Visible || item.IsSpacer) return null;
        FrameworkElement? core = item.Kind switch
        {
            "v4.button" => BuildActionVisual(item, isState: false, isSplit: false, labelMaxWidth),
            "v4.state_button" => BuildActionVisual(item, isState: true, isSplit: false, labelMaxWidth),
            "v4.split_state_button" => BuildActionVisual(item, isState: false, isSplit: true, labelMaxWidth),
            "v4.icon" => BuildIconVisual(item),
            "v4.text" => BuildTextVisual(item, textMaxWidth),
            "v4.slider" => BuildSliderVisual(item),
            "v4.slider_trailing_button" => BuildTrailingVisual(item),
            _ => null,
        };
        if (core == null) return null;
        return WrapWithStatus(core, item);
    }

    private static FrameworkElement? BuildSpacerElement(V4LiveItemView spacer)
    {
        if (!spacer.Visible || !spacer.IsSpacer) return null;
        Border blank = NewBorder();
        blank.Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
        blank.Child = null;
        double width = Math.Clamp(spacer.SpacerWidth, 0, 480);
        if (spacer.SpacerGrow)
        {
            blank.MinWidth = width;
            blank.MinHeight = 1;
            blank.HorizontalAlignment = HorizontalAlignment.Stretch;
            blank.VerticalAlignment = VerticalAlignment.Stretch;
        }
        else
        {
            blank.Width = width;
            blank.MinWidth = width;
            blank.Height = 1;
            blank.VerticalAlignment = VerticalAlignment.Center;
        }
        return blank;
    }

    private static FrameworkElement WrapWithStatus(FrameworkElement core, V4LiveItemView item)
    {
        string? statusText = string.IsNullOrWhiteSpace(item.Props.StatusText) ? null : item.Props.StatusText;
        bool showPending = item.HasPending;
        bool showBusy = item.IsBusy && !showPending;
        if (!showPending && !showBusy && statusText == null)
        {
            core.VerticalAlignment = VerticalAlignment.Center;
            return core;
        }

        var column = NewStack();
        column.Spacing = 3;
        column.VerticalAlignment = VerticalAlignment.Center;
        column.Children.Add(core);
        if (showPending)
        {
            column.Children.Add(BuildStatusPill("\uE823", L("cg_v4_pending"), warning: true));
        }
        else if (showBusy)
        {
            column.Children.Add(BuildStatusPill("\uE823", L("cg_v4_busy"), warning: false));
        }
        if (statusText != null)
        {
            column.Children.Add(NewText(statusText, 11, StatusBrush(item.Props.Status)));
        }
        return column;
    }

    private static FrameworkElement BuildStatusPill(string glyph, string text, bool warning)
    {
        Brush foreground = warning
            ? ThemeBrush("SystemFillColorCautionBrush", new SolidColorBrush(Microsoft.UI.Colors.DarkGoldenrod))
            : SecondaryBrush();
        var content = NewStack(Orientation.Horizontal);
        content.Spacing = 4;
        content.Children.Add(NewIcon(glyph, 11, foreground));
        content.Children.Add(NewText(text, 11, foreground, wrap: false));
        Border pill = NewBorder();
        pill.Background = ThemeBrush("SubtleFillColorSecondaryBrush",
            new SolidColorBrush(Microsoft.UI.Colors.Transparent));
        pill.BorderBrush = ThemeBrush("CardStrokeColorDefaultBrush",
            new SolidColorBrush(Microsoft.UI.Colors.Gray));
        pill.BorderThickness = new Thickness(1);
        pill.CornerRadius = new CornerRadius(8);
        pill.Padding = new Thickness(6, 1, 6, 1);
        pill.HorizontalAlignment = HorizontalAlignment.Left;
        pill.Child = content;
        return pill;
    }

    private static Brush StatusBrush(string? status)
    {
        return status switch
        {
            "ok" => ThemeBrush("SystemFillColorSuccessBrush",
                new SolidColorBrush(Microsoft.UI.Colors.ForestGreen)),
            "warning" => ThemeBrush("SystemFillColorCautionBrush",
                new SolidColorBrush(Microsoft.UI.Colors.DarkGoldenrod)),
            "error" or "offline" => ThemeBrush("SystemFillColorCriticalBrush",
                new SolidColorBrush(Microsoft.UI.Colors.IndianRed)),
            _ => SecondaryBrush(),
        };
    }

    private static FrameworkElement BuildSliderVisual(V4LiveItemView item)
    {
        V4PropsView props = item.Props;
        double min = props.Min ?? 0;
        double max = props.Max ?? 100;
        if (!double.IsFinite(min) || !double.IsFinite(max) || max <= min)
        {
            min = 0;
            max = 100;
        }
        double value = item.AuthoritativeSliderValue ?? props.Value ?? min;
        if (!double.IsFinite(value)) value = min;
        value = Math.Clamp(value, min, max);

        var panel = NewStack();
        panel.Spacing = 4;
        panel.MinWidth = 140;
        panel.HorizontalAlignment = HorizontalAlignment.Stretch;
        panel.VerticalAlignment = VerticalAlignment.Center;
        TextBlock valueText = NewText(item.AuthoritativeSliderText, 12, PrimaryBrush());
        valueText.VerticalAlignment = VerticalAlignment.Center;
        panel.Children.Add(valueText);
        ProgressBar bar = Static(new ProgressBar
        {
            Minimum = min,
            Maximum = max,
            Value = value,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Center,
            MinWidth = 140,
        });
        panel.Children.Add(bar);
        if (!props.EffectiveEnabled || props.EffectiveBusy) panel.Opacity = 0.6;
        return panel;
    }

    private static FrameworkElement BuildIconVisual(V4LiveItemView item)
    {
        V4PropsView props = item.Props;
        double size = props.Size switch { "small" => 14, "large" => 24, _ => 18 };
        return NewIcon(string.IsNullOrEmpty(props.Glyph) ? "\uE9CA" : props.Glyph, size, ToneBrush(props.Tone));
    }

    private static FrameworkElement BuildTextVisual(V4LiveItemView item, double maxWidth)
    {
        V4PropsView props = item.Props;
        double size = props.Typography switch { "title" => 16, "caption" => 12, "value" => 14, _ => 14 };
        TextBlock text = NewText(props.Text ?? "", size, ToneBrush(props.Tone), maxWidth: maxWidth);
        if (props.MaxLines is int maxLines && maxLines > 0) text.MaxLines = maxLines;
        return text;
    }

    private static FrameworkElement BuildActionVisual(V4LiveItemView item, bool isState, bool isSplit,
        double maxLabelWidth)
    {
        V4PropsView props = item.Props;
        bool checkedNow = item.AuthoritativeChecked;
        bool accent = props.Variant == "accent" || ((isState || isSplit) && checkedNow);
        bool subtle = props.Variant == "subtle";
        Brush bg = accent
            ? ThemeBrush("AccentFillColorDefaultBrush", new SolidColorBrush(Microsoft.UI.Colors.SteelBlue))
            : subtle
                ? ThemeBrush("SubtleFillColorSecondaryBrush", new SolidColorBrush(Microsoft.UI.Colors.Transparent))
                : ThemeBrush("ControlFillColorDefaultBrush", new SolidColorBrush(Microsoft.UI.Colors.Transparent));
        Brush fg = accent
            ? ThemeBrush("TextOnAccentFillColorPrimaryBrush", new SolidColorBrush(Microsoft.UI.Colors.White))
            : props.Variant == "danger"
                ? ThemeBrush("SystemFillColorCriticalBrush", new SolidColorBrush(Microsoft.UI.Colors.IndianRed))
                : ThemeBrush("TextFillColorPrimaryBrush", new SolidColorBrush(Microsoft.UI.Colors.Gray));
        Brush stroke = accent
            ? bg
            : ThemeBrush("ControlStrokeColorDefaultBrush", new SolidColorBrush(Microsoft.UI.Colors.Gray));

        var content = NewStack(Orientation.Horizontal);
        content.Spacing = 6;
        content.VerticalAlignment = VerticalAlignment.Center;
        if ((isState || isSplit) && checkedNow)
            content.Children.Add(NewIcon("\uE73E", 11, fg));
        if (!string.IsNullOrEmpty(props.Glyph))
            content.Children.Add(NewIcon(props.Glyph, 14, fg));
        if (!string.IsNullOrEmpty(props.Label))
        {
            TextBlock label = NewText(props.Label, 13, fg, maxWidth: maxLabelWidth);
            label.VerticalAlignment = VerticalAlignment.Center;
            content.Children.Add(label);
        }
        if (isSplit)
        {
            Border divider = NewBorder();
            divider.Width = 1;
            divider.Height = 16;
            divider.Background = stroke;
            divider.Opacity = 0.6;
            divider.VerticalAlignment = VerticalAlignment.Center;
            content.Children.Add(divider);
            FontIcon more = NewIcon(string.IsNullOrEmpty(props.MoreGlyph) ? "\uE70D" : props.MoreGlyph, 11, fg);
            more.Opacity = props.EffectiveMoreEnabled ? 1.0 : 0.45;
            content.Children.Add(more);
        }

        Border visual = NewBorder();
        visual.Background = bg;
        visual.BorderBrush = stroke;
        visual.BorderThickness = new Thickness(1);
        visual.CornerRadius = new CornerRadius(6);
        visual.Padding = new Thickness(10, 6, 10, 6);
        visual.HorizontalAlignment = HorizontalAlignment.Left;
        visual.VerticalAlignment = VerticalAlignment.Center;
        visual.Opacity = props.EffectiveEnabled && !props.EffectiveBusy ? 1.0 : 0.55;
        visual.Child = content;
        return visual;
    }

    private static FrameworkElement BuildTrailingVisual(V4LiveItemView item)
    {
        V4PropsView props = item.Props;
        bool toggled = props.Mode == "toggle" && item.AuthoritativeChecked;
        Brush bg = toggled
            ? ThemeBrush("AccentFillColorDefaultBrush", new SolidColorBrush(Microsoft.UI.Colors.SteelBlue))
            : ThemeBrush("SubtleFillColorSecondaryBrush", new SolidColorBrush(Microsoft.UI.Colors.Transparent));
        Brush fg = toggled
            ? ThemeBrush("TextOnAccentFillColorPrimaryBrush", new SolidColorBrush(Microsoft.UI.Colors.White))
            : ThemeBrush("TextFillColorPrimaryBrush", new SolidColorBrush(Microsoft.UI.Colors.Gray));
        Border visual = NewBorder();
        visual.Background = bg;
        visual.BorderBrush = ThemeBrush("ControlStrokeColorDefaultBrush",
            new SolidColorBrush(Microsoft.UI.Colors.Gray));
        visual.BorderThickness = new Thickness(1);
        visual.CornerRadius = new CornerRadius(6);
        visual.Padding = new Thickness(8, 6, 8, 6);
        visual.MinWidth = 32;
        visual.HorizontalAlignment = HorizontalAlignment.Left;
        visual.VerticalAlignment = VerticalAlignment.Center;
        visual.Opacity = props.EffectiveEnabled ? 1.0 : 0.55;
        visual.Child = NewIcon(string.IsNullOrEmpty(props.Glyph) ? "\uE768" : props.Glyph, 14, fg);
        return visual;
    }

    private static Brush ToneBrush(string? tone)
    {
        string key = tone switch
        {
            "secondary" => "TextFillColorSecondaryBrush",
            "accent" => "AccentTextFillColorPrimaryBrush",
            "success" => "SystemFillColorSuccessBrush",
            "warning" => "SystemFillColorCautionBrush",
            "danger" => "SystemFillColorCriticalBrush",
            _ => "TextFillColorPrimaryBrush",
        };
        return ThemeBrush(key, ThemeBrush("TextFillColorPrimaryBrush",
            new SolidColorBrush(Microsoft.UI.Colors.Gray)));
    }
}
