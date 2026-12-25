using Avalonia;
using Avalonia.Controls;

namespace ProxmoxClient.UI.Views.Controls;

/// <summary>줄을 바꾸는 줄 — 좁은 창에서 글자를 키우면 폭을 정해 둔 칸 하나가 창보다 넓다. 그때는 줄 폭까지만 넓힌다.</summary>
public sealed class FitWrapPanel : WrapPanel
{
    protected override Size MeasureOverride(Size constraint)
    {
        foreach (var child in Children) child.MaxWidth = Math.Max(0, constraint.Width - child.Margin.Left - child.Margin.Right);
        return base.MeasureOverride(constraint);
    }
}
