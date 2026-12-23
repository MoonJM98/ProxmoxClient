using Avalonia.Controls;

namespace ProxmoxClient.UI.Views.Main;

/// <summary>고른 게스트의 상세.</summary>
public partial class GuestDetailPane : UserControl
{
    public GuestDetailPane()
    {
        InitializeComponent();
        // 메뉴를 열 때마다 VM 설정을 읽어 RDP·SPICE 항목을 정한다
        if (ConsoleSplit.Flyout is { } menu)
            menu.Opened += (_, _) => _ = (DataContext as MainViewModel)?.RefreshConsoleKindsAsync();
    }
}
