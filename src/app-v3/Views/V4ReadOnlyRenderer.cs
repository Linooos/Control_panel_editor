using System.Globalization;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using WinControlBar.App.Drafting;
using WinControlBar.App.Services;

namespace WinControlBar.App.Views;

/// <summary>
/// Builds the unified read-only Control Center appearance preview for both
/// published groups and review drafts. Every element is non-hit-testable and
/// non-focusable; this file creates no buttons, input controls, event
/// subscriptions, commands, network calls or device calls. Pending/busy intent
/// is shown only as a static waiting marker; authoritative checked/value data
/// is never replaced optimistically.
/// </summary>
internal static class V4ReadOnlyRenderer
{
    // Control Center's measured L1 host is 358 DIP wide with 17 DIP side
    // padding, leaving 324 DIP for the group row. Tile rows are drawn at 300
    // DIP to keep the action/split control spacing close to the Hook.
    private const double PreviewSurfaceWidth = 358;
    private const double PreviewSurfacePadding = 17;
    private const double PreviewContentWidth = 324;
    private const double TileSurfaceWidth = 300;
    private const double TileTitleMaxWidth = 72;
    private const double RowTitleMaxWidth = 88;
    private const double RowSpacerMaxWidth = 64;
    private const double TileSpacerMaxWidth = 32;
    private const double RowHeight = 36;
    private const double TileHeight = 48;

    private static string L(string key) => Loc.T(key);

    /// <summary>
    /// Resolves a theme resource when available. The returned Brush is a
    /// snapshot of the currently active theme, not a live ThemeResource
    /// reference, so callers must rebuild after ActualThemeChanged rather than
    /// cache it. A missing resource leaves the element's default theme styling
    /// in place instead of embedding a hard-coded light color.
    /// </summary>
    private static Brush? ThemeBrush(string key)
    {
        try
        {
            if (Application.Current.Resources.TryGetValue(key, out object value) && value is Brush brush)
                return brush;
        }
        catch
        {
        }
        return null;
    }

    private static Brush? SecondaryBrush() => ThemeBrush("TextFillColorSecondaryBrush");

    private static Brush? PrimaryBrush() => ThemeBrush("TextFillColorPrimaryBrush");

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

    private static TextBlock NewText(string text, double fontSize, Brush? foreground,
        bool wrap = true, double? maxWidth = null, int? maxLines = null,
        TextAlignment alignment = TextAlignment.Left)
    {
        var block = Static(new TextBlock
        {
            Text = text,
            FontSize = fontSize,
            TextWrapping = wrap ? TextWrapping.Wrap : TextWrapping.NoWrap,
            TextAlignment = alignment,
            VerticalAlignment = VerticalAlignment.Center,
        });
        if (foreground != null) block.Foreground = foreground;
        if (maxWidth is double width) block.MaxWidth = width;
        if (maxLines is int lines && lines > 0)
        {
            block.MaxLines = lines;
            block.TextTrimming = TextTrimming.CharacterEllipsis;
        }
        return block;
    }

    private static FontIcon NewIcon(string glyph, double size, Brush? foreground)
    {
        var icon = Static(new FontIcon
        {
            Glyph = glyph,
            FontSize = size,
            VerticalAlignment = VerticalAlignment.Center,
        });
        if (foreground != null) icon.Foreground = foreground;
        return icon;
    }

    private static void ApplyStrong(TextBlock block)
    {
        try { block.FontWeight = Microsoft.UI.Text.FontWeights.SemiBold; } catch { }
    }

    private static void SetBackground(Border border, Brush? brush)
    {
        if (brush != null) border.Background = brush;
    }

    private static void SetBorderBrush(Border border, Brush? brush)
    {
        if (brush != null) border.BorderBrush = brush;
    }

    // ------------------------------------------------------------------
    // Published provider heading (compact, not a card around all groups)
    // ------------------------------------------------------------------

