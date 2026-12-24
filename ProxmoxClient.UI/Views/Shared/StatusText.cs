using Avalonia.Controls;
using Avalonia.Data.Converters;
using Avalonia.Media;
using ProxmoxClient.UI.Services;

namespace ProxmoxClient.UI.Views.Shared;

/// <summary>작업 결과를 알리는 글 — 잘됨·주의·실패를 색으로 나눈다. 진행 중이거나 안내뿐이면 흐린 글자.</summary>
public static class StatusText
{
    /// <summary>XAML 용 — <c>{x:Static s:StatusText.Brush}</c>.</summary>
    public static readonly IValueConverter Brush = new FuncValueConverter<StatusLevel, IBrush?>(BrushOf);

    public static void Show(this TextBlock line, string? text, StatusLevel level = StatusLevel.Neutral)
    {
        line.Foreground = BrushOf(level);
        line.Text = text;
    }

    private static IBrush? BrushOf(StatusLevel level)
    {
        return level == StatusLevel.Neutral ? RowDetailSheet.Brush("BrushDim") : StatusChip.BrushOf(level);
    }
}
