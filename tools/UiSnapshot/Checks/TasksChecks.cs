using Avalonia;
using Avalonia.Controls;
using Avalonia.VisualTree;
using ProxmoxClient.Presentation.Shared;
using ProxmoxClient.UI.Localization;
using ProxmoxClient.UI.Services;
using ProxmoxClient.UI.ViewModels;
using ProxmoxClient.UI.Views.Guest;
using ProxmoxClient.UI.Views.Settings;
using ProxmoxClient.UI.Views.Shared;
using static UiSnapshot.Checks.Screen;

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
        if (c.Desktop) await UncoveredAsync(c);

        if (notice is not null) await c.Wait(notice.RunActionCommand.ExecuteAsync(null));
        c.WaitFor(() => c.Nav.CurrentPage?.DataContext is TaskLogViewModel { IsLoaded: true });
        c.Shot("task-failed-log");
        c.Check(L.T("TaskNotice_OpenLog"), "작업 로그 화면이 열리고 알림은 닫힘",
            $"{c.Nav.CurrentPage?.DataContext?.GetType().Name} · 남는 알림 {dialogs.Notices.Count}",
            c.Nav.CurrentPage?.DataContext is TaskLogViewModel && dialogs.Notices.Count == 0);
        await c.Wait(AppServices.Navigator.PopAsync());
        c.Fake("power_fail=");
        await FollowingAsync(c);
    }

    /// <summary>닫을 때까지 남는 알림이 화면 아래에 붙은 단추를 덮지 않는다(내용은 덮어도 밀어서 볼 수 있다).</summary>
    private static async Task UncoveredAsync(CheckContext c)
    {
        var (home, width, height) = (c.Nav.CurrentPage!, c.Window.Width, c.Window.Height);
        var host = c.Window.GetVisualDescendants().OfType<ItemsControl>().Single(x => x.Name == "NoticeHost");
        var covered = new List<string>();
        foreach (var (wide, high, percent) in new[] { (width, height, 100), (height, width, 100), (width, height, 150) })
        {
            (c.Window.Width, c.Window.Height, TextScale.UserPercent) = (wide, high, percent);
            foreach (var (name, open) in new (string, Func<Task>)[]
                     {
                         ("작업 기록", () => OpenDatacenterAsync(c, "GuestTab_Tasks")),
                         ("복제", () => c.Wait(AppServices.Navigator.PushViewAsync("복제", new CloneWindow(c.Session.Api, Guest(c, 100))))),
                         ("지금 백업", async () => { await OpenAsync(c, 100, "backup"); Click(c, "BackupList_Now"); }),
                         ("설정", () => c.Wait(AppServices.Navigator.PushViewAsync("설정", new AppSettingsPage(c.Session.Settings))))
                     })
            {
                await open();
                c.Pump(600);
                var at = Area(host);
                covered.AddRange(Visible<Button>(c).Where(b => b.FindAncestorOfType<ScrollViewer>() is null && b.FindAncestorOfType<DataGrid>() is null && Area(b).Intersects(at))
                    .Select(b => $"{name} '{LabelOf(b)}' {wide:0}x{high:0} {percent}% {Area(b).Intersect(at).Height:0}px"));
                c.Shot($"notice-{name}-{wide:0}-{percent}");
                await HomeAsync(c, home);
            }
        }

        (c.Window.Width, c.Window.Height, TextScale.UserPercent) = (width, height, 100);
        c.Pump(500);
        c.Check("남는 알림의 자리", "아래쪽 단추를 덮지 않음", $"덮은 단추 [{string.Join(" / ", covered)}]", covered.Count == 0);

        Rect Area(Control control) => new(control.TranslatePoint(default, c.Window)!.Value, control.Bounds.Size);
    }

    /// <summary>표는 제가 시작한 작업만 따라간다 — 그 사이 다른 화면에서 시작한 작업과 섞이지 않는다. 입력 창에서 시작해도 같다.</summary>
    private static async Task FollowingAsync(CheckContext c)
    {
        var (dialogs, api) = (AppServices.Dialogs, c.Session.Api);
        var table = new TableTab(
            () => Task.FromResult<IReadOnlyList<IReadOnlyDictionary<string, string>>>([new Dictionary<string, string> { ["name"] = "a" }]),
            [new TableColumn { Key = "name", HeaderKey = "Table_Name" }], "",
            [
                new TableAction
                {
                    LabelKey = "GuestPower_Reboot", IconKey = "IconPlay",
                    Run = async (_, _) => await FormHelpers.RunTaskAsync(api, Reboot(100), "NodeDisks_Created")
                },
                new TableAction
                {
                    LabelKey = "Action_Edit", IconKey = "IconPencil",
                    Run = (_, owner) => ActionHelpers.SubmitTaskAsync(api, owner, "재부팅", [new FormField { Key = "note", LabelKey = "Table_Comment" }],
                        _ => Reboot(100), "NodeDisks_Created")
                }
            ]);
        await c.Wait(AppServices.Navigator.PushViewAsync("표", table));
        c.Pump(400);
        foreach (var key in new[] { "GuestPower_Reboot", "Action_Edit" })
        {
            c.Fake("power_ms=4000");
            Click(c, key);
            if (dialogs.IsSheetOpen) Click(c, "Common_Ok");
            Confirm(c);
            c.WaitFor(() => Status().Text?.StartsWith(L.T("TaskType_qmreboot")) == true);

            // 다른 화면이 시작한 작업이 먼저, 실패로 끝난다
            c.Fake("power_ms=300");
            c.Fake("power_fail=101");
            using (WriteConfirmation.Begin("test", confirmed: true)) await c.Wait(Reboot(101));
            c.WaitFor(() => dialogs.Notices.Count > 0);
            c.Pump(200);
            c.Shot("following-" + key);
            var doing = Status().Text;
            foreach (var notice in dialogs.Notices.ToList()) notice.Close();
            c.WaitFor(() => Status().Text == L.T("NodeDisks_Created"));
            var (done, good) = (Status().Text, Status().Foreground == StatusChip.BrushOf(StatusLevel.Good));
            Click(c, "TaskNotice_OpenLog");
            c.WaitFor(() => c.Nav.CurrentPage?.DataContext is TaskLogViewModel);
            var log = (c.Nav.CurrentPage?.DataContext as TaskLogViewModel)?.TaskItem;
            c.Check($"표가 따라가는 작업 — {L.T(key)}", "101 의 재부팅이 실패해도 100 의 진행 → 초록 결과 → 100 의 로그",
                $"'{doing}' → '{done}' 초록 {good} → 로그 {log?.Type} {log?.Id}",
                doing?.Contains(" 100") == true && done == L.T("NodeDisks_Created") && good && log is { Type: "qmreboot", Id: "100" });
            await BackAsync(c);
        }

        c.Fake("power_fail=");
        c.Fake("power_ms=1500");
        await BackAsync(c);

        TextBlock Status() => TextBlocks(c).First(t => t.Classes.Contains("DialogStatus"));

        Task<string> Reboot(int vmid)
        {
            var guest = Guest(c, vmid);
            return api.RebootGuestAsync(guest.Node, guest.Kind, guest.VmId);
        }
    }
}
