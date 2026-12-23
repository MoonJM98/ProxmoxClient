using ProxmoxClient.UI.Localization;
using ProxmoxClient.UI.Services;
using ProxmoxClient.UI.ViewModels;

namespace UiSnapshot.Checks;

/// <summary>서버 작업 결과 알림 — 어느 화면에서 시작했든, 떠난 뒤라도 성공은 잠깐·실패는 닫을 때까지 알린다.</summary>
public static class TasksChecks
{
    public static async Task RunAsync(CheckContext c)
    {
        var dialogs = AppServices.Dialogs;
        var guest = c.Cluster.Guests.First(g => g.VmId == 100);

        async Task Reboot()
        {
            string upid;
            using (WriteConfirmation.Begin("test", confirmed: true))
                upid = await c.Session.Api.RebootGuestAsync(guest.Node, guest.Kind, guest.VmId);
            await c.Session.Tasks.WaitAsync(upid);
        }

        var run = Reboot();
        c.WaitFor(() => c.Session.Tasks.HasRunning);
        c.Check("시작한 작업 추적", "진행 중 1개 · 게스트 100", $"{c.Session.Tasks.RunningCount}개 · {c.Session.Tasks.RunningFor(100)?.Type}",
            c.Session.Tasks.RunningCount == 1 && c.Session.Tasks.RunningFor(100) is not null);
        await c.Wait(run);
        c.WaitFor(() => dialogs.ToastText is not null);
        c.Shot("task-done");
        c.Check("성공 알림", "번호와 이름이 보이고 남는 알림은 없음", $"{dialogs.ToastText} · 남는 알림 {dialogs.Notices.Count}",
            dialogs.ToastText?.Contains("100 web-01") == true && dialogs.Notices.Count == 0);

        c.Fake("power_fail=100");
        await c.Wait(Reboot());
        c.WaitFor(() => dialogs.Notices.Count > 0);
        c.Pump(3500); // 잠깐 알림이 사라질 시간이 지나도 남아 있어야 한다
        c.Shot("task-failed");
        var notice = dialogs.Notices.FirstOrDefault();
        c.Check("실패 알림", "닫을 때까지 남고 까닭이 보임", $"{notice?.Title} / {notice?.Message}",
            notice is { IsWarning: false } && notice.Title.Contains("100 web-01") && notice.Message.Contains("timeout"));

        if (notice is not null) await c.Wait(notice.RunActionCommand.ExecuteAsync(null));
        c.WaitFor(() => c.Nav.CurrentPage?.DataContext is TaskLogViewModel { IsLoaded: true });
        c.Shot("task-failed-log");
        c.Check(L.T("TaskNotice_OpenLog"), "작업 로그 화면이 열리고 알림은 닫힘",
            $"{c.Nav.CurrentPage?.DataContext?.GetType().Name} · 남는 알림 {dialogs.Notices.Count}",
            c.Nav.CurrentPage?.DataContext is TaskLogViewModel && dialogs.Notices.Count == 0);
        await c.Wait(AppServices.Navigator.PopAsync());
        c.Fake("power_fail=");
    }
}