    public static FrameworkElement BuildProviderHeader(V4LiveProviderView provider)
    {
        string title = string.IsNullOrWhiteSpace(provider.Title) ? L("cg_unnamed") : provider.Title;
        string statusText = provider.Online ? L("cg_online") : L("cg_offline");
        var grid = NewGrid();
        grid.ColumnSpacing = 10;
        grid.HorizontalAlignment = HorizontalAlignment.Stretch;
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        TextBlock titleBlock = NewText(title, 15, PrimaryBrush(), maxLines: 1);
        ApplyStrong(titleBlock);
        grid.Children.Add(titleBlock);

        var statusRow = NewStack(Orientation.Horizontal);
        statusRow.Spacing = 5;
        statusRow.VerticalAlignment = VerticalAlignment.Center;
        Brush? statusBrush = provider.Online
            ? ThemeBrush("SystemFillColorSuccessBrush")
            : SecondaryBrush();
        string statusGlyph = provider.Online ? "\uE73E" : "\uE711";
        statusRow.Children.Add(NewIcon(statusGlyph, 12, statusBrush));
        statusRow.Children.Add(NewText(statusText, 12, SecondaryBrush(), wrap: false));
        Grid.SetColumn(statusRow, 1);
        grid.Children.Add(statusRow);

        AutomationProperties.SetName(grid, title + " " + statusText);
        return grid;
    }

    public static FrameworkElement BuildProviderEmptyNote()
    {
        TextBlock empty = NewText(L("cg_group_empty"), 12, SecondaryBrush());
        empty.Opacity = 0.8;
        return empty;
    }

    // ------------------------------------------------------------------
    // Unified entry: metadata head + horizontal template surface
    // ------------------------------------------------------------------

    public static FrameworkElement BuildPreviewEntry(ControlPreviewEntry entry)
    {
        var root = NewStack();
        root.Spacing = 6;
        root.HorizontalAlignment = HorizontalAlignment.Stretch;
        root.Children.Add(BuildMetadataHead(entry));
        root.Children.Add(BuildPreviewSurface(entry));
        return root;
    }

    private static FrameworkElement BuildMetadataHead(ControlPreviewEntry entry)
    {
        var head = NewStack();
        head.Spacing = 2;
        head.HorizontalAlignment = HorizontalAlignment.Stretch;

        string templateName = L(ControlPreviewTemplates.LocalizationKey(entry.TemplateKind));
        string templateId = entry.TemplateKind == ControlPreviewTemplateKind.Unsupported
            ? ""
            : ControlPreviewTemplates.TemplateId(entry.TemplateKind);
        string statusText = DraftStatusText(entry.DraftStatus);
        string displayId = entry.GroupId.Length > 0 ? entry.GroupId : L("cg_unknown_id");
        string displayTitle = entry.Title.Length > 0
            ? entry.Title
            : entry.Source == ControlPreviewSource.ReviewDraft ? L("cg_draft_untitled") : L("cg_unnamed");
        string identity = string.Format(CultureInfo.CurrentCulture, L("cg_entry_identity_fmt"), displayId, displayTitle);

        var row1 = NewGrid();
        row1.ColumnSpacing = 8;
        row1.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row1.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        if (entry.Source == ControlPreviewSource.ReviewDraft)
            row1.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        TextBlock templateNameBlock = NewText(templateName, 13, PrimaryBrush(), maxLines: 1);
        ApplyStrong(templateNameBlock);
        row1.Children.Add(templateNameBlock);
        if (templateId.Length > 0)
        {
            TextBlock templateIdBlock = NewText(templateId, 11, SecondaryBrush(), maxLines: 1);
            templateIdBlock.Margin = new Thickness(6, 0, 0, 0);
            templateIdBlock.VerticalAlignment = VerticalAlignment.Bottom;
            Grid.SetColumn(templateIdBlock, 1);
            row1.Children.Add(templateIdBlock);
        }
        if (entry.Source == ControlPreviewSource.ReviewDraft)
        {
            Border badge = BuildDraftBadge(statusText, entry.DraftStatus == ControlDraftStatus.ReadyForReview);
            badge.HorizontalAlignment = HorizontalAlignment.Right;
            badge.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(badge, 2);
            row1.Children.Add(badge);
        }
        head.Children.Add(row1);

        var row2 = NewGrid();
        row2.ColumnSpacing = 8;
        row2.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        if (entry.Source == ControlPreviewSource.ReviewDraft)
            row2.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        TextBlock identityBlock = NewText(identity, 12, SecondaryBrush(), maxLines: 2);
        identityBlock.VerticalAlignment = VerticalAlignment.Top;
        row2.Children.Add(identityBlock);
        if (entry.Source == ControlPreviewSource.ReviewDraft)
        {
            string validation = entry.DraftValidationOk == null
                ? L("cg_draft_validation_none")
                : entry.DraftValidationOk.Value ? L("cg_draft_validation_ok") : L("cg_draft_validation_failed");
            TextBlock validationBlock = NewText(
                string.Format(CultureInfo.CurrentCulture, L("cg_draft_validation_fmt"), validation),
                11, SecondaryBrush(), wrap: false);
            validationBlock.VerticalAlignment = VerticalAlignment.Top;
            validationBlock.TextAlignment = TextAlignment.Right;
            Grid.SetColumn(validationBlock, 1);
            row2.Children.Add(validationBlock);
        }
        head.Children.Add(row2);

        AutomationProperties.SetName(head, templateName + " " + identity + (entry.Source == ControlPreviewSource.ReviewDraft ? " " + statusText : ""));
        return head;
    }

