using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using ProxmoxClient.UI.Services;

namespace ProxmoxClient.UI.Views.Controls;

/// <summary>
///     제목과 단추는 두고 <see cref="Middle" /> 만 미는 화면을 감싼다 — 눕힌 휴대폰에 키보드가 뜨면 제목과 단추만으로 꽉 차
///     적는 칸이 보이지 않는다. 칸 하나도 들어가지 않는 동안은 통째로 민다.
/// </summary>
public sealed class LowScreenScroll : ScrollViewer
{
    /// <summary>칸 이름과 입력 칸 하나.</summary>
    private const double OneField = 64;

    private bool _whole;

    public required ScrollViewer Middle { get; init; }

    /// <summary>통째로 밀지 않을 때 <see cref="Middle" /> 의 최대 높이 — 글자와 함께 커진다.</summary>
    public double MiddleMaxHeight { get; init; } = double.PositiveInfinity;

    protected override Type StyleKeyOverride => typeof(ScrollViewer);

    protected override Size MeasureOverride(Size availableSize)
    {
        Apply();
        var size = base.MeasureOverride(availableSize);
        var others = ((Control)Content!).DesiredSize.Height - Middle.DesiredSize.Height;
        var whole = availableSize.Height - others < TextScale.Of(OneField);
        if (whole == _whole) return size;

        _whole = whole;
        Apply();
        return base.MeasureOverride(availableSize);
    }

    private void Apply()
    {
        VerticalScrollBarVisibility = _whole ? ScrollBarVisibility.Auto : ScrollBarVisibility.Disabled;
        Middle.VerticalScrollBarVisibility = _whole ? ScrollBarVisibility.Disabled : ScrollBarVisibility.Auto;
        Middle.MaxHeight = _whole ? double.PositiveInfinity : TextScale.Of(MiddleMaxHeight);
    }
}
