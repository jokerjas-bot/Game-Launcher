using System.Windows;
using System.Windows.Controls;

namespace GameLauncher.App.Controls;

/// <summary>Stellt zwei Bereiche nebeneinander, solange beide genug Platz haben, sonst untereinander.</summary>
public sealed class SplitPanel : Panel
{
    /// <summary>Ab dieser Breite stehen die Bereiche nebeneinander.</summary>
    public double SplitWidth { get; set; } = 660;

    public double Gap { get; set; } = 16;

    /// <summary>Anteil des ersten Bereichs an der Breite.</summary>
    public double FirstShare { get; set; } = 0.6;

    protected override Size MeasureOverride(Size availableSize)
    {
        var width = double.IsInfinity(availableSize.Width) ? SplitWidth : availableSize.Width;
        for (var i = 0; i < InternalChildren.Count; i++)
        {
            InternalChildren[i].Measure(new Size(WidthOf(i, width), double.PositiveInfinity));
        }

        var heights = InternalChildren.Cast<UIElement>().Select(c => c.DesiredSize.Height).DefaultIfEmpty(0).ToList();
        return new Size(width, width >= SplitWidth ? heights.Max() : heights.Sum() + (Gap * (heights.Count - 1)));
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        var isSplit = finalSize.Width >= SplitWidth;
        var position = default(Point);
        for (var i = 0; i < InternalChildren.Count; i++)
        {
            var child = InternalChildren[i];
            var size = new Size(WidthOf(i, finalSize.Width), isSplit ? finalSize.Height : child.DesiredSize.Height);
            child.Arrange(new Rect(position, size));
            position = isSplit ? new Point(position.X + size.Width + Gap, 0) : new Point(0, position.Y + size.Height + Gap);
        }

        return finalSize;
    }

    private double WidthOf(int index, double width)
    {
        if (width < SplitWidth)
        {
            return width;
        }

        var first = Math.Round((width - Gap) * FirstShare);
        return index == 0 ? first : width - Gap - first;
    }
}
