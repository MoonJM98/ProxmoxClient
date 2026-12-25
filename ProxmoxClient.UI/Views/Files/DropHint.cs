using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using ProxmoxClient.UI.Localization;
using ProxmoxClient.UI.Services;

namespace ProxmoxClient.UI.Views.Files;

/// <summary>원격 화면에 끌어다 놓기 — 파일·그림은 올리고 글은 붙여넣는다. 끌어온 동안 화면을 덮어, 놓으면 될 일을 알린다.</summary>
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

    /// <param name="place">올라갈 곳. 지금 받을 수 없으면 null.</param>
    public void Attach(Control screen, Func<string?> place, Func<IReadOnlyList<LocalFile>, Task> upload, Func<string, Task> paste)
    {
        DragDrop.SetAllowDrop(screen, true);
        DragDrop.AddDragOverHandler(screen, (_, e) =>
        {
            var data = e.DataTransfer;
            var isFile = data.Contains(DataFormat.File) || !data.Contains(DataFormat.Text) && data.Contains(DataFormat.Bitmap);
            var to = isFile || data.Contains(DataFormat.Text) ? place() : null;
            e.DragEffects = to is null ? DragDropEffects.None : DragDropEffects.Copy;
            e.Handled = true;
            Show(to is null ? null : isFile ? L.T("Transfer_Drop", to) : L.T("Transfer_DropText"));
        });
        DragDrop.AddDragLeaveHandler(screen, (_, _) => Show(null));
        DragDrop.AddDropHandler(screen, async (_, e) =>
        {
            Accept(screen, e);
            Show(null);
            if (place() is null) return;

            if (e.DataTransfer.TryGetFiles() is { Length: > 0 } items) await upload(await LocalFile.FromAsync(items));
            else if (e.DataTransfer.TryGetText() is { Length: > 0 } text) await paste(text);
            else if (e.DataTransfer.TryGetBitmap() is { } picture) await upload([await LocalFile.FromAsync(picture)]);
        });
    }

    /// <summary>null 이면 감춘다.</summary>
    private void Show(string? text)
    {
        _text.Text = text;
        IsVisible = text is not null;
    }

    /// <summary>
    ///     놓은 것을 받는다 — 원본에는 '복사'라고 답하고(그대로 두면 '이동'도 답해, 원본을 지우는 프로그램이 있다: Windows)
    ///     이어서 묻는 창은 놓은 창에 뜨게 한다.
    /// </summary>
    public static void Accept(Control target, DragEventArgs e)
    {
        e.Handled = true;
        e.DragEffects = DragDropEffects.Copy;
        if (TopLevel.GetTopLevel(target) is Window window) DialogLayer.BringToFront(window);
    }
}
