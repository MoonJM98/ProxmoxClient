using System.Net.Http;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using ProxmoxClient.Core.Api;
using ProxmoxClient.Core.Models;
using ProxmoxClient.UI.Localization;
using ProxmoxClient.UI.Platform;
using ProxmoxClient.UI.Views.Shared;
using static ProxmoxClient.Presentation.Shared.FormHelpers;

namespace ProxmoxClient.UI.Views.Guest.Tabs;

/// <summary>게스트 백업 화면 — 맨 위에 마지막 백업(없거나 오래됐으면 알림), 아래에 백업 목록과 지금 백업.</summary>
public sealed class BackupView : UserControl
{
    private readonly ProxmoxApiClient _api;
    private readonly PveResource _guest;
    private readonly TextBlock _last = new() { FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap };
    private readonly NoticeBar _notice = new() { Margin = new Thickness(0, 8, 0, 0) };
    private readonly TableTab _list;

    public BackupView(ProxmoxApiClient api, PveResource guest, bool canRestore)
    {
        _api = api;
        _guest = guest;
        _list = BackupList.Create(api, guest, canRestore, backups => _ = ShowAsync(backups));

        var side = PlatformInfo.IsDesktop ? 20 : 12;
        var top = new StackPanel { Classes = { "body" }, Margin = new Thickness(side, 16, side, 0), Children = { _last, _notice } };
        DockPanel.SetDock(top, Dock.Top);
        Content = new DockPanel
        {
            Children =
            {
                top,
                new SubTabsView([("BackupList_Tab", () => _list), ("BackupList_Now", () => new BackupTab(api, guest))])
            }
        };
    }

    /// <summary>백업이 끝나면 목록과 마지막 백업을 다시 읽는다.</summary>
    public void OnTaskChanged(PveTask task)
    {
        if (!task.IsRunning) _ = _list.ReloadAsync();
    }

    private async Task ShowAsync(GuestBackups backups)
    {
        _last.Text = Loc.T("Guest2_LastBackup", backups.LastText);
        var lines = new List<string>();
        if (backups.Unread.Count > 0) lines.Add(Loc.T("Guest2_BackupUnread", string.Join(", ", backups.Unread)));
        else if (backups.Last is null) lines.Add(Loc.T("Guest2_BackupMissing"));
        if (backups is { Age: { } days, IsStale: true }) lines.Add(Loc.T("Guest2_BackupStale", days));
        if (backups.IsStale && !await IsScheduledAsync()) lines.Add(Loc.T("Guest2_BackupNotScheduled"));
        _notice.Text = string.Join("\n", lines);
    }

    /// <summary>예약 백업에 들어 있는지 — 볼 권한이 없으면 들어 있는 것으로 보고 알리지 않는다.</summary>
    private async Task<bool> IsScheduledAsync()
    {
        try
        {
            return (await _api.Jobs.NotBackedUpAsync()).All(row => Value(row, "vmid") != _guest.VmId.ToString());
        }
        catch (Exception ex) when (ex is ProxmoxApiException or HttpRequestException or TaskCanceledException)
        {
            return true;
        }
    }
}