    private static string DraftStatusText(string status) => status switch
    {
        ControlDraftStatus.Draft => L("cg_draft_status_draft"),
        ControlDraftStatus.ReadyForReview => L("cg_draft_status_ready"),
        _ => L("cg_draft_status_unknown"),
    };

    private static Border BuildDraftBadge(string text, bool accent)
    {
        Brush? fg = accent
            ? ThemeBrush("TextOnAccentFillColorPrimaryBrush") ?? PrimaryBrush()
            : PrimaryBrush();
        Border badge = NewBorder();
        SetBackground(badge, accent
            ? ThemeBrush("AccentFillColorDefaultBrush")
            : ThemeBrush("SubtleFillColorSecondaryBrush"));
        SetBorderBrush(badge, accent
            ? ThemeBrush("AccentFillColorDefaultBrush")
            : ThemeBrush("CardStrokeColorDefaultBrush"));
        badge.BorderThickness = new Thickness(1);
        badge.CornerRadius = new CornerRadius(10);
        badge.Padding = new Thickness(8, 2, 8, 2);
        badge.VerticalAlignment = VerticalAlignment.Top;
        badge.Child = NewText(text, 11, fg, wrap: false);
        return badge;
    }

    private static FrameworkElement BuildPreviewSurface(ControlPreviewEntry entry)
    {
        Border surface = NewBorder();
        surface.Width = PreviewSurfaceWidth;
        surface.MaxWidth = PreviewSurfaceWidth;
        surface.HorizontalAlignment = HorizontalAlignment.Left;
        SetBackground(surface, ThemeBrush("CardBackgroundFillColorSecondaryBrush") ?? ThemeBrush("CardBackgroundFillColorDefaultBrush"));
        SetBorderBrush(surface, ThemeBrush("CardStrokeColorDefaultBrush"));
        surface.BorderThickness = new Thickness(1);
        surface.CornerRadius = new CornerRadius(8);
        surface.Padding = new Thickness(PreviewSurfacePadding);
        if (entry.Source == ControlPreviewSource.Published && !entry.ProviderOnline) surface.Opacity = 0.6;

        if (!entry.Previewable)
        {
            surface.Child = BuildUnavailableContent();
            return surface;
        }
        if (!entry.Group.HasVisibleControls)
        {
            surface.Child = BuildEmptyContent();
            return surface;
        }

        FrameworkElement? content = entry.TemplateKind switch
        {
            ControlPreviewTemplateKind.SliderRow => BuildSliderTemplate(entry.Group, withState: false),
            ControlPreviewTemplateKind.SliderWithState => BuildSliderTemplate(entry.Group, withState: true),
            ControlPreviewTemplateKind.ActionTile => BuildTileTemplate(entry.Group, split: false),
            ControlPreviewTemplateKind.SplitTile => BuildTileTemplate(entry.Group, split: true),
            ControlPreviewTemplateKind.InfoRow => BuildInfoTemplate(entry.Group),
            _ => null,
        };
        surface.Child = content ?? BuildEmptyContent();
        return surface;
    }

    private static FrameworkElement BuildUnavailableContent()
    {
        var panel = NewStack();
        panel.Spacing = 2;
        panel.Children.Add(NewText(L("cg_preview_unsupported"), 13, PrimaryBrush()));
        panel.Children.Add(NewText(L("cg_preview_no_controls"), 12, SecondaryBrush()));
        return panel;
    }

    private static FrameworkElement BuildEmptyContent()
    {
        TextBlock empty = NewText(L("cg_group_empty"), 12, SecondaryBrush());
        empty.Opacity = 0.8;
        return empty;
    }

