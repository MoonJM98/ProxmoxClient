using Avalonia;
using Avalonia.Controls;

namespace ProxmoxClient.UI.Views.Shared;

/// <summary>카드를 폭에 맞는 만큼 나란히 놓는다 — 모자라는 마지막 줄은 남은 카드가 폭을 나눠 채운다.</summary>
public sealed class TilePanel : Panel
{
    public static readonly StyledProperty<double> MinTileWidthProperty = AvaloniaProperty.Register<TilePanel, double>(nameof(MinTileWidth));

    private const double Gap = 10;

    static TilePanel()
    {
        AffectsMeasure<TilePanel>(MinTileWidthProperty);
    }

    public double MinTileWidth
    {
        get => GetValue(MinTileWidthProperty);
        set => SetValue(MinTileWidthProperty, value);
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        var height = 0.0;
        foreach (var row in Rows(availableSize.Width))
        {
            foreach (var tile in row) tile.Measure(new Size(TileWidth(availableSize.Width, row), double.PositiveInfinity));
            height += row.Max(tile => tile.DesiredSize.Height) + Gap;
        }

        return new Size(availableSize.Width, Math.Max(0, height - Gap));
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        var y = 0.0;
        foreach (var row in Rows(finalSize.Width))
        {
            var width = TileWidth(finalSize.Width, row);
            var height = row.Max(tile => tile.DesiredSize.Height);
            for (var i = 0; i < row.Length; i++)
            {
                var x = Math.Round(i * (width + Gap)); // 반 픽셀이 남으면 마지막 카드의 오른쪽 테두리가 잘린다
                row[i].Arrange(new Rect(x, y, Math.Round((i + 1) * (width + Gap)) - Gap - x, height));
            }

            y += height + Gap;
        }

        return finalSize;
    }

    private static double TileWidth(double width, Control[] row)
    {
        return (width - Gap * (row.Length - 1)) / row.Length;
    }

    private IEnumerable<Control[]> Rows(double width)
    {
        return Children.Where(tile => tile.IsVisible)
            .Chunk(Math.Max(1, (int)((width + Gap) / (MinTileWidth + Gap))));
    }
}
