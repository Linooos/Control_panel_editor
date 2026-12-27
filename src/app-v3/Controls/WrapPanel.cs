using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Foundation;

namespace WinControlBar.App.Controls;

/// <summary>
/// Minimal horizontal wrap panel: children are laid out left-to-right and a
/// child moves to the next row when it would overflow the available width.
/// With enough room the result is identical to a horizontal StackPanel.
/// </summary>
public sealed class WrapPanel : Panel
{
    public static readonly DependencyProperty HorizontalSpacingProperty =
        DependencyProperty.Register(nameof(HorizontalSpacing), typeof(double), typeof(WrapPanel),
            new PropertyMetadata(0.0, OnSpacingChanged));

    public static readonly DependencyProperty VerticalSpacingProperty =
        DependencyProperty.Register(nameof(VerticalSpacing), typeof(double), typeof(WrapPanel),
            new PropertyMetadata(0.0, OnSpacingChanged));

    public double HorizontalSpacing
    {
        get => (double)GetValue(HorizontalSpacingProperty);
        set => SetValue(HorizontalSpacingProperty, value);
    }

    public double VerticalSpacing
    {
        get => (double)GetValue(VerticalSpacingProperty);
        set => SetValue(VerticalSpacingProperty, value);
    }

    private static void OnSpacingChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is WrapPanel panel) panel.InvalidateMeasure();
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        double maxWidth = 0, totalHeight = 0, lineWidth = 0, lineHeight = 0;
        bool lineHasItems = false;
        double hGap = Math.Max(0, HorizontalSpacing);
        double vGap = Math.Max(0, VerticalSpacing);

        foreach (UIElement child in Children)
        {
            if (child.Visibility == Visibility.Collapsed)
            {
                child.Measure(new Size(0, 0));
                continue;
            }

            child.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            Size desired = child.DesiredSize;

            if (lineHasItems && lineWidth + hGap + desired.Width > availableSize.Width)
            {
                maxWidth = Math.Max(maxWidth, lineWidth);
                totalHeight += lineHeight + vGap;
                lineWidth = desired.Width;
                lineHeight = desired.Height;
            }
            else
            {
                lineWidth = lineHasItems ? lineWidth + hGap + desired.Width : desired.Width;
                lineHeight = Math.Max(lineHeight, desired.Height);
                lineHasItems = true;
            }
        }

        if (lineHasItems)
        {
            maxWidth = Math.Max(maxWidth, lineWidth);
            totalHeight += lineHeight;
        }

        return new Size(maxWidth, totalHeight);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        double x = 0, y = 0, lineHeight = 0;
        bool lineHasItems = false;
        double hGap = Math.Max(0, HorizontalSpacing);
        double vGap = Math.Max(0, VerticalSpacing);

        foreach (UIElement child in Children)
        {
            if (child.Visibility == Visibility.Collapsed) continue;

            Size desired = child.DesiredSize;
            if (lineHasItems && x + hGap + desired.Width > finalSize.Width)
            {
                x = 0;
                y += lineHeight + vGap;
                lineHeight = 0;
                lineHasItems = false;
            }

            if (lineHasItems) x += hGap;
            child.Arrange(new Rect(x, y, desired.Width, desired.Height));
            x += desired.Width;
            lineHeight = Math.Max(lineHeight, desired.Height);
            lineHasItems = true;
        }

        return finalSize;
    }
}