    // ------------------------------------------------------------------
    // Five real horizontal template layouts (read-only simulation)
    // ------------------------------------------------------------------

    private static V4LiveItemView? FindVisible(ControlPreviewGroup group, string slot)
    {
        foreach (V4LiveItemView item in group.Items)
        {
            if (item.Visible && item.Slot == slot) return item;
        }
        return null;
    }

    private static TextBlock BuildSurfaceTitle(ControlPreviewGroup group, double maxWidth)
    {
        string title = string.IsNullOrWhiteSpace(group.Title) ? L("cg_unnamed") : group.Title;
        TextBlock block = NewText(title, 12, PrimaryBrush(), wrap: false, maxWidth: maxWidth, maxLines: 1);
        block.VerticalAlignment = VerticalAlignment.Center;
        return block;
    }

    private static FrameworkElement? BuildSliderTemplate(ControlPreviewGroup group, bool withState)
    {
        var grid = NewGrid();
        grid.ColumnSpacing = 6;
        grid.MinHeight = RowHeight;
        grid.MaxWidth = PreviewContentWidth;
        grid.HorizontalAlignment = HorizontalAlignment.Stretch;
        grid.VerticalAlignment = VerticalAlignment.Center;

        V4LiveItemView? lead = FindVisible(group, "lead");
        V4LiveItemView? spacer = FindVisible(group, "spacer");
        V4LiveItemView? main = FindVisible(group, "main");
        V4LiveItemView? value = FindVisible(group, "value");
        V4LiveItemView? state = withState ? FindVisible(group, "state") : null;
        V4LiveItemView? trail = withState ? null : FindVisible(group, "trail");
        bool grow = spacer != null && spacer.SpacerGrow;
        int column = 0;

        AddSlot(grid, ref column, GridLength.Auto, BuildSurfaceTitle(group, RowTitleMaxWidth));
        AddSlot(grid, ref column, GridLength.Auto, lead == null ? null : BuildItem(lead));
        if (spacer != null)
        {
            AddSlot(grid, ref column,
                grow ? new GridLength(1, GridUnitType.Star) : GridLength.Auto,
                BuildSpacerElement(spacer, RowSpacerMaxWidth));
        }
        AddSlot(grid, ref column,
            grow ? new GridLength(120) : new GridLength(1, GridUnitType.Star),
            main == null ? null : BuildItem(main, textMaxWidth: 240));
        if (state != null)
        {
            AddSlot(grid, ref column, GridLength.Auto,
                BuildItem(state, labelMaxWidth: 84, actionHeight: RowHeight, actionMinWidth: 56, actionMinHeight: RowHeight));
        }
        if (value != null)
        {
            AddSlot(grid, ref column, GridLength.Auto,
                BuildItem(value, textMaxWidth: 96, alignRight: true));
        }
        if (trail != null)
        {
            AddSlot(grid, ref column, GridLength.Auto, BuildItem(trail));
        }
        return grid.Children.Count == 0 ? null : grid;
    }

    private static FrameworkElement? BuildInfoTemplate(ControlPreviewGroup group)
    {
        var grid = NewGrid();
        grid.ColumnSpacing = 6;
        grid.MinHeight = RowHeight;
        grid.MaxWidth = PreviewContentWidth;
        grid.HorizontalAlignment = HorizontalAlignment.Stretch;
        grid.VerticalAlignment = VerticalAlignment.Center;

        V4LiveItemView? lead = FindVisible(group, "lead");
        V4LiveItemView? spacer = FindVisible(group, "spacer");
        V4LiveItemView? text = FindVisible(group, "text");
        V4LiveItemView? action = FindVisible(group, "action");
        bool grow = spacer != null && spacer.SpacerGrow;
        int column = 0;

        AddSlot(grid, ref column, GridLength.Auto, lead == null ? null : BuildItem(lead));
        if (spacer != null)
        {
            AddSlot(grid, ref column,
                grow ? new GridLength(1, GridUnitType.Star) : GridLength.Auto,
                BuildSpacerElement(spacer, RowSpacerMaxWidth));
        }
        FrameworkElement? textElement = text == null
            ? null
            : BuildItem(text, textMaxWidth: grow ? 168 : 280);
        if (textElement != null && !grow) textElement.MinWidth = 48;
        AddSlot(grid, ref column,
            grow ? GridLength.Auto : new GridLength(1, GridUnitType.Star),
            textElement);
        if (action != null)
        {
            AddSlot(grid, ref column, GridLength.Auto,
                BuildItem(action, labelMaxWidth: 120, actionHeight: RowHeight, actionMinWidth: 64, actionMinHeight: RowHeight));
        }
        return grid.Children.Count == 0 ? null : grid;
    }

