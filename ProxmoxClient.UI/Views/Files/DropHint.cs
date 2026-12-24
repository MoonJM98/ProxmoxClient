using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using ProxmoxClient.UI.Services;

namespace ProxmoxClient.UI.Views.Files;

/// <summary>끌어온 동안 원격 화면 위에 덮어, 놓으면 될 일을 알린다.</summary>
internal sealed class DropHint : Border
{
    private readonly TextBlock _text = new()
    {
        Foreground = Brushes.White, FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center,
        HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(24),
        [!TextBlock.FontSizeProperty] = TextScale.Font(16)
    };

    public DropHint()
    {
        Background = new SolidColorBrush(Color.Parse("#C0101010"));
        BorderThickness = new Thickness(2);
        Bind(BorderBrushProperty, this.GetResourceObservable("BrushAccent"));
        IsHitTestVisible = IsVisible = false;
        Child = _text;
    }

    /// <summary>null 이면 감춘다.</summary>
    public void Show(string? text)
    {
        _text.Text = text;
        IsVisible = text is not null;
    }
}
