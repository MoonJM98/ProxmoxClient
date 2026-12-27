using System.Windows.Input;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using ProxmoxClient.UI.ViewModels;

namespace ProxmoxClient.UI.Views.Controls;

/// <summary>목록의 줄(Button.row)을 길게 누르면 그 줄의 항목으로 명령을 부른다. 마우스 오른쪽 단추도 같다.</summary>
public static class RowMenu
{
    public static readonly AttachedProperty<ICommand?> CommandProperty =
        AvaloniaProperty.RegisterAttached<ItemsControl, ICommand?>("Command", typeof(RowMenu));

    static RowMenu()
    {
        CommandProperty.Changed.AddClassHandler<ItemsControl>((list, e) =>
        {
            if (e.OldValue is null && e.NewValue is not null) Attach(list);
        });
    }

    public static ICommand? GetCommand(ItemsControl list) => list.GetValue(CommandProperty);

    public static void SetCommand(ItemsControl list, ICommand? value) => list.SetValue(CommandProperty, value);

    private static void Attach(ItemsControl list)
    {
        var held = false;
        list.AddHandler(InputElement.PointerPressedEvent, (_, _) => held = false, RoutingStrategies.Tunnel);
        list.AddHandler(Control.ContextRequestedEvent, (_, e) =>
        {
            var row = (e.Source as Visual)?.GetSelfAndVisualAncestors().OfType<Button>().FirstOrDefault(b => b.Classes.Contains("row"));
            if (row is null or { DataContext: GuestGroup }) return; // 묶음의 제목 줄에는 메뉴가 없다

            held = true;
            e.Handled = true;
            GetCommand(list)?.Execute(row.DataContext);
        });
        // 길게 누른 손가락을 떼면 줄 단추가 눌린 것으로 친다 — 메뉴 뒤에서 상세 화면까지 열리지 않게 막는다
        list.AddHandler(Button.ClickEvent, (_, e) =>
        {
            e.Handled |= held;
            held = false;
        });
    }
}
