using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;

namespace ProxmoxClient.UI.Views.Main;

/// <summary>
///     표의 칸에 아이콘과 글을 나란히 놓는다. 열의 폭이 소수점만 달라진 채 글이 바뀌면 Avalonia 는 다시 재기만 하고 다시 놓지 않아
///     새 글이 앞 글의 폭으로 잘린다 — 잴 때마다 다시 놓는다.
/// </summary>
public sealed class CellPanel : StackPanel
{
    public CellPanel()
    {
        Orientation = Orientation.Horizontal;
        VerticalAlignment = VerticalAlignment.Center;
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        InvalidateArrange();
        if (Children is [TextBlock name, Border chip, ..]) FitName(name, chip, availableSize.Width);
        return base.MeasureOverride(availableSize);
    }

    /// <summary>긴 이름은 줄여 적는다 — 뒤의 표시가 반쯤 잘리지 않게.</summary>
    private void FitName(TextBlock name, Border chip, double width)
    {
        chip.Measure(Size.Infinity);
        var rest = chip.IsVisible ? chip.DesiredSize.Width + Spacing : 0;
        name.MaxWidth = Math.Max(0, width - rest);
    }
}
