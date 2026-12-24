using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;

namespace ProxmoxClient.UI.Views.Controls;

/// <summary>탭·기간 목록 — 늘 하나가 골라져 있다. ListBox 는 고른 것을 Ctrl 과 함께 누르면 선택이 풀려 보일 내용이 없어진다.</summary>
public class TabList : ListBox
{
    protected override Type StyleKeyOverride => typeof(ListBox);

    public override bool UpdateSelectionFromEvent(Control container, RoutedEventArgs e) =>
        container is ListBoxItem { IsSelected: true } ? IsPicking(container, e) : base.UpdateSelectionFromEvent(container, e);

    /// <summary>항목을 고르는 누르기(왼쪽 단추·Enter·Space)인가.</summary>
    protected bool IsPicking(Control container, RoutedEventArgs e) => e switch
    {
        PointerEventArgs pointer => !pointer.Properties.IsRightButtonPressed && ShouldTriggerSelection(container, pointer),
        KeyEventArgs key => ShouldTriggerSelection(container, key),
        _ => false
    };
}
