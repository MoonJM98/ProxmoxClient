using Avalonia;
using Avalonia.Controls;
using ProxmoxClient.UI.Services;

namespace ProxmoxClient.UI.Views.Shared;

/// <summary>단추 줄과 그 옆의 설명 — 한 줄로 들어가지 않고 남은 폭도 좁으면 단추 아래로 내린다.</summary>
internal sealed class HintBar : Panel
{
    private const double MinHintWidth = 130; // 이보다 좁으면 낱말마다 줄이 바뀐다

    private readonly Control _buttons;
    private readonly TextBlock _hint;
    private bool _isBelow;

    public HintBar(Control buttons, TextBlock hint)
    {
        _buttons = buttons;
        _hint = hint;
        Children.AddRange([buttons, hint]);
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        _buttons.Measure(availableSize);
        var (width, height) = (_buttons.DesiredSize.Width, _buttons.DesiredSize.Height);
        _hint.Measure(Size.Infinity);
        var oneLine = _hint.DesiredSize.Width;
        _hint.Measure(availableSize);
        var below = _hint.DesiredSize;
        var room = Math.Max(0, availableSize.Width - width);
        _hint.Measure(availableSize.WithWidth(room));
        var beside = _hint.DesiredSize;
        _isBelow = oneLine > room && (room < TextScale.Of(MinHintWidth) || height + below.Height < beside.Height);
        if (!_isBelow) return new Size(width + beside.Width, Math.Max(height, beside.Height));

        _hint.Measure(availableSize);
        return new Size(Math.Max(width, below.Width), height + below.Height);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        var (width, height) = (_buttons.DesiredSize.Width, _buttons.DesiredSize.Height);
        _buttons.Arrange(new Rect(0, 0, width, _isBelow ? height : finalSize.Height));
        _hint.Arrange(_isBelow
            ? new Rect(-_hint.Margin.Left, height, finalSize.Width, _hint.DesiredSize.Height) // 단추 줄과 왼쪽을 맞춘다
            : new Rect(width, 0, Math.Max(0, finalSize.Width - width), finalSize.Height));
        return finalSize;
    }
}