    private static FrameworkElement? BuildTileTemplate(ControlPreviewGroup group, bool split)
    {
        var row = NewGrid();
        row.ColumnSpacing = 6;
        row.MinHeight = TileHeight;
        row.Width = TileSurfaceWidth;
        row.MaxWidth = TileSurfaceWidth;
        row.HorizontalAlignment = HorizontalAlignment.Left;
        row.VerticalAlignment = VerticalAlignment.Center;

        V4LiveItemView? spacer = FindVisible(group, "spacer");
        V4LiveItemView? action = FindVisible(group, "action");
        V4LiveItemView? badge = FindVisible(group, "badge");
        V4LiveItemView? label = FindVisible(group, "label");
        bool grow = spacer != null && spacer.SpacerGrow;
        int column = 0;

        AddSlot(row, ref column, GridLength.Auto, BuildSurfaceTitle(group, TileTitleMaxWidth));
        if (spacer != null)
        {
            AddSlot(row, ref column,
                grow ? new GridLength(1, GridUnitType.Star) : GridLength.Auto,
                BuildSpacerElement(spacer, TileSpacerMaxWidth));
        }
        if (action != null)
        {
            double actionWidth = split ? 144 : 128;
            AddSlot(row, ref column, GridLength.Auto,
                BuildItem(action, labelMaxWidth: split ? 96 : 84,
                    actionWidth: actionWidth, actionHeight: TileHeight,
                    actionMinWidth: actionWidth, actionMinHeight: TileHeight));
        }
        if (badge != null)
        {
            AddSlot(row, ref column, GridLength.Auto, BuildItem(badge));
        }
        if (label != null)
        {
            FrameworkElement? labelElement = BuildItem(label, textMaxWidth: grow ? 84 : 120);
            AddSlot(row, ref column,
                grow ? GridLength.Auto : new GridLength(1, GridUnitType.Star),
                labelElement);
        }
        return row.Children.Count == 0 ? null : row;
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
        double labelMaxWidth = 150, bool alignRight = false,
        double actionWidth = double.NaN, double actionHeight = double.NaN,
        double actionMinWidth = 44, double actionMinHeight = 32)
    {
        if (!item.Visible || item.IsSpacer) return null;
        FrameworkElement? core = item.Kind switch
        {
            "v4.button" => BuildActionVisual(item, isState: false, isSplit: false, labelMaxWidth,
                actionWidth, actionHeight, actionMinWidth, actionMinHeight),
            "v4.state_button" => BuildActionVisual(item, isState: true, isSplit: false, labelMaxWidth,
                actionWidth, actionHeight, actionMinWidth, actionMinHeight),
            "v4.split_state_button" => BuildActionVisual(item, isState: false, isSplit: true, labelMaxWidth,
                actionWidth, actionHeight, actionMinWidth, actionMinHeight),
            "v4.icon" => BuildIconVisual(item),
            "v4.text" => BuildTextVisual(item, textMaxWidth, alignRight),
            "v4.slider" => BuildSliderVisual(item),
            "v4.slider_trailing_button" => BuildTrailingVisual(item),
            _ => null,
        };
        if (core == null) return null;
        return WrapWithStatus(core, item, textMaxWidth);
    }

