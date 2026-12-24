using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;
using ProxmoxClient.UI.Platform;

namespace ProxmoxClient.UI.Views.Controls;

/// <summary>눕힌 휴대폰 — 위쪽 단추와 안내만으로 화면이 차서 목록이 보이지 않으므로, 그것을 목록 안으로 옮겨 함께 민다.</summary>
public static class LowScreen
{
    private const double Height = 480;

    /// <summary>카드 목록(ListBox.cards)의 맨 위에서 함께 밀리는 것.</summary>
    public static readonly AttachedProperty<Control?> HeaderProperty =
        AvaloniaProperty.RegisterAttached<ListBox, Control?>("Header", typeof(LowScreen));

    public static Control? GetHeader(ListBox list) => list.GetValue(HeaderProperty);

    public static void SetHeader(ListBox list, Control? value) => list.SetValue(HeaderProperty, value);

    /// <summary>
    ///     눕히거나 세울 때 <paramref name="lay" /> 를 부른다(처음 모양은 세운 것). 세운 화면에 키보드가 올라와 낮아진 때는 부르지 않는다 —
    ///     옮기면 적던 칸이 초점을 잃는다.
    /// </summary>
    public static void Watch(Control control, Action<bool> lay)
    {
        TopLevel? top = null;
        var low = false;
        control.AttachedToVisualTree += (_, _) =>
        {
            top = TopLevel.GetTopLevel(control)!;
            top.SizeChanged += OnSizeChanged;
            Update();
        };
        control.DetachedFromVisualTree += (_, _) => top!.SizeChanged -= OnSizeChanged;

        void OnSizeChanged(object? sender, SizeChangedEventArgs e) => Update();

        void Update()
        {
            var size = top!.ClientSize;
            var now = !PlatformInfo.IsDesktop && size.Height < Height && size.Width > size.Height;
            if (now == low) return;

            low = now;
            var typing = top.FocusManager?.GetFocusedElement() as TextBox;
            var caret = typing?.CaretIndex ?? 0;
            lay(low);
            if (typing is not { IsFocused: false }) return;

            // 옮기는 동안 초점을 잃는다 — 다시 놓인 뒤 적던 자리로 돌려준다
            Dispatcher.UIThread.Post(() =>
            {
                typing.Focus();
                typing.CaretIndex = caret;
            }, DispatcherPriority.Loaded);
        }
    }
}
