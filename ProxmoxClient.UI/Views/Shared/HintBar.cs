using Avalonia;
using Avalonia.Controls;

namespace ProxmoxClient.UI.Views.Shared;

/// <summary>단추 줄과 그 옆의 설명 — 남은 폭이 좁아 설명이 여러 줄로 길어지면 단추 아래로 내린다.</summary>
internal sealed class HintBar : Panel
{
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
        _hint.Measure(availableSize);
        var below = height + _hint.DesiredSize.Height;
        _hint.Measure(availableSize.WithWidth(Math.Max(0, availableSize.Width - width)));
        var beside = Math.Max(height, _hint.DesiredSize.Height);
        _isBelow = below < beside;
        if (_isBelow) _hint.Measure(availableSize);
        return new Size(_isBelow ? Math.Max(width, _hint.DesiredSize.Width) : width + _hint.DesiredSize.Width, Math.Min(below, beside));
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
