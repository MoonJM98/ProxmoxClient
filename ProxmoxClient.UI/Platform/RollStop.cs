using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Input.GestureRecognizers;
using Avalonia.Interactivity;

namespace ProxmoxClient.UI.Platform;

/// <summary>손가락으로 휙 민 목록이 굴러가는 동안.</summary>
internal static class RollStop
{
    private static readonly HashSet<InputElement> Rolling = [];

    public static void Install()
    {
        InputElement.ScrollGestureInertiaStartingEvent.AddClassHandler<InputElement>((list, e) =>
        {
            if (e.Source == list) Rolling.Add(list);
        }, handledEventsToo: true);
        InputElement.ScrollGestureEndedEvent.AddClassHandler<InputElement>((list, e) =>
        {
            if (e.Source == list) Rolling.Remove(list);
        }, handledEventsToo: true);

        // 멈추려고 댄 손가락은 누른 것이 아니다 — 목록이 그 손가락을 맡아 줄이 열리거나 메뉴가 뜨지 않게 한다
        InputElement.PointerPressedEvent.AddClassHandler<InputElement>((list, e) =>
        {
            if (e.Pointer.Type == PointerType.Mouse || !Rolling.Contains(list)) return;

            e.Handled = true;
            e.Pointer.Capture(list); // 그대로 움직이면 이어서 민다
        }, RoutingStrategies.Tunnel);

        // 표는 두 쪽으로 구를 수 있어, 곧게 밀면 옆으로는 느리다고 바로 멈춘다 — 민 쪽만 본다
        InputElement.ScrollGestureInertiaStartingEvent.AddClassHandler<DataGridRowsPresenter>((table, e) =>
        {
            var sideways = Math.Abs(e.Inertia.X) > Math.Abs(e.Inertia.Y);
            Allow(table, sideways, !sideways);
        }, handledEventsToo: true);
        InputElement.ScrollGestureEndedEvent.AddClassHandler<DataGridRowsPresenter>((table, _) => Allow(table, true, true), handledEventsToo: true);
    }

    private static void Allow(DataGridRowsPresenter table, bool sideways, bool upDown)
    {
        var scroll = table.GestureRecognizers.OfType<ScrollGestureRecognizer>().First();
        (scroll.CanHorizontallyScroll, scroll.CanVerticallyScroll) = (sideways, upDown);
    }
}
