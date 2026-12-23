using System;
using Avalonia;
using Avalonia.Controls;

namespace BRMM_EXPER;

public class ResponsiveGridPanel : Panel
{
    public static readonly StyledProperty<double> MinItemWidthProperty =
        AvaloniaProperty.Register<ResponsiveGridPanel, double>(nameof(MinItemWidth), 600);

    public static readonly StyledProperty<double> MaxItemWidthProperty =
        AvaloniaProperty.Register<ResponsiveGridPanel, double>(nameof(MaxItemWidth), double.PositiveInfinity);

    public static readonly StyledProperty<double> ItemSpacingProperty =
        AvaloniaProperty.Register<ResponsiveGridPanel, double>(nameof(ItemSpacing), 15);

    public static readonly StyledProperty<double> LineSpacingProperty =
        AvaloniaProperty.Register<ResponsiveGridPanel, double>(nameof(LineSpacing), 15);

    static ResponsiveGridPanel()
    {
        AffectsMeasure<ResponsiveGridPanel>(
            MinItemWidthProperty,
            MaxItemWidthProperty,
            ItemSpacingProperty,
            LineSpacingProperty);
    }

    public double MinItemWidth
    {
        get => GetValue(MinItemWidthProperty);
        set => SetValue(MinItemWidthProperty, value);
    }

    public double MaxItemWidth
    {
        get => GetValue(MaxItemWidthProperty);
        set => SetValue(MaxItemWidthProperty, value);
    }

    public double ItemSpacing
    {
        get => GetValue(ItemSpacingProperty);
        set => SetValue(ItemSpacingProperty, value);
    }

    public double LineSpacing
    {
        get => GetValue(LineSpacingProperty);
        set => SetValue(LineSpacingProperty, value);
    }

    private (int Columns, double ItemWidth) ComputeColumns(double availableWidth)
    {
        if (double.IsInfinity(availableWidth) || availableWidth <= 0)
            return (1, MinItemWidth);

        double minW = Math.Max(1, MinItemWidth);
        double gap = Math.Max(0, ItemSpacing);

        int cols = Math.Max(1, (int)Math.Floor((availableWidth + gap) / (minW + gap)));
        double rawWidth = (availableWidth - gap * (cols - 1)) / cols;
        double itemWidth = Math.Min(MaxItemWidth, Math.Max(0, rawWidth));
        return (cols, itemWidth);
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        if (Children.Count == 0)
            return default;

        var (cols, itemWidth) = ComputeColumns(availableSize.Width);
        double gapX = Math.Max(0, ItemSpacing);
        double gapY = Math.Max(0, LineSpacing);
        var childConstraint = new Size(itemWidth, double.PositiveInfinity);

        double totalHeight = 0;
        double rowHeight = 0;
        int col = 0;
        int visibleCount = 0;

        for (int i = 0; i < Children.Count; i++)
        {
            Control child = Children[i];
            if (!child.IsVisible)
                continue;

            child.Measure(childConstraint);
            rowHeight = Math.Max(rowHeight, child.DesiredSize.Height);
            col++;
            visibleCount++;

            if (col >= cols)
            {
                totalHeight += rowHeight + gapY;
                rowHeight = 0;
                col = 0;
            }
        }

        if (col > 0)
            totalHeight += rowHeight;
        else if (visibleCount > 0)
            totalHeight = Math.Max(0, totalHeight - gapY);

        double usedWidth = double.IsInfinity(availableSize.Width)
            ? Math.Min(visibleCount, cols) * itemWidth + Math.Max(0, Math.Min(visibleCount, cols) - 1) * gapX
            : availableSize.Width;

        return new Size(usedWidth, totalHeight);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        if (Children.Count == 0)
            return finalSize;

        var (cols, itemWidth) = ComputeColumns(finalSize.Width);
        double gapX = Math.Max(0, ItemSpacing);
        double gapY = Math.Max(0, LineSpacing);

        double rowTotalWidth = cols * itemWidth + (cols - 1) * gapX;
        double startX = finalSize.Width > rowTotalWidth ? (finalSize.Width - rowTotalWidth) / 2.0 : 0;

        double y = 0;
        int indexInRow = 0;
        double rowHeight = 0;
        int rowStart = 0;

        for (int i = 0; i < Children.Count; i++)
        {
            Control child = Children[i];
            if (!child.IsVisible)
                continue;

            rowHeight = Math.Max(rowHeight, child.DesiredSize.Height);
            indexInRow++;

            if (indexInRow >= cols)
            {
                ArrangeRow(rowStart, i, startX, y, itemWidth, rowHeight, gapX);
                y += rowHeight + gapY;
                rowHeight = 0;
                indexInRow = 0;
                rowStart = i + 1;
            }
        }

        if (indexInRow > 0)
            ArrangeRow(rowStart, Children.Count - 1, startX, y, itemWidth, rowHeight, gapX);

        return finalSize;
    }

    private void ArrangeRow(int from, int to, double startX, double y, double itemWidth, double rowHeight, double gapX)
    {
        int col = 0;
        for (int i = from; i <= to; i++)
        {
            Control child = Children[i];
            if (!child.IsVisible)
                continue;

            double x = startX + col * (itemWidth + gapX);
            child.Arrange(new Rect(x, y, itemWidth, rowHeight));
            col++;
        }
    }
}