using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using ProxmoxClient.Core.Models;
using ProxmoxClient.UI.Localization;
using ProxmoxClient.UI.Services;
using ProxmoxClient.UI.Views.Guest.Tabs;
using ProxmoxClient.UI.Views.Shared;

namespace ProxmoxClient.UI.Views.Guest.Hardware;

/// <summary>하드웨어의 하위 탭 — [전체 장치]와 [간편 설정]. 마지막에 고른 탭은 앱이 켜져 있는 동안 다른 게스트에서도 먼저 연다.</summary>
public sealed class HardwareSubTabs : DockPanel, IUnsavedChanges
{
    private static int _last;

    private readonly Control?[] _views = new Control?[2];
    private readonly ContentControl _body = new();
    private readonly ListBox _bar = new()
    {
        Classes = { "SubTabs", "body" }, Margin = new Thickness(PageMargin.Side, 10, PageMargin.Side, 4), BorderThickness = new Thickness(0, 0, 0, 1),
        BorderBrush = HardwareInput.Brush("BrushBorder"), ItemsPanel = new FuncTemplate<Panel?>(() => new WrapPanel())
    };

    public HardwareSubTabs(ServerSession session, PveResource guest)
    {
        ScrollViewer.SetHorizontalScrollBarVisibility(_bar, Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled);
        _bar.Items.Add(new ListBoxItem { Content = L.T("GuestHardware_All") });
        _bar.Items.Add(new ListBoxItem { Content = L.T("GuestHardware_Quick") });
        _bar.SelectionChanged += (_, _) =>
        {
            _last = _bar.SelectedIndex;
            _body.Content = _views[_last] ??= _last == 0 ? new HardwareView(session, guest) : new HardwareTab(session, guest);
        };
        SetDock(_bar, Dock.Top);
        Children.Add(_bar);
        Children.Add(_body);
        _bar.SelectedIndex = _last;
    }

    public bool HasUnsavedChanges => UnsavedChanges.Any(_views);

    public void DiscardChanges() => UnsavedChanges.Discard(_views);
}
