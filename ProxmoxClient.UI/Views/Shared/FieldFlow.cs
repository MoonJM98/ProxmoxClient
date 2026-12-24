using Avalonia;
using Avalonia.Controls;
using ProxmoxClient.UI.Services;

namespace ProxmoxClient.UI.Views.Shared;

/// <summary>입력 칸들 — 좁으면 한 줄에 하나씩 폭을 채우고, 넓으면 제 폭대로 나란히 놓는다.</summary>
public sealed class FieldFlow : WrapPanel
{
    private const double Narrow = 480;

    private bool _isNarrow;

    public FieldFlow()
    {
        ItemSpacing = LineSpacing = 8;
    }

    protected override Size MeasureOverride(Size constraint)
    {
        _isNarrow = constraint.Width < TextScale.Of(Narrow);
        if (!_isNarrow) return base.MeasureOverride(constraint);

        var height = 0.0;
        foreach (var field in Children.Where(field => field.IsVisible))
        {
            field.Measure(constraint.WithHeight(double.PositiveInfinity));
            height += field.DesiredSize.Height + LineSpacing;
        }

        return new Size(constraint.Width, Math.Max(0, height - LineSpacing));
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        if (!_isNarrow) return base.ArrangeOverride(finalSize);

        var y = 0.0;
        foreach (var field in Children.Where(field => field.IsVisible))
        {
            field.Arrange(new Rect(0, y, finalSize.Width, field.DesiredSize.Height));
            y += field.DesiredSize.Height + LineSpacing;
        }

        return finalSize;
    }
}