    private static FrameworkElement? BuildSpacerElement(V4LiveItemView spacer, double maxWidth)
    {
        if (!spacer.Visible || !spacer.IsSpacer) return null;
        Border blank = NewBorder();
        double width = Math.Clamp(spacer.SpacerWidth, 0, 480);
        if (double.IsFinite(maxWidth) && maxWidth >= 0 && width > maxWidth) width = maxWidth;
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

    private static FrameworkElement WrapWithStatus(FrameworkElement core, V4LiveItemView item, double statusMaxWidth)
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
            column.Children.Add(NewText(statusText, 11, StatusBrush(item.Props.Status), maxWidth: statusMaxWidth));
        }
        return column;
    }

    private static FrameworkElement BuildStatusPill(string glyph, string text, bool warning)
    {
        Brush? foreground = warning
            ? ThemeBrush("SystemFillColorCautionBrush")
            : SecondaryBrush();
        var content = NewStack(Orientation.Horizontal);
        content.Spacing = 4;
        content.Children.Add(NewIcon(glyph, 11, foreground));
        content.Children.Add(NewText(text, 11, foreground, wrap: false));
        Border pill = NewBorder();
        SetBackground(pill, ThemeBrush("SubtleFillColorSecondaryBrush"));
        SetBorderBrush(pill, ThemeBrush("CardStrokeColorDefaultBrush"));
        pill.BorderThickness = new Thickness(1);
        pill.CornerRadius = new CornerRadius(8);
        pill.Padding = new Thickness(6, 1, 6, 1);
        pill.HorizontalAlignment = HorizontalAlignment.Left;
        pill.Child = content;
        return pill;
    }

    private static Brush? StatusBrush(string? status)
    {
        return status switch
        {
            "ok" => ThemeBrush("SystemFillColorSuccessBrush"),
            "warning" => ThemeBrush("SystemFillColorCautionBrush"),
            "error" or "offline" => ThemeBrush("SystemFillColorCriticalBrush"),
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
        double ratio = ControlPreviewStyle.SliderRatio(min, max, value);

        var grid = NewGrid();
        grid.MinWidth = 96;
        grid.MinHeight = 32;
        grid.VerticalAlignment = VerticalAlignment.Center;
        grid.HorizontalAlignment = HorizontalAlignment.Stretch;
        int column = 0;

        var bars = NewGrid();
        bars.Height = 24;
        bars.HorizontalAlignment = HorizontalAlignment.Stretch;
        bars.VerticalAlignment = VerticalAlignment.Center;
        bars.ColumnDefinitions.Add(new ColumnDefinition
        {
            Width = ratio <= 0 ? new GridLength(0) : new GridLength(ratio, GridUnitType.Star)
        });
        bars.ColumnDefinitions.Add(new ColumnDefinition
        {
            Width = ratio >= 1 ? new GridLength(0) : new GridLength(1 - ratio, GridUnitType.Star)
        });

        Border baseTrack = NewBorder();
        baseTrack.Height = 4;
        baseTrack.CornerRadius = new CornerRadius(2);
        baseTrack.VerticalAlignment = VerticalAlignment.Center;
        baseTrack.HorizontalAlignment = HorizontalAlignment.Stretch;
        SetBackground(baseTrack, ThemeBrush("ControlStrokeColorDefaultBrush"));
        Grid.SetColumnSpan(baseTrack, 2);
        bars.Children.Add(baseTrack);

        Border fill = NewBorder();
        fill.Height = 4;
        fill.CornerRadius = new CornerRadius(2);
        fill.VerticalAlignment = VerticalAlignment.Center;
        fill.HorizontalAlignment = HorizontalAlignment.Stretch;
        SetBackground(fill, ThemeBrush("AccentFillColorDefaultBrush"));
        Grid.SetColumn(fill, 0);
        bars.Children.Add(fill);

        Border thumb = NewBorder();
        thumb.Width = 16;
        thumb.Height = 16;
        thumb.CornerRadius = new CornerRadius(8);
        SetBackground(thumb, ThemeBrush("CardBackgroundFillColorDefaultBrush"));
        SetBorderBrush(thumb, ThemeBrush("ControlStrokeColorDefaultBrush"));
        thumb.BorderThickness = new Thickness(1);
        thumb.HorizontalAlignment = HorizontalAlignment.Right;
        thumb.VerticalAlignment = VerticalAlignment.Center;
        thumb.Margin = new Thickness(0, 0, -8, 0);
        Border thumbCore = NewBorder();
        thumbCore.Width = 8;
        thumbCore.Height = 8;
        thumbCore.CornerRadius = new CornerRadius(4);
        SetBackground(thumbCore, ThemeBrush("AccentFillColorDefaultBrush"));
        thumbCore.HorizontalAlignment = HorizontalAlignment.Center;
        thumbCore.VerticalAlignment = VerticalAlignment.Center;
        thumb.Child = thumbCore;
        Grid.SetColumn(thumb, 0);
        bars.Children.Add(thumb);

        Border trackHost = NewBorder();
        trackHost.MinWidth = 80;
        trackHost.Height = 24;
        trackHost.Padding = new Thickness(8, 0, 8, 0);
        trackHost.HorizontalAlignment = HorizontalAlignment.Stretch;
        trackHost.VerticalAlignment = VerticalAlignment.Center;
        trackHost.Child = bars;
        AddSlot(grid, ref column, new GridLength(1, GridUnitType.Star), trackHost);

        if (props.EffectiveShowValue)
        {
            TextBlock valueText = NewText(item.AuthoritativeSliderText, 12, PrimaryBrush(), wrap: false,
                maxWidth: 96, alignment: TextAlignment.Right);
            valueText.MinWidth = 32;
            valueText.Margin = new Thickness(8, 0, 0, 0);
            valueText.VerticalAlignment = VerticalAlignment.Center;
            AddSlot(grid, ref column, GridLength.Auto, valueText);
        }

        if (!props.EffectiveEnabled) grid.Opacity = 0.55;
        return grid;
    }

    private static FrameworkElement BuildIconVisual(V4LiveItemView item)
    {
        V4PropsView props = item.Props;
        double size = props.Size switch { "small" => 12, "large" => 20, _ => 16 };
        return NewIcon(string.IsNullOrEmpty(props.Glyph) ? "\uE9CA" : props.Glyph, size, ToneBrush(props.Tone));
    }

    private static FrameworkElement BuildTextVisual(V4LiveItemView item, double maxWidth, bool alignRight)
    {
        V4PropsView props = item.Props;
        double size;
        bool strong = false;
        switch (props.Typography)
        {
            case "title":
                size = 15;
                strong = true;
                break;
            case "caption":
                size = 11;
                break;
            case "value":
                size = 13;
                strong = true;
                break;
            default:
                size = 13;
                break;
        }
        int lines = props.MaxLines is int max && max > 0 ? Math.Min(max, 3) : 1;
        TextBlock block = NewText(props.Text ?? "", size, ToneBrush(props.Tone),
            wrap: lines > 1, maxWidth: maxWidth, maxLines: lines,
            alignment: alignRight ? TextAlignment.Right : TextAlignment.Left);
        if (strong) ApplyStrong(block);
        return block;
    }

    private static FrameworkElement? BuildActionVisual(V4LiveItemView item, bool isState, bool isSplit,
        double maxLabelWidth, double fixedWidth, double fixedHeight, double minWidth, double minHeight)
    {
        V4PropsView props = item.Props;
        ControlPreviewButtonTone tone = ControlPreviewStyle.ResolveButtonTone(
            props.Variant, isState || isSplit, item.AuthoritativeChecked);
        Brush? bg;
        Brush? fg;
        Brush? stroke;
        switch (tone)
        {
            case ControlPreviewButtonTone.Accent:
                bg = ThemeBrush("AccentFillColorDefaultBrush");
                stroke = bg;
                fg = ThemeBrush("TextOnAccentFillColorPrimaryBrush");
                break;
            case ControlPreviewButtonTone.Danger:
                bg = ThemeBrush("SystemFillColorCriticalBrush");
                stroke = bg;
                fg = ThemeBrush("TextOnAccentFillColorPrimaryBrush");
                break;
            case ControlPreviewButtonTone.Checked:
                bg = ThemeBrush("SubtleFillColorSecondaryBrush");
                stroke = ThemeBrush("ControlStrokeColorDefaultBrush");
                fg = PrimaryBrush();
                break;
            case ControlPreviewButtonTone.Subtle:
                bg = ThemeBrush("SubtleFillColorSecondaryBrush");
                stroke = ThemeBrush("ControlStrokeColorDefaultBrush");
                fg = PrimaryBrush();
                break;
            default:
                bg = ThemeBrush("ControlFillColorDefaultBrush");
                stroke = ThemeBrush("ControlStrokeColorDefaultBrush");
                fg = PrimaryBrush();
                break;
        }

        var content = NewStack(Orientation.Horizontal);
        content.Spacing = 6;
        content.HorizontalAlignment = HorizontalAlignment.Center;
        content.VerticalAlignment = VerticalAlignment.Center;
        if (!string.IsNullOrEmpty(props.Glyph))
            content.Children.Add(NewIcon(props.Glyph, 16, fg));
        if (!string.IsNullOrEmpty(props.Label))
        {
            TextBlock label = NewText(props.Label, 13, fg, wrap: false, maxWidth: maxLabelWidth, maxLines: 1);
            ApplyStrong(label);
            content.Children.Add(label);
        }

        Border visual = NewBorder();
        SetBackground(visual, bg);
        SetBorderBrush(visual, stroke);
        visual.BorderThickness = new Thickness(1);
        visual.CornerRadius = new CornerRadius(4);
        visual.HorizontalAlignment = HorizontalAlignment.Left;
        visual.VerticalAlignment = VerticalAlignment.Center;
        visual.Opacity = props.EffectiveEnabled ? 1.0 : 0.55;
        if (!double.IsNaN(fixedWidth) && double.IsFinite(fixedWidth) && fixedWidth > 0)
        {
            visual.Width = fixedWidth;
            visual.MinWidth = fixedWidth;
        }
        else
        {
            visual.MinWidth = minWidth;
        }
        if (!double.IsNaN(fixedHeight) && double.IsFinite(fixedHeight) && fixedHeight > 0)
        {
            visual.Height = fixedHeight;
            visual.MinHeight = fixedHeight;
        }
        else
        {
            visual.MinHeight = minHeight;
        }

        if (!isSplit)
        {
            visual.Padding = new Thickness(10, 6, 10, 6);
            visual.Child = content;
            return visual;
        }

        var splitGrid = NewGrid();
        splitGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        splitGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(30) });
        Border mainHost = NewBorder();
        mainHost.Padding = new Thickness(10, 6, 6, 6);
        mainHost.HorizontalAlignment = HorizontalAlignment.Stretch;
        mainHost.VerticalAlignment = VerticalAlignment.Stretch;
        mainHost.Child = content;
        Grid.SetColumn(mainHost, 0);
        splitGrid.Children.Add(mainHost);

        Border divider = NewBorder();
        divider.Width = 1;
        divider.Margin = new Thickness(0, 6, 0, 6);
        divider.HorizontalAlignment = HorizontalAlignment.Left;
        divider.VerticalAlignment = VerticalAlignment.Stretch;
        SetBackground(divider, stroke);
        divider.Opacity = 0.9;
        Grid.SetColumn(divider, 1);
        splitGrid.Children.Add(divider);

        string moreGlyph = string.IsNullOrEmpty(props.MoreGlyph) ? "\uE70D" : props.MoreGlyph;
        FontIcon more = NewIcon(moreGlyph, 12, fg);
        more.HorizontalAlignment = HorizontalAlignment.Center;
        more.VerticalAlignment = VerticalAlignment.Center;
        more.Opacity = props.EffectiveMoreEnabled ? 1.0 : 0.5;
        Grid.SetColumn(more, 1);
        splitGrid.Children.Add(more);
        visual.Child = splitGrid;
        return visual;
    }

    private static FrameworkElement BuildTrailingVisual(V4LiveItemView item)
    {
        V4PropsView props = item.Props;
        ControlPreviewButtonTone tone = ControlPreviewStyle.ResolveTrailingTone(props.Mode, item.AuthoritativeChecked);
        bool toggled = tone == ControlPreviewButtonTone.Accent;
        Brush? bg = toggled
            ? ThemeBrush("AccentFillColorDefaultBrush")
            : ThemeBrush("SubtleFillColorSecondaryBrush");
        Brush? fg = toggled
            ? ThemeBrush("TextOnAccentFillColorPrimaryBrush")
            : PrimaryBrush();
        Border visual = NewBorder();
        SetBackground(visual, bg);
        SetBorderBrush(visual, ThemeBrush("ControlStrokeColorDefaultBrush"));
        visual.BorderThickness = new Thickness(1);
        visual.CornerRadius = new CornerRadius(4);
        visual.Width = 32;
        visual.Height = 32;
        visual.MinWidth = 32;
        visual.MinHeight = 32;
        visual.HorizontalAlignment = HorizontalAlignment.Left;
        visual.VerticalAlignment = VerticalAlignment.Center;
        visual.Opacity = props.EffectiveEnabled ? 1.0 : 0.55;
        string glyph = string.IsNullOrEmpty(props.Glyph) ? "\uE768" : props.Glyph;
        visual.Child = NewIcon(glyph, 16, fg);
        return visual;
    }

    private static Brush? ToneBrush(string? tone)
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
        return ThemeBrush(key) ?? PrimaryBrush();
    }
}
