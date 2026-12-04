using System.Windows;
using System.Windows.Controls;

namespace GameLauncher.App.Controls;

/// <summary>Raster aus Cover-Kacheln (2:3), das die verfügbare Breite immer ohne Restlücke füllt.</summary>
public sealed class TilePanel : Panel
{
    /// <summary>Seitenverhältnis der Cover, Höhe zu Breite.</summary>
    private const double CoverRatio = 1.5;

    public double MinTileWidth { get; set; } = 168;

    public double Gap { get; set; } = 20;

    /// <summary>Platz für Titel und Zusatzzeile unter dem Cover.</summary>
    public double CaptionHeight { get; set; } = 56;

    protected override Size MeasureOverride(Size availableSize)
    {
        var width = double.IsInfinity(availableSize.Width) ? MinTileWidth * 5 : availableSize.Width;
        var (columns, tile) = Layout(width);
        foreach (UIElement child in InternalChildren)
        {
            child.Measure(tile);
        }

        var rows = (InternalChildren.Count + columns - 1) / columns;
        return new Size(width, Math.Max(0, (rows * (tile.Height + Gap)) - Gap));
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        var (columns, tile) = Layout(finalSize.Width);
        for (var i = 0; i < InternalChildren.Count; i++)
        {
            var position = new Point((i % columns) * (tile.Width + Gap), (i / columns) * (tile.Height + Gap));
            InternalChildren[i].Arrange(new Rect(position, tile));
        }

        return finalSize;
    }

    private (int Columns, Size Tile) Layout(double width)
    {
        var columns = Math.Max(1, (int)((width + Gap) / (MinTileWidth + Gap)));
        var tileWidth = Math.Max(1, Math.Floor((width - (Gap * (columns - 1))) / columns));
        return (columns, new Size(tileWidth, Math.Round(tileWidth * CoverRatio) + CaptionHeight));
    }
}
