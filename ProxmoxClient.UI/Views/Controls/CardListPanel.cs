using Avalonia;
using Avalonia.Controls;

namespace ProxmoxClient.UI.Views.Controls;

/// <summary>
///     카드 목록의 판 — 화면이 밀려 들어오기 시작할 때처럼 보이는 곳이 없으면 다시 재지 않는다. 재면 만들어 둔 줄을 버리고
///     높이가 다른 줄의 자리를 어림해 다시 놓아, 돌아온 목록에서 보던 줄이 밀려 있다.
/// </summary>
public sealed class CardListPanel : VirtualizingStackPanel
{
    private bool _outOfView;

    public CardListPanel()
    {
        EffectiveViewportChanged += (_, e) =>
        {
            var outOfView = e.EffectiveViewport.Height == 0;
            if (_outOfView && !outOfView) InvalidateMeasure();
            _outOfView = outOfView;
        };
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        // 줄이 없어 높이가 0 인 판도 보이는 곳이 없다 — 그때는 재야 줄이 생긴다
        return _outOfView && DesiredSize.Height > 0 ? DesiredSize : base.MeasureOverride(availableSize);
    }
}
