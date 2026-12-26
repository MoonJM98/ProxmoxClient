using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;

namespace ProxmoxClient.UI.Platform;

/// <summary>
///     닫혀 있는 고르기 칸·날짜 칸 위에서 굴린 휠은 바깥을 스크롤한다. Avalonia 는 칸의 값을 바꿔서, 화면을 내리다가 고른 것이 말없이 바뀌었다.
/// </summary>
internal static class PickerWheel
{
    public static void Install()
    {
        PassBy<ComboBox>(box => box.IsDropDownOpen);
        PassBy<CalendarDatePicker>(box => box.IsDropDownOpen);
    }

    private static void PassBy<T>(Func<T, bool> isOpen) where T : Control
    {
        // 칸이 보는 동안에만 처리된 것으로 해 두고, 바깥으로 나갈 때 푼다
        InputElement.PointerWheelChangedEvent.AddClassHandler<T>((box, e) => e.Handled |= !isOpen(box), RoutingStrategies.Tunnel);
        InputElement.PointerWheelChangedEvent.AddClassHandler<T>((box, e) => e.Handled &= isOpen(box), handledEventsToo: true);
    }
}
