using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;

namespace ProxmoxClient.UI.Platform;

/// <summary>
///     당겨서 새로 고침이 손가락을 너무 일찍 붙들지 않게 한다. Avalonia 는 1px 만 내려가도 붙드는데, 그 뒤로는 움직임이
///     길게 누르기에 전해지지 않아 당기는 도중에 메뉴가 떴다.
/// </summary>
internal static class PullSlop
{
    /// <summary>이만큼 움직여야 끌기로 본다(Android 와 같다). 길게 누르기가 풀리는 거리(4)보다 커야 한다.</summary>
    private const double Distance = 8;

    private static readonly Dictionary<IPointer, Point> Pressed = [];

    public static void Install()
    {
        InputElement.PointerPressedEvent.AddClassHandler<RefreshContainer>((_, e) =>
        {
            // 스크롤 막대처럼 안쪽에서 이미 끌기를 맡았으면 건드리지 않는다
            if (e.Pointer is Pointer { Type: not PointerType.Mouse, IsGestureRecognitionSkipped: false }) Pressed[e.Pointer] = e.GetPosition(null);
        }, handledEventsToo: true);
        InputElement.PointerMovedEvent.AddClassHandler<RefreshContainer>((_, e) => Move(e), RoutingStrategies.Tunnel, handledEventsToo: true);
        InputElement.PointerCaptureLostEvent.AddClassHandler<RefreshContainer>((_, e) => Pressed.Remove(e.Pointer));

        // 내려간 목록의 줄 사이(빈 곳)를 누르면 Avalonia 는 맨 위가 아니라고 적어 두고 다음에 빈 곳을 누를 때까지 고치지 않아, 맨 위로 와서
        // 줄을 당겨도 새로 고치지 않는다. 줄을 누를 때처럼 처리된 것으로 해 적지 않게 한다
        InputElement.PointerPressedEvent.AddClassHandler<ScrollContentPresenter>((inside, e) =>
            e.Handled |= e.Pointer.Type != PointerType.Mouse && inside.FindAncestorOfType<RefreshContainer>() is not null);
    }

    private static void Move(PointerEventArgs e)
    {
        if (e.Pointer is not Pointer finger || !Pressed.TryGetValue(finger, out var from)) return;

        var moved = e.GetPosition(null) - from;
        finger.IsGestureRecognitionSkipped = Math.Abs(moved.X) < Distance && Math.Abs(moved.Y) < Distance;
        if (finger.IsGestureRecognitionSkipped) return;

        Pressed.Remove(finger);
        e.Handled = true; // 눕힌 화면의 검색 칸이 먼저 붙들지 않게 — 당기기는 처리된 움직임도 받는다
    }
}
