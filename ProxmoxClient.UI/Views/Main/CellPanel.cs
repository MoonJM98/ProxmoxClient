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
        return base.MeasureOverride(availableSize);
    }
}
