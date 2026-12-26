using Avalonia;
using Avalonia.Controls;
using ProxmoxClient.Core.Api;
using ProxmoxClient.Core.Models;
using ProxmoxClient.UI.Localization;
using ProxmoxClient.UI.Platform;
using ProxmoxClient.UI.Services;

namespace ProxmoxClient.UI.Views.Guest.Tabs;

/// <summary>목록에서 바로 여는 백업 — PC·태블릿은 작은 창, 휴대폰은 새 화면. 백업이 시작되면 닫힌다(결과는 <see cref="TaskTracker" /> 가 알린다).</summary>
internal static class BackupNow
{
    public static Task ShowAsync(ProxmoxApiClient api, PveResource guest)
    {
        var title = L.T("Shell_BackupNowTitle", $"{guest.VmId} {guest.Name}");
        return PlatformInfo.IsDesktop
            ? AppServices.Dialogs.ShowSheetAsync(new BackupSheet(title, api, guest))
            : AppServices.Navigator.PushViewAsync(title, new BackupTab(api, guest, () => _ = AppServices.Navigator.PopAsync()));
    }

    private sealed class BackupSheet : UserControl, IDismissible
    {
        public BackupSheet(string title, ProxmoxApiClient api, PveResource guest)
        {
            var header = new TextBlock { Text = title, Classes = { "headline" }, Margin = new Thickness(16, 16, 16, 0) };
            DockPanel.SetDock(header, Dock.Top);
            Content = new DockPanel { Children = { header, new BackupTab(api, guest, Dismiss) } };
        }

        public void Dismiss()
        {
            AppServices.Dialogs.CloseSheet(this);
        }
    }
}
