using Avalonia;
using Avalonia.Controls;

namespace ProxmoxClient.UI.Views.Controls;

/// <summary>안의 것이 제 폭대로 들어가지 않으면 클래스 cramped 를 붙인다 — 스타일이 아이콘을 빼거나 줄을 나눈다.</summary>
public sealed class FitPanel : Decorator
{
    protected override Size MeasureOverride(Size availableSize)
    {
        Classes.Remove("cramped");
        Child!.Measure(Size.Infinity);
        Classes.Set("cramped", Child.DesiredSize.Width > availableSize.Width);
        return base.MeasureOverride(availableSize);
    }
}
