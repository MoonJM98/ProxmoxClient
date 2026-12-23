using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.VisualTree;
using ProxmoxClient.Core.Models;
using ProxmoxClient.UI.Localization;
using ProxmoxClient.UI.Services;
using ProxmoxClient.UI.ViewModels;
using ProxmoxClient.UI.Views.Guest;
using ProxmoxClient.UI.Views.Guest.Tabs;
using ProxmoxClient.UI.Views.Shared;

namespace UiSnapshot.Checks;

/// <summary>
///     게스트 관리 — 복원·삭제처럼 되돌릴 수 없는 작업은 가짜 서버가 받은 요청 내용(번호·force·unique)까지 본다.
///     환경 변수 ONLY=restore 처럼 쉼표로 일부만 돌릴 수 있다.
/// </summary>
public static class GuestChecks
{
    public static async Task RunAsync(CheckContext c)
    {
        var only = Environment.GetEnvironmentVariable("ONLY")?.Split(',');
        var home = c.Nav.CurrentPage;
        foreach (var (name, check) in new (string, Func<CheckContext, Task>)[]
                 {
                     ("settings", SettingsAsync), ("header", HeaderAsync), ("files", FilesAsync), ("summary", SummaryAsync),
                     ("snapshots", SnapshotsAsync), ("backup", BackupAsync),
                     ("clone", CloneAsync), ("migrate", MigrateAsync), ("restore", RestoreAsync), ("delete", DeleteAsync),
                     ("wizard", WizardAsync)
                 })
        {
            if (only is not null && !only.Contains(name)) continue;

            foreach (var notice in AppServices.Dialogs.Notices.ToList()) notice.Close(); // 앞에서 일부러 실패시킨 작업의 알림이 화면을 가린다
            try
            {
                await check(c);
            }
            catch (Exception ex) // 한 묶음이 막혀도 나머지는 본다
            {
                c.Shot("stuck-" + name);
                c.Check(name, "끝까지 진행", $"{ex.GetType().Name}: {ex.Message}", false);
                while (AppServices.Dialogs.HandleBack()) c.Pump(200);
                while (c.Nav.CurrentPage != home)
                {
                    var back = AppServices.Navigator.PopAsync();
                    c.Pump(500);
                    AppServices.Dialogs.Current?.ConfirmCommand.Execute(null); // 마법사는 버릴지 묻는다
                    await c.Wait(back);
                    c.Pump(500);
                }
            }
        }
    }

    // ---------------------------------------------------------------- 간편 설정·방화벽

    private static async Task SettingsAsync(CheckContext c)
    {
        await OpenAsync(c, 100, "hardware");
        c.WaitFor(() => Notice(c).Length > 0);
        c.Shot("settings-waiting");
        c.Check("대기 중인 값", "지금 값 → 새 값으로 알림", Notice(c), Notice(c).Contains("4096 → 8192"));

        // 코어를 바꾸면 켜져 있는 게스트에는 대기로 남는다
        Type(c, Field(c, "CreateGuestWindow_08"), "6");
        Click(c, "AppSettingsWindow_12");
        Confirm(c);
        c.WaitFor(() => Notice(c).Contains("4 → 6"));
        c.Shot("settings-saved");
        c.Check("저장 결과", "재부팅해야 적용된다고 알림", Notice(c), HasText(c, "Guest2_SavedAfterReboot", L.T("CreateGuestWindow_08")));

        ClearRequests(c);
        Click(c, "OptionsTab_Revert");
        Confirm(c);
        c.WaitFor(() => Notice(c).Length == 0);
        c.Shot("settings-reverted");
        c.Check("되돌리기", "대기 중인 키만 revert 로 보내고 안내가 사라짐", Text(Requests(c).Single()),
            Requests(c).Single()["revert"] == "cores,memory" && Notice(c).Length == 0 && Field(c, "CreateGuestWindow_08").Text == "4");

        Type(c, Field(c, "CreateGuestWindow_08"), "6");
        Click(c, "AppSettingsWindow_12");
        Confirm(c);
        c.WaitFor(() => Notice(c).Length > 0);
        Click(c, "Guest2_RebootNow");
        Confirm(c);
        c.WaitFor(() => Notice(c).Length == 0);
        c.Check("지금 재부팅", "끝나면 적용된 값을 다시 읽음", $"코어 {Field(c, "CreateGuestWindow_08").Text}, 안내 '{Notice(c)}'",
            Field(c, "CreateGuestWindow_08").Text == "6" && Notice(c).Length == 0);
        await BackAsync(c);

        // 방화벽 — 켜 두어도 적용되지 않는 까닭
        await OpenAsync(c, 100, "firewall");
        c.Check("방화벽이 모두 켜짐", "안내 없음", $"'{Notice(c)}'", Notice(c).Length == 0);
        await BackAsync(c);
        c.Fake("fw_datacenter=0");
        FakeConfig(c, 100, "net0=virtio=BC:24:11:AA:BB:CC,bridge=vmbr0,tag=10");
        await OpenAsync(c, 100, "firewall");
        c.WaitFor(() => Notice(c).Length > 0);
        c.Shot("firewall-off");
        c.Check("방화벽이 꺼진 곳", "데이터센터와 net0 을 알림", Notice(c).Replace("\n", " / "),
            Notice(c).Contains(L.T("Guest2_FirewallDatacenterOff")) && Notice(c).Contains("net0"));
        c.Fake("fw_datacenter=1");
        await BackAsync(c);

        // CT 네트워크 — 서버가 거절할 주소를 저장하기 전에 알린다
        await OpenAsync(c, 200, "network");
        c.WaitFor(() => TextBlocks(c).Any(t => t.Text == "net0"));
        SelectRow(c, "net0");
        Click(c, "Action_Edit");
        c.WaitFor(() => FieldOrNull(c, "IpConfig_V4Cidr") is not null);
        Combo(c, "IpConfig_V4Mode").SelectedIndex = 0;
        Type(c, Field(c, "IpConfig_V4Cidr"), "192.168.1.10");
        Click(c, "Common_Ok");
        c.Shot("ct-network");
        c.Check("CT 고정 주소", "접두 길이가 없으면 예를 보임", SheetError(c), SheetError(c) == L.T("Guest2_BadCidr", "192.168.1.10/24"));
        AppServices.Dialogs.HandleBack();
        c.Pump(500);
        await BackAsync(c);
    }

    private static string Notice(CheckContext c) => Visible<GuestNotice>(c).FirstOrDefault()?.Text ?? string.Empty;

    private static bool HasText(CheckContext c, string key, params object[] args) => TextBlocks(c).Any(t => t.Text == L.T(key, args));

    // ---------------------------------------------------------------- 관리 창 머리글

    private static async Task HeaderAsync(CheckContext c)
    {
        if (!c.Desktop) return; // 휴대폰에는 관리 창이 없다(상세 화면이 전원·콘솔을 둔다)

        await OpenAsync(c, 100, "summary");
        c.WaitFor(() => HeaderButtons(c).Count > 0);
        c.Shot("header-running");
        c.Check("켜진 게스트", "종료·재부팅·콘솔·전원", string.Join(" · ", HeaderButtons(c)),
            HeaderButtons(c).SequenceEqual([L.T("GuestPower_Shutdown"), L.T("GuestPower_Reboot"), L.T("GuestTab_Console"), L.T("Guest_Power")]));

        ClearRequests(c);
        Click(c, "GuestPower_Shutdown");
        c.WaitFor(() => AppServices.Dialogs.Current is not null);
        c.Shot("header-confirm");
        Confirm(c);
        c.WaitFor(() => HeaderButtons(c).Contains(L.T("GuestPower_Start")), 15000);
        c.Shot("header-stopped");
        c.Check("종료", "상태와 단추가 바뀜", string.Join(" · ", HeaderButtons(c)) + " / " + Text(Requests(c).Single()),
            HasText(c, "Status_Stopped") && HeaderButtons(c)[0] == L.T("GuestPower_Start") && Requests(c).Single()["path"].EndsWith("/100/status/shutdown"));

        Click(c, "GuestPower_Start");
        Confirm(c);
        c.WaitFor(() => HeaderButtons(c).Contains(L.T("GuestPower_Shutdown")), 15000);
        c.Check("시작", "다시 켜진 단추로", string.Join(" · ", HeaderButtons(c)), HeaderButtons(c).Contains(L.T("GuestPower_Shutdown")));

        OpenNavTab(c, "GuestTab_Tasks");
        var before = Visible<DataGridRow>(c).Count();
        Click(c, "GuestPower_Reboot");
        Confirm(c);
        c.WaitFor(() => Visible<DataGridRow>(c).Count() > before);
        c.Shot("header-tasks");
        c.Check("작업 기록", "새 작업이 저절로 나타나고 상태는 화면 이름으로", $"{before}줄 → {Visible<DataGridRow>(c).Count()}줄",
            Visible<DataGridRow>(c).Count() > before && HasText(c, "TaskStatus_Ok") && !TextBlocks(c).Any(t => t.Text == "OK"));
        c.WaitFor(() => !c.Session.Tasks.HasRunning, 15000);
        await BackAsync(c);

        // 창 제목 — 처음 연 탭 이름이 남지 않는다
        c.Main!.SelectedGuest = c.Main.Guests.First(g => g.VmId == 100);
        await c.Wait(c.Main.OpenGuestTabCommand.ExecuteAsync("backup"));
        c.Pump(800);
        c.Check("관리 창 제목", "100 · web-01", $"{c.Nav.CurrentPage?.Header}", c.Nav.CurrentPage?.Header as string == "100 · web-01");
        await BackAsync(c);
    }

    private static List<string> HeaderButtons(CheckContext c) =>
        Visible<GuestHeader>(c).SelectMany(h => h.GetVisualDescendants().OfType<Button>())
            .Where(b => b.IsEffectivelyVisible && b.Content is string { Length: > 0 }).Select(LabelOf).ToList();

    // ---------------------------------------------------------------- 파일

    private static async Task FilesAsync(CheckContext c)
    {
        await OpenAsync(c, 100, c.Desktop ? "summary" : "files");
        if (c.Desktop) OpenNavTab(c, "GuestFiles_Toggle");
        c.WaitFor(() => AppServices.Dialogs.Current is not null);
        AppServices.Dialogs.HandleBack(); // 에이전트로 읽기를 허락하지 않음
        c.Pump(500);
        c.Shot("files-declined");
        c.Check("연결하지 않았을 때", "새로 고침·방식 바꾸기는 눌러짐", $"새로 고침 {Tip(c, "GuestFiles_Refresh").IsEnabled} · 방식 {Tip(c, "Guest2_FilesMethod").IsEnabled} · 올리기 {Tip(c, "GuestFiles_Upload").IsEnabled}",
            Tip(c, "GuestFiles_Refresh").IsEnabled && Tip(c, "Guest2_FilesMethod").IsEnabled && !Tip(c, "GuestFiles_Upload").IsEnabled
            && HasText(c, "Guest2_FilesNotConnected"));

        ClickAt(c, Tip(c, "GuestFiles_Refresh"));
        Confirm(c);
        c.WaitFor(() => TextBlocks(c).Any(t => t.Text == "etc"));
        c.Shot("files-agent");
        c.Check("다시 연결", "에이전트로 목록을 읽음", LabelOf(Tip(c, "Guest2_FilesMethod")), TextBlocks(c).Any(t => t.Text == "etc"));

        if (c.Desktop)
        {
            OpenNavTab(c, "GuestTab_Summary");
            OpenNavTab(c, "GuestFiles_Toggle");
            c.Check("다른 탭에 다녀와도", "다시 묻지 않고 그대로", $"대화상자 {AppServices.Dialogs.Current is not null}",
                AppServices.Dialogs.Current is null && TextBlocks(c).Any(t => t.Text == "etc"));
        }

        var menu = ((MenuFlyout)Tip(c, "Guest2_FilesMethod").Flyout!).Items.OfType<MenuItem>().Select(i => $"{i.Header}").ToList();
        c.Check("연결 방식", "이 PC 에서 쓸 수 있는 것만", string.Join(" · ", menu), menu.SequenceEqual([L.T("Sftp_Agent"), "SFTP", L.T("Files_Ftp")]));

        // 설정을 취소하면 끊긴 채로, 방식은 바꿀 수 있다
        ClickMenuItem(c, Tip(c, "Guest2_FilesMethod"), L.T("Files_Ftp"));
        c.WaitFor(() => AppServices.Dialogs.IsSheetOpen);
        c.Shot("files-ftp-form");
        Click(c, "Common_Cancel");
        c.Pump(500);
        c.Check("설정 취소", "연결을 끊고 그렇게 알림", LabelOf(Tip(c, "Guest2_FilesMethod")),
            LabelOf(Tip(c, "Guest2_FilesMethod")) == L.T("Files_Ftp") && HasText(c, "Guest2_FilesNotConnected"));

        // 닿지 않는 서버 — 실패해도 방식을 바꿔 다시 쓸 수 있다
        ClickAt(c, Tip(c, "GuestFiles_Refresh"));
        c.WaitFor(() => AppServices.Dialogs.IsSheetOpen);
        Type(c, Field(c, "Remote_Host"), "127.0.0.1");
        Type(c, Field(c, "Remote_Port"), "9");
        Click(c, "Common_Ok");
        c.WaitFor(() => Visible<TextBlock>(c).Any(t => t.Text?.StartsWith(L.T("GuestFiles_Error", "")) == true), 15000);
        c.Shot("files-failed");
        c.Check("연결 실패", "까닭을 보이고 방식 바꾸기는 눌러짐", $"방식 {Tip(c, "Guest2_FilesMethod").IsEnabled}",
            Tip(c, "Guest2_FilesMethod").IsEnabled && Tip(c, "GuestFiles_Refresh").IsEnabled);
        // SFTP 설정은 화면이 위에 뜬다 — 돌아와도 이 화면은 그대로 쓸 수 있어야 한다
        ClickMenuItem(c, Tip(c, "Guest2_FilesMethod"), "SFTP");
        c.WaitFor(() => c.Nav.CurrentPage?.Header as string == L.T("Sftp_Settings"));
        c.Shot("files-sftp");
        await BackAsync(c);
        c.Check("SFTP 설정에서 돌아옴", "방식은 SFTP, 연결하지 않음", LabelOf(Tip(c, "Guest2_FilesMethod")),
            LabelOf(Tip(c, "Guest2_FilesMethod")) == "SFTP" && HasText(c, "Guest2_FilesNotConnected"));
        ClickMenuItem(c, Tip(c, "Guest2_FilesMethod"), L.T("Sftp_Agent"));
        c.WaitFor(() => TextBlocks(c).Any(t => t.Text == "etc"));
        c.Check("에이전트로 되돌리기", "다시 묻지 않고 연결", LabelOf(Tip(c, "Guest2_FilesMethod")),
            AppServices.Dialogs.Current is null && TextBlocks(c).Any(t => t.Text == "etc"));
        await BackAsync(c);
    }

    /// <summary>글자 없이 아이콘만 있는 단추 — 툴팁(문구 키)으로 찾는다.</summary>
    private static Button Tip(CheckContext c, string key) => Visible<Button>(c).First(b => ToolTip.GetTip(b) as string == L.T(key));

    // ---------------------------------------------------------------- 요약의 태그·메모

    private static async Task SummaryAsync(CheckContext c)
    {
        FakeConfig(c, 100, "description=<div align='center'>\n<h2>Web</h2>\n</div>\n\n\n접속: http://10.0.0.10\n담당: 운영팀");
        await OpenAsync(c, 100, "summary");
        c.WaitFor(() => TextBlocks(c).Any(t => t.Text?.Contains("운영팀") == true));
        c.Shot("summary-notes");
        c.Check("요약의 메모", "HTML 은 글자만, 나머지는 그대로", Notes(c).Replace("\n", " / "), Notes(c) == "Web\n\n접속: http://10.0.0.10\n담당: 운영팀");
        c.Check("태그 색", "데이터센터에서 정한 prod 만 그 색", string.Join(" · ", Tags(c)), Tags(c).SequenceEqual(["web #ffd95a5a", "prod #ff6a1b9a"]));

        ClearRequests(c);
        Click(c, "Guest2_TagsEdit");
        c.WaitFor(() => AppServices.Dialogs.Current is not null);
        c.Shot("summary-tags");
        c.Check("태그 추천", "지금 태그는 켜짐, 쓸 수 있는 태그는 꺼짐", TagChoices(c), TagChoices(c) == "web+ prod+ dev- ops-");
        ClickAt(c, CheckBoxOf(c, "prod"));
        ClickAt(c, CheckBoxOf(c, "dev"));
        Type(c, Field(c, "Guest2_TagsNew"), "bad!tag");
        Click(c, "Common_Ok");
        c.Check("쓸 수 없는 태그", "창에서 바로 알림", SheetError(c), SheetError(c) == L.T("Guest2_TagInvalid", "bad!tag"));
        Type(c, Field(c, "Guest2_TagsNew"), "staging, web");
        Click(c, "Common_Ok");
        Confirm(c);
        c.WaitFor(() => Tags(c).Count == 3);
        c.Shot("summary-tags-saved");
        c.Check("태그 저장", "바뀐 목록만 보내고 바로 보임", Text(Requests(c).Single()) + " / " + string.Join(" · ", Tags(c)),
            Requests(c).Single()["tags"] == "web;dev;staging" && Tags(c).Count == 3);

        ClearRequests(c);
        Click(c, "Guest2_NotesEdit");
        c.WaitFor(() => AppServices.Dialogs.Current is not null);
        Type(c, Field(c, "NodeTab_Notes"), "10월에 교체");
        c.Shot("summary-notes-edit");
        Click(c, "Common_Ok");
        Confirm(c);
        c.WaitFor(() => Notes(c) == "10월에 교체");
        c.Check("메모 저장", "요약에 바로 보임", Text(Requests(c).Single()) + " / " + Notes(c),
            Requests(c).Single()["description"] == "10월에 교체" && Notes(c) == "10월에 교체");
        await BackAsync(c);

        await OpenAsync(c, 200, "summary");
        c.WaitFor(() => Notes(c).Length > 0);
        c.Shot("summary-empty");
        c.Check("태그·메모 없음", "없다고 보이고 붙일 수 있음", Notes(c), Notes(c) == L.T("Guest2_NoNotes") && Tags(c).Count == 0);
        await BackAsync(c);
    }

    private static string Notes(CheckContext c) => Visible<SelectableTextBlock>(c).Select(t => t.Text).FirstOrDefault() ?? string.Empty;

    /// <summary>요약의 태그 칩 — "이름 #배경색".</summary>
    private static List<string> Tags(CheckContext c) => Visible<SummaryTab>(c).SelectMany(s => s.GetVisualDescendants().OfType<ItemsControl>())
        .SelectMany(items => items.GetVisualDescendants().OfType<Border>())
        .Where(b => b.Child is TextBlock)
        .Select(b => $"{((TextBlock)b.Child!).Text} {((ISolidColorBrush)b.Background!).Color}").ToList();

    private static string TagChoices(CheckContext c) => string.Join(' ', Visible<CheckBox>(c).Where(b => b.Content is string && b.IsEffectivelyVisible)
        .Select(b => b.Content + (b.IsChecked == true ? "+" : "-")));

    // ---------------------------------------------------------------- 스냅숏

    private static async Task SnapshotsAsync(CheckContext c)
    {
        await OpenAsync(c, 100, "snapshots");
        c.WaitFor(() => Tree(c).Count > 0);
        c.Shot("snapshots");
        c.Check("이어진 순서", "부모 아래에 들여쓰고 지금 위치를 표시", string.Join(" | ", Tree(c)),
            Tree(c).SequenceEqual(["weekly-2026-10", "└ " + L.T("Guest2_SnapshotNow", "before-upgrade")])
            && TextBlocks(c).Any(t => t.Text?.Contains(L.T("SnapshotDialog_03")) == true));

        ClearRequests(c);
        SelectRow(c, "weekly-2026-10");
        Click(c, "Snapshot_Rollback");
        c.WaitFor(() => AppServices.Dialogs.Current is not null);
        c.Shot("snapshots-rollback-ram");
        Confirm(c);
        c.WaitFor(() => Tree(c).FirstOrDefault()?.Contains('←') == true, 15000);
        c.Check("되돌리기(RAM 포함)", "한 번만 묻고 지금 위치가 바뀜", Text(Requests(c).Single()),
            Requests(c).Single()["path"].EndsWith("/snapshot/weekly-2026-10/rollback") && Tree(c)[0].Contains('←'));

        if (!c.Desktop)
        {
            Click(c, "SnapshotDialog_06");
            c.WaitFor(() => AppServices.Dialogs.IsSheetOpen);
            c.Shot("snapshots-new");
        }

        Click(c, c.Desktop ? "SnapshotDialog_08" : "Common_Ok");
        Confirm(c);
        c.WaitFor(() => Tree(c).Count == 3, 15000);
        c.Shot("snapshots-branch");
        c.Check("새 스냅숏", "이름이 미리 채워지고 되돌린 자리에서 갈라짐", string.Join(" | ", Tree(c)),
            Tree(c).Count == 3 && Tree(c)[1] == "└ before-upgrade" && Tree(c)[2].StartsWith("└ snap-") && Tree(c)[2].Contains('←'));

        ClearRequests(c);
        SelectRow(c, "before-upgrade");
        Click(c, "Snapshot_Rollback");
        c.WaitFor(() => AppServices.Dialogs.IsSheetOpen);
        c.Shot("snapshots-rollback");
        c.Check("되돌리기 경고", "이후 변경이 사라진다고 알리고, 켜져 있던 게스트는 다시 켬", "",
            TextBlocks(c).Any(t => t.Text == L.T("Snapshot_RollbackText", "before-upgrade", "100 web-01")) && CheckBoxOf(c, "Snapshot_RollbackStart").IsChecked == true);
        Click(c, "Common_Ok");
        c.WaitFor(() => Tree(c).Count == 3 && Tree(c)[1].Contains('←'), 15000);
        c.Check("되돌리기", "start=1", Text(Requests(c).Single()), Requests(c).Single()["start"] == "1" && Tree(c)[1].Contains('←'));

        SelectRow(c, "snap-");
        Click(c, "Common_Delete");
        Confirm(c);
        c.WaitFor(() => Tree(c).Count == 2, 15000);
        c.Check("스냅숏 삭제", "목록에서 빠짐", string.Join(" | ", Tree(c)), Tree(c).Count == 2);
        await BackAsync(c);

        await OpenAsync(c, 102, "snapshots");
        c.WaitFor(() => Tree(c).Count > 0);
        c.Check("부모가 목록에 없는 스냅숏", "숨기지 않고 맨 바깥에 보임", string.Join(" | ", Tree(c)),
            Tree(c).SequenceEqual([L.T("Guest2_SnapshotNow", "snap-orphan")]));
        await BackAsync(c);
    }

    /// <summary>스냅숏 이름 칸 — 위에서 아래 순서로.</summary>
    private static List<string> Tree(CheckContext c)
    {
        if (AppServices.Dialogs.IsSheetOpen) return [];

        return TextBlocks(c).Where(t => t.Text is { } text && new[] { "weekly-2026-10", "before-upgrade", "snap-" }.Any(n => text.TrimStart(' ', '└').StartsWith(n)))
            .OrderBy(t => t.TranslatePoint(default, c.Window)!.Value.Y).Select(t => t.Text!.Trim()).ToList();
    }

    // ---------------------------------------------------------------- 백업·복제·이전

    private static async Task BackupAsync(CheckContext c)
    {
        await OpenAsync(c, 100, "backup");
        c.WaitFor(() => LastBackup(c).Length > 0);
        c.Shot("backup-recent");
        c.Check("마지막 백업", "언제·크기·저장소를 맨 위에", LastBackup(c),
            LastBackup(c).Contains(L.T("Guest2_DaysAgo", 2)) && LastBackup(c).EndsWith("local") && Notice(c).Length == 0);
        c.Check("다른 노드의 저장소", "nas (pve2) 의 백업도 보임", "", TextBlocks(c).Any(t => t.Text?.Contains("nas (pve2)") == true));

        ClearRequests(c);
        Click(c, "BackupList_Now");
        c.Shot("backup-now");
        Click(c, "BackupWindow_12");
        Confirm(c);
        c.WaitFor(() => HasText(c, "Guest2_BackupRunning"));
        c.Shot("backup-running");
        var running = L.T("Guest2_TaskRunning", TaskTypes.Name("vzdump"));
        c.Check("백업 중", "진행 중 줄과 작업 로그 단추", Text(Requests(c).Single()),
            TextBlocks(c).Any(t => t.Text == running) && Tip(c, "Guest2_TaskLog").IsEnabled && Requests(c).Single()["vmid"] == "100");
        c.WaitFor(() => HasText(c, "Guest2_BackupDone"), 15000);
        Click(c, "BackupList_Tab");
        c.WaitFor(() => LastBackup(c).Contains(L.T("Guest2_JustNow")));
        c.Shot("backup-done");
        c.Check("백업이 끝나면", "결과와 새 마지막 백업", LastBackup(c), LastBackup(c).Contains(L.T("Guest2_JustNow")));

        c.Fake("guest_task_fail=vzdump");
        Click(c, "BackupList_Now");
        Click(c, "BackupWindow_12");
        Confirm(c);
        c.WaitFor(() => HasText(c, "Guest2_BackupFailed", "ERROR: unexpected status"), 15000);
        c.Shot("backup-failed");
        c.Check("백업 실패", "까닭을 화면에도 보임", "", HasText(c, "Guest2_BackupFailed", "ERROR: unexpected status"));
        c.Fake("guest_task_fail=none");
        await BackAsync(c);

        c.Fake("guest_storage_down=nas");
        await OpenAsync(c, 101, "backup");
        c.WaitFor(() => Notice(c).Length > 0);
        c.Shot("backup-stale");
        c.Check("오래된 백업·못 읽은 저장소", "둘 다 알리고 나머지 목록은 보임", Notice(c).Replace("\n", " / "),
            Notice(c).Contains(L.T("Guest2_BackupStale", 8)) && Notice(c).Contains("nas") && TextBlocks(c).Any(t => t.Text?.StartsWith("local") == true));
        c.Fake("guest_storage_down=none");
        await BackAsync(c);

        await OpenAsync(c, 9000, "backup");
        c.WaitFor(() => Notice(c).Length > 0);
        c.Shot("backup-missing");
        c.Check("백업이 없음", "예약에도 없다고 알림", Notice(c).Replace("\n", " / "),
            Notice(c).Contains(L.T("Guest2_BackupMissing")) && Notice(c).Contains(L.T("Guest2_BackupNotScheduled")));
        await BackAsync(c);
    }

    private static string LastBackup(CheckContext c)
    {
        var prefix = L.T("Guest2_LastBackup", "");
        return TextBlocks(c).FirstOrDefault(t => t.Text?.StartsWith(prefix) == true)?.Text ?? string.Empty;
    }

    private static async Task CloneAsync(CheckContext c)
    {
        await c.Wait(AppServices.Navigator.PushViewAsync(L.T("CloneWindow_01"), new CloneWindow(c.Session.Api, Guest(c, 100))));
        c.Pump(800);
        var combos = Visible<ComboBox>(c).ToList();
        var here = combos[1].Items.Select(i => $"{i}").ToList();
        combos[0].SelectedIndex = 1;
        c.Pump(200);
        c.Check("대상 저장소", "고른 노드에서 쓸 수 있는 것만", $"pve1: {string.Join(", ", here)} / pve2: {combos[1].ItemCount - 1}개",
            here.Count == 2 && here[1].StartsWith("local-lvm") && combos[1].ItemCount == 1);
        combos[0].SelectedIndex = 0;

        ClearRequests(c);
        Type(c, Field(c, "CloneWindow_03"), "101");
        Click(c, "CloneWindow_11");
        c.WaitFor(() => HasText(c, "Guest2_VmIdInUse", 101, 105));
        c.Shot("clone-id-in-use");
        c.Check("쓰는 번호로 복제", "보내지 않고 빈 번호를 알림", $"요청 {Requests(c).Count}건", Requests(c).Count == 0 && HasText(c, "Guest2_VmIdInUse", 101, 105));
        Type(c, Field(c, "CloneWindow_03"), "105");

        c.Fake("guest_task_fail=qmclone");
        Click(c, "CloneWindow_11");
        Confirm(c);
        c.WaitFor(() => TextBlocks(c).Any(t => t.Text == L.T("Guest2_TaskRunning", TaskTypes.Name("qmclone"))));
        c.Shot("clone-running");
        c.WaitFor(() => TextBlocks(c).Any(t => t.Text?.Contains("ERROR: unexpected status") == true), 15000);
        c.Shot("clone-failed");
        c.Check("복제 실패", "까닭을 보이고 다시 할 수 있음", Text(Requests(c).Single()),
            Visible<Button>(c).Any(b => LabelOf(b) == L.T("CloneWindow_11") && b.IsEffectivelyEnabled) && Requests(c).Single()["newid"] == "105");
        c.Fake("guest_task_fail=none");

        Click(c, "CloneWindow_11");
        Confirm(c);
        c.WaitFor(() => HasText(c, "Guest2_Cloned", 105), 15000);
        c.Shot("clone-done");
        c.Check("복제 완료", "결과를 보이고 [닫기]만 남음", "",
            HasText(c, "Guest2_Cloned", 105) && Visible<Button>(c).All(b => LabelOf(b) != L.T("CloneWindow_11")));
        await BackAsync(c);
    }

    private static async Task MigrateAsync(CheckContext c)
    {
        await OpenAsync(c, 200, "summary");
        ClearRequests(c);
        Click(c, "GuestLife_Migrate");
        c.WaitFor(() => AppServices.Dialogs.IsSheetOpen);
        Click(c, "Common_Ok");
        Confirm(c);
        c.WaitFor(() => TextBlocks(c).Any(t => t.Text == L.T("Guest2_TaskRunning", TaskTypes.Name("vzmigrate"))));
        c.Shot("migrate-running");
        c.WaitFor(() => HasText(c, "Hw_TaskDone", "OK"), 15000);
        c.WaitFor(() => Guest(c, 200).Node == "pve1", 15000);
        c.Shot("migrate-done");
        c.Check("이전", "끝까지 기다려 결과를 보이고 새 노드로 바뀜", Text(Requests(c).Single()) + $" → {Guest(c, 200).Node}",
            Requests(c).Single()["target"] == "pve1" && Guest(c, 200).Node == "pve1");
        await BackAsync(c);
    }

    // ---------------------------------------------------------------- 삭제

    private static async Task DeleteAsync(CheckContext c)
    {
        var pages = c.Nav.NavigationStack.Count;
        if (!c.Desktop) // 휴대폰은 상세 화면의 "관리" 목록에서 연다
        {
            await c.Wait(AppServices.Navigator.PushAsync(new GuestDetailViewModel(c.Session, Guest(c, 101))));
            c.Pump(800);
            Click(c, "Guest2_SummaryEntry");
            c.Pump(800);
        }
        else
        {
            await OpenAsync(c, 101, "summary");
        }

        ClearRequests(c);
        ClickMenu(c, "GuestLife_MoreMenu", "GuestLife_Delete");
        c.WaitFor(() => AppServices.Dialogs.Current is not null);
        c.Shot("delete-stop-first");
        c.Check("켜진 게스트 삭제", "먼저 끄고 지울지 물음", AppServices.Dialogs.Current?.Message ?? string.Empty,
            AppServices.Dialogs.Current?.Message.Contains("db-01") == true && Requests(c).Count == 0);
        Confirm(c);
        c.WaitFor(() => FieldOrNull(c, "Action_TypeToConfirm") is not null);
        Type(c, Field(c, "Action_TypeToConfirm"), "db");
        Click(c, "Common_Ok");
        c.Shot("delete-name");
        c.Check("이름 확인", "다르면 아무것도 보내지 않음", $"요청 {Requests(c).Count}건 · {SheetError(c)}", Requests(c).Count == 0 && SheetError(c).Contains("db-01"));

        // 정지하지 못하면 지우지 않는다
        c.Fake("power_fail=101");
        Type(c, Field(c, "Action_TypeToConfirm"), "db-01");
        Click(c, "Common_Ok");
        c.WaitFor(() => TextBlocks(c).Any(t => t.Text?.Contains("timeout") == true), 15000);
        c.Shot("delete-stop-failed");
        c.Check("정지 실패", "까닭을 보이고 삭제는 보내지 않음", string.Join(" → ", Requests(c).Select(Text)),
            Requests(c).Single()["path"].EndsWith("/101/status/stop"));
        c.Fake("power_fail=none");

        ClearRequests(c);
        ClickMenu(c, "GuestLife_MoreMenu", "GuestLife_Delete");
        Confirm(c);
        c.WaitFor(() => FieldOrNull(c, "Action_TypeToConfirm") is not null);
        Type(c, Field(c, "Action_TypeToConfirm"), "db-01");
        Click(c, "Common_Ok");
        c.WaitFor(() => Requests(c).Count == 2, 15000);
        var sent = Requests(c);
        c.Check("끄고 삭제", "정지 → 삭제(purge·남은 디스크)", string.Join(" → ", sent.Select(Text)),
            sent.Count == 2 && sent[0]["path"].EndsWith("/101/status/stop") && sent[1]["method"] == "DELETE" && sent[1]["path"].EndsWith("/qemu/101")
            && sent[1]["purge"] == "1" && sent[1]["destroy-unreferenced-disks"] == "1");
        c.WaitFor(() => c.Nav.NavigationStack.Count == pages, 15000);
        c.Shot("delete-done");
        c.Check("삭제한 뒤", "그 게스트의 화면에서 나옴", $"쌓인 화면 {pages} → {c.Nav.NavigationStack.Count}", c.Nav.NavigationStack.Count == pages);
    }

    // ---------------------------------------------------------------- 백업에서 복원

    private static async Task RestoreAsync(CheckContext c)
    {
        // 살아 있는 게스트 — 새 번호·새 MAC 이 기본
        var next = NextId(c);
        await OpenAsync(c, 100, "backup");
        Click(c, "BackupList_Tab");
        OpenRestore(c, "web-01 주간");
        c.Shot("restore-new");
        c.Check("복원 기본값", $"빈 번호 {next} · 새 MAC 켜짐", $"{Field(c, "BackupList_TargetId").Text} · {CheckBoxOf(c, "BackupList_Unique").IsChecked}",
            Field(c, "BackupList_TargetId").Text == next && CheckBoxOf(c, "BackupList_Unique").IsChecked == true);

        Type(c, Field(c, "BackupList_TargetId"), "200");
        Click(c, "Common_Ok");
        c.Shot("restore-other-kind");
        c.Check("다른 종류 게스트의 번호", "보내기 전에 막음", SheetError(c), SheetError(c).Contains("dns"));

        Type(c, Field(c, "BackupList_TargetId"), next);
        ClearRequests(c);
        Click(c, "Common_Ok");
        Confirm(c);
        c.WaitFor(() => c.Nav.CurrentPage?.DataContext is TaskLogViewModel { IsLoaded: true });
        c.Shot("restore-log");
        var sent = Requests(c).Single(r => r["path"].EndsWith("/qemu"));
        c.Check("새 번호로 복원", $"vmid={next} unique=1, force 없음", Text(sent),
            sent["vmid"] == next && sent["unique"] == "1" && !sent.ContainsKey("force") && sent["archive"].Contains("qemu-100"));
        c.Check("복원 진행", "작업 로그가 열림", $"{c.Nav.CurrentPage?.DataContext?.GetType().Name}",
            c.Nav.CurrentPage?.DataContext is TaskLogViewModel);
        await BackAsync(c);

        // 같은 번호 — 이름을 정확히 넣어야 하고, 켜져 있으면 먼저 정지한다
        OpenRestore(c, "web-01 주간");
        Type(c, Field(c, "BackupList_TargetId"), "100");
        ClearRequests(c);
        Click(c, "Common_Ok");
        c.WaitFor(() => FieldOrNull(c, "Action_TypeToConfirm") is not null);
        Type(c, Field(c, "Action_TypeToConfirm"), "100");
        Click(c, "Common_Ok");
        c.Shot("restore-overwrite");
        c.Check("덮어쓰기 확인", "이름이 다르면 진행하지 않음", $"요청 {Requests(c).Count}건 · {SheetError(c)}",
            Requests(c).Count == 0 && SheetError(c).Contains("web-01"));
        Type(c, Field(c, "Action_TypeToConfirm"), "web-01");
        Click(c, "Common_Ok");
        c.WaitFor(() => c.Nav.CurrentPage?.DataContext is TaskLogViewModel, 15000);
        var all = Requests(c);
        sent = all.Last();
        c.Check("덮어써서 복원", "정지 → vmid=100 force=1, unique 없음", string.Join(" → ", all.Select(Text)),
            all.Count == 2 && all[0]["path"].EndsWith("/100/status/stop") && sent["vmid"] == "100" && sent["force"] == "1"
            && !sent.ContainsKey("unique"));
        await BackAsync(c);
        await BackAsync(c);

        // 지워진 게스트 — 저장소 화면에서 원래 번호로
        var storage = c.Cluster.Storages.First(s => s.Storage == "local");
        await c.Wait(AppServices.Navigator.PushViewAsync("local", FeatureRegistry.Storage!(c.Session, storage)));
        OpenNavTab(c, "GuestTab_Backup");
        OpenRestore(c, "vzdump-qemu-150");
        c.Shot("restore-deleted");
        ClearRequests(c);
        Click(c, "Common_Ok");
        Confirm(c);
        c.WaitFor(() => c.Nav.CurrentPage?.DataContext is TaskLogViewModel);
        sent = Requests(c).Single();
        c.Check("지워진 게스트 복원", "원래 번호 150, unique=0(원래 MAC), force 없음", Text(sent),
            sent["vmid"] == "150" && sent["unique"] == "0" && !sent.ContainsKey("force"));
        await BackAsync(c);
        await BackAsync(c);
    }

    /// <summary>백업 목록에서 설명이나 파일 이름으로 줄을 골라 [복원]을 누른다.</summary>
    private static void OpenRestore(CheckContext c, string backup)
    {
        c.WaitFor(() => TextBlocks(c).Any(t => t.Text?.Contains(backup) == true));
        SelectRow(c, backup);
        Click(c, "BackupList_Restore");
        c.WaitFor(() => AppServices.Dialogs.IsSheetOpen && FieldOrNull(c, "BackupList_TargetId") is not null);
    }

    // ---------------------------------------------------------------- 만들기 마법사

    private static async Task WizardAsync(CheckContext c)
    {
        c.Fake("guest_no_files=1");
        FakeNode(c, "node=pve2&mem=1000000000"); // pve2 의 여유가 가장 크다. 꺼진 pve3 은 더 크지만 고를 수 없다
        FakeNode(c, "node=pve3&status=offline&mem=0&maxmem=900000000000");

        // VM — 노드 기본값, 단계마다 검사
        await OpenWizardAsync(c, "create-vm");
        c.Shot("wizard-general");
        var nodes = Combo(c, "Wz_Node").Items.OfType<ComboBoxItem>().Select(i => i.Content as string ?? "").ToList();
        c.Check("노드 기본값", "켜진 노드 중 여유 메모리가 가장 큰 pve2", Selected(c, "Wz_Node") + " / " + string.Join(", ", nodes),
            Selected(c, "Wz_Node") == "pve2" && nodes.Count == 2);
        await BackAsync(c);
        c.Check("입력하지 않고 나가기", "묻지 않음", $"{c.Nav.CurrentPage?.Header}", AppServices.Dialogs.Current is null && StepOrNull(c) is null);

        await OpenWizardAsync(c, "create-vm");
        Type(c, Field(c, "Wz_VmId"), "100");
        Type(c, Field(c, "Table_Name"), "web_03");
        c.Check("칸을 떠날 때", "아직 쓰는 이름 칸에는 오류가 없음", Problems(c), Problems(c).Length == 0);
        Click(c, "Wizard_Next");
        c.WaitFor(() => Problems(c).Length > 0);
        c.Shot("wizard-general-problems");
        c.Check("번호·이름 검사", "1단계에서 겹친 번호와 이름 규칙을 알림", $"{Step(c)} · {Problems(c)}",
            Step(c) == L.T("Wz_General") && Problems(c).Contains("100") && Problems(c).Contains(L.T("Guest2_BadName")));
        Type(c, Field(c, "Wz_VmId"), "120");
        Type(c, Field(c, "Table_Name"), "web-03");
        c.Check("고치면", "오류가 바로 사라짐", $"'{Problems(c)}'", Problems(c).Length == 0);

        // 입력한 뒤 나가기 — 버릴지 묻는다(취소 단추와 뒤로 가기가 같다)
        Click(c, "AppSettingsWindow_13");
        c.WaitFor(() => AppServices.Dialogs.Current is not null);
        c.Shot("wizard-discard");
        var asked = AppServices.Dialogs.Current?.Message ?? "";
        AppServices.Dialogs.HandleBack();
        c.Pump(500);
        c.Check("입력한 뒤 취소", "버릴지 묻고, 취소하면 입력이 남음", $"{asked} / {Field(c, "Table_Name").Text}",
            asked == L.T("Guest2_DiscardText") && Field(c, "Table_Name").Text == "web-03");

        Click(c, "Wizard_Next");
        c.WaitFor(() => Step(c) == L.T("Wz_Os"));
        c.Pump(500);
        c.Shot("wizard-no-iso");
        c.Check("ISO 가 없을 때", "그 자리에 받기 단추", string.Join(" · ", Visible<Button>(c).Select(LabelOf)),
            HasText(c, "Wz_NoIso") && Visible<Button>(c).Any(b => LabelOf(b) == L.T("Guest2_GetFile")));
        ClearRequests(c);
        ClickMenu(c, "Guest2_GetFile", "StorageDownload_Button");
        c.WaitFor(() => AppServices.Dialogs.IsSheetOpen);
        Type(c, Field(c, "StorageDownload_Url"), "https://example.com/alpine.iso");
        Type(c, Field(c, "StorageDownload_FileName"), "alpine.iso");
        Click(c, "Common_Ok");
        Confirm(c);
        c.Shot("wizard-downloading");
        c.WaitFor(() => Selected(c, "DeviceTable_Iso").EndsWith("alpine.iso"), 15000);
        c.Shot("wizard-downloaded");
        c.Check("ISO 받기", "받은 파일을 고른 채 이어서 입력", $"{Text(Requests(c).Single())} → {Selected(c, "DeviceTable_Iso")}",
            Requests(c).Single()["content"] == "iso" && Selected(c, "DeviceTable_Iso") == "local:iso/alpine.iso");

        NextTo(c, "Wz_Disks");
        c.Check("저장소 선택지", "남은 공간을 보임", Combo(c, "Table_Storage").SelectedItem is ComboBoxItem { Content: string label } ? label : "",
            Combo(c, "Table_Storage").SelectedItem is ComboBoxItem { Content: string shown } && shown.Contains("GiB"));
        Type(c, Field(c, "HwEd_DiskSizeGib"), "0");
        Click(c, "Wizard_Next");
        c.Shot("wizard-disk-problem");
        c.Check("디스크 크기", "그 단계에서 막음", Problems(c), Step(c) == L.T("Wz_Disks") && Problems(c) == L.T("HwEd_DiskSizeRange"));
        Type(c, Field(c, "HwEd_DiskSizeGib"), "40");
        NextTo(c, "Wz_Confirm");
        c.Shot("wizard-confirm");
        var summary = string.Join(" | ", TextBlocks(c).Select(t => t.Text));
        c.Check("확인 단계", "단계마다 고른 내용", summary[..Math.Min(summary.Length, 300)],
            summary.Contains("pve2 · 120 · web-03") && summary.Contains("local:iso/alpine.iso") && summary.Contains("40 GiB") && !summary.Contains("scsihw"));

        Click(c, $"5. {L.T("Wz_Cpu")}");
        Type(c, Field(c, "HwEd_Cores"), "0");
        Click(c, "Wizard_Back");
        Click(c, $"8. {L.T("Wz_Confirm")}");
        c.Check("되돌아가 잘못 고친 값", "확인 단계 대신 그 단계를 엶", $"{Step(c)} · {Problems(c)}",
            Step(c) == L.T("Wz_Cpu") && Problems(c) == L.T("GuestSettings_CoresMin"));
        Type(c, Field(c, "HwEd_Cores"), "1");
        NextTo(c, "Wz_Confirm");

        ClearRequests(c);
        Click(c, "Wizard_Finish");
        Confirm(c);
        c.WaitFor(() => c.Nav.CurrentPage?.Header as string == "120 · web-03", 15000);
        c.Pump(1000);
        c.Shot("wizard-created");
        var sent = Requests(c).Single();
        c.Check("VM 만들기", "입력한 값을 보내고 만든 게스트를 엶", $"{Text(sent)} → {c.Nav.CurrentPage?.Header}",
            sent["path"] == "/nodes/pve2/qemu" && sent["vmid"] == "120" && sent["name"] == "web-03" && sent["scsi0"].Contains(":40")
            && sent["ide2"] == "local:iso/alpine.iso,media=cdrom" && c.Nav.CurrentPage?.Header as string == "120 · web-03");
        await BackAsync(c);

        // CT — 비밀번호 확인, 공식 템플릿 받기, 주소 형식
        await OpenWizardAsync(c, "create-ct");
        Type(c, Field(c, "Wz_CtId"), "121");
        Type(c, Field(c, "Wz_Hostname"), "ct-01");
        Type(c, Field(c, "Wz_Password"), "secret1");
        Type(c, Field(c, "Wz_ConfirmPassword"), "secret2");
        Field(c, "Wz_SshKeys").Focus();
        c.Pump(300);
        c.Shot("wizard-password");
        c.Check("비밀번호 확인", "확인 칸을 떠나면 바로 알림", Problems(c), Problems(c) == L.T("Ct_PasswordMismatch"));
        Type(c, Field(c, "Wz_ConfirmPassword"), "secret1");
        NextTo(c, "Wz_Template");
        ClearRequests(c);
        ClickMenu(c, "Guest2_GetFile", "StorageTemplates_Button");
        c.WaitFor(() => AppServices.Dialogs.IsSheetOpen);
        Click(c, "Common_Ok");
        Confirm(c);
        c.WaitFor(() => Selected(c, "Wz_Template").Length > 0, 15000);
        c.Shot("wizard-template");
        c.Check("공식 템플릿 받기", "받은 템플릿을 고름", $"{Text(Requests(c).Single())} → {Selected(c, "Wz_Template")}",
            Selected(c, "Wz_Template").Contains(Requests(c).Single()["template"]));

        NextTo(c, "Wz_Network");
        c.Check("CT 의 IPv4 기본값", "DHCP(빈 고정 주소로 주소 없는 CT 를 만들지 않게)", Selected(c, "Wz_IpMode"), Selected(c, "Wz_IpMode") == "dhcp");
        Combo(c, "Wz_IpMode").SelectedIndex = 0;
        c.Pump(300);
        Type(c, Field(c, "Wz_IpCidr"), "192.168.1.10");
        Type(c, Field(c, "Wz_Gateway"), "192.168.1.1/24");
        Click(c, "Wizard_Next");
        c.Shot("wizard-ip-problem");
        c.Check("주소 형식", "CIDR 와 게이트웨이를 그 단계에서 막음", Problems(c),
            Problems(c) == L.T("Guest2_BadCidr", "192.168.1.10/24") + " / " + L.T("NodeNetwork_BadGateway", "192.168.1.1/24"));
        Type(c, Field(c, "Wz_IpCidr"), "192.168.1.10/24");
        Type(c, Field(c, "Wz_Gateway"), "192.168.1.1");
        NextTo(c, "Wz_Dns");
        Type(c, Field(c, "Wz_DnsServers"), "1.1.1.1, dns");
        Click(c, "Wizard_Next");
        c.Check("DNS 서버", "주소가 아니면 막음", Problems(c), Problems(c) == L.T("Guest2_BadDns", "dns"));
        Type(c, Field(c, "Wz_DnsServers"), "1.1.1.1, 8.8.8.8");
        NextTo(c, "Wz_Confirm");
        Click(c, "FormDialog_Advanced");
        c.Shot("wizard-ct-confirm");

        // 서버가 실패로 끝내면 입력이 남고, 다시 만들 수 있다
        c.Fake("guest_task_fail=vzcreate");
        Click(c, "Wizard_Finish");
        Confirm(c);
        c.WaitFor(() => TextBlocks(c).Any(t => t.Text?.Contains("unexpected status") == true), 15000);
        c.Shot("wizard-failed");
        c.Check("만들기 실패", "까닭을 보이고 입력은 남음", Step(c), Step(c) == L.T("Wz_Confirm") && TextBlocks(c).Any(t => t.Text?.Contains("unexpected status") == true));
        c.Fake("guest_task_fail=none");
        ClearRequests(c);
        Click(c, "Wizard_Finish");
        Confirm(c);
        c.WaitFor(() => c.Nav.CurrentPage?.Header as string == "121 · ct-01", 15000);
        sent = Requests(c).Single();
        c.Check("CT 만들기", "입력한 값을 보내고 만든 게스트를 엶", $"net0={sent["net0"]} nameserver={sent["nameserver"]} → {c.Nav.CurrentPage?.Header}",
            sent["path"] == "/nodes/pve2/lxc" && sent["vmid"] == "121" && sent["net0"].Contains("ip=192.168.1.10/24,gw=192.168.1.1")
            && sent["nameserver"] == "1.1.1.1 8.8.8.8" && c.Nav.CurrentPage?.Header as string == "121 · ct-01");
        await BackAsync(c);
        c.Fake("guest_no_files=0");
    }

    private static async Task OpenWizardAsync(CheckContext c, string id)
    {
        await c.Wait(FeatureRegistry.ClusterFeatures.First(f => f.Id == id).Run(c.Session));
        c.WaitFor(() => Visible<TextBox>(c).Any());
        c.Pump(500);
    }

    /// <summary>[다음]을 눌러 그 단계까지 간다.</summary>
    private static void NextTo(CheckContext c, string stepKey)
    {
        for (var i = 0; i < 8 && Step(c) != L.T(stepKey); i++)
        {
            var before = Step(c);
            Click(c, "Wizard_Next");
            c.WaitFor(() => Step(c) != before, 2000);
        }

        if (Step(c) != L.T(stepKey)) throw new InvalidOperationException($"'{Step(c)}' 단계에서 막힘: {Problems(c)}");
    }

    private static string Step(CheckContext c) => StepOrNull(c) ?? throw new InvalidOperationException("마법사 화면이 아닙니다");

    private static string? StepOrNull(CheckContext c) => TextBlocks(c).FirstOrDefault(t => t.Classes.Contains("headline"))?.Text;

    /// <summary>칸 아래와 상태 줄에 붉은 글씨로 보이는 문제들.</summary>
    private static string Problems(CheckContext c) => string.Join(" / ",
        TextBlocks(c).Where(t => t.Foreground is ISolidColorBrush { Color: var color } && color == Color.Parse("#E5534B")).Select(t => t.Text).Distinct());

    private static ComboBox Combo(CheckContext c, string labelKey) =>
        TextBlocks(c).Where(t => t.Text == L.T(labelKey)).SelectMany(t => t.GetVisualParent()!.GetVisualDescendants().OfType<ComboBox>()).First();

    private static string Selected(CheckContext c, string labelKey) => (Combo(c, labelKey).SelectedItem as ComboBoxItem)?.Tag as string ?? "";

    private static void FakeNode(CheckContext c, string query)
    {
        var set = c.Session.Api.GetTableAsync("__fake/node?" + query);
        c.WaitFor(() => set.IsCompleted);
    }

    // ---------------------------------------------------------------- 공통

    private static string NextId(CheckContext c)
    {
        var next = c.Session.Api.GetNextVmIdAsync();
        c.WaitFor(() => next.IsCompleted);
        return $"{next.Result}";
    }

    private static PveResource Guest(CheckContext c, int vmid) => c.Cluster.Guests.First(g => g.VmId == vmid);

    /// <summary>게스트 화면 — PC 는 관리 창을 그 탭으로, 휴대폰은 그 탭 화면만.</summary>
    private static async Task OpenAsync(CheckContext c, int vmid, string tab)
    {
        var guest = Guest(c, vmid);
        Control view = c.Desktop ? GuestNavigator.Create(c.Session, guest, tab) : GuestNavigator.Page(c.Session, guest, tab)!;
        await c.Wait(AppServices.Navigator.PushViewAsync($"{guest.VmId} · {guest.Name}", view));
        c.Pump(800);
    }

    /// <summary>관리 창의 탭을 누른다(휴대폰은 목록에서 새 페이지로).</summary>
    private static void OpenNavTab(CheckContext c, string labelKey)
    {
        c.Pump(300);
        Click(c, labelKey);
        c.Pump(800);
    }

    /// <summary>뒤로 — 화면이 넘어가는 동안 누르면 무시되므로 앞뒤로 기다린다.</summary>
    private static async Task BackAsync(CheckContext c)
    {
        c.Pump(500);
        await c.Wait(AppServices.Navigator.PopAsync());
        c.Pump(500);
    }

    /// <summary>지금 화면에서 보이는 것만(뒤에 깔린 페이지·닫힌 창은 빼고). 창이 떠 있으면 그 안에서만 찾는다.</summary>
    private static IEnumerable<T> Visible<T>(CheckContext c) where T : Control
    {
        Visual root = AppServices.Dialogs.Sheet is { } sheet ? sheet : c.Nav.CurrentPage!;
        return root.GetVisualDescendants().OfType<T>().Where(x => x.IsEffectivelyVisible);
    }

    private static IEnumerable<TextBlock> TextBlocks(CheckContext c) => Visible<TextBlock>(c);

    private static string LabelOf(Control control) => control switch
    {
        ContentControl { Content: string text } => text,
        _ => string.Join(" ", control.GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text))
    };

    /// <summary>글자(문구 키)로 단추를 찾아 실제 마우스로 누른다.</summary>
    private static void Click(CheckContext c, string labelKey)
    {
        var label = L.T(labelKey);
        var target = Visible<Control>(c).FirstOrDefault(x => x is Button or ListBoxItem or CheckBox or RadioButton
                                                              && (LabelOf(x) == label || ToolTip.GetTip(x) as string == label))
                     ?? throw new InvalidOperationException($"화면에 '{label}' 이(가) 없습니다");
        ClickAt(c, target);
    }

    private static void ClickAt(CheckContext c, Control target)
    {
        target.BringIntoView();
        c.Window.MouseMove(default); // 열려 있던 툴팁이 누르기를 가로챈다(헤드리스는 툴팁을 같은 창에 그린다)
        c.Pump(100);
        var at = target.TranslatePoint(new Point(target.Bounds.Width / 2, target.Bounds.Height / 2), c.Window)!.Value;
        c.Window.MouseMove(at);
        c.Window.MouseDown(at, MouseButton.Left);
        c.Window.MouseUp(at, MouseButton.Left);
        c.Pump(400);
    }

    /// <summary>펼침 단추([더보기 ▾] 등)의 메뉴에서 고른다 — 메뉴는 다른 창이라 누르기 이벤트로 대신한다.</summary>
    private static void ClickMenu(CheckContext c, string menuKey, string itemKey)
    {
        ClickMenuItem(c, Visible<Button>(c).Last(b => b.Flyout is MenuFlyout
            && (LabelOf(b) == L.T(menuKey) || ToolTip.GetTip(b) as string == L.T(menuKey))), L.T(itemKey));
    }

    private static void ClickMenuItem(CheckContext c, Button button, string label)
    {
        ClickAt(c, button);
        var menu = (MenuFlyout)button.Flyout!;
        var item = menu.Items.OfType<MenuItem>().First(i => i.Header as string == label);
        menu.Hide();
        item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        c.Pump(300);
    }

    /// <summary>표의 줄을 고른다 — 휴대폰은 카드를 눌러 상세 시트를 연다(작업 단추가 거기 있다).</summary>
    private static void SelectRow(CheckContext c, string text)
    {
        ClickAt(c, TextBlocks(c).First(t => t.Text?.Contains(text) == true));
        c.Pump(300);
    }

    private static void Type(CheckContext c, TextBox box, string text)
    {
        box.Focus();
        box.SelectAll();
        c.Window.KeyTextInput(text);
        c.Pump(100);
    }

    /// <summary>입력 폼의 칸 — 이름(문구 키) 바로 아래의 입력 칸.</summary>
    private static TextBox? FieldOrNull(CheckContext c, string labelKey) =>
        TextBlocks(c).FirstOrDefault(t => t.Text == L.T(labelKey))?.GetVisualParent()?.GetVisualDescendants().OfType<TextBox>().FirstOrDefault();

    private static TextBox Field(CheckContext c, string labelKey) =>
        FieldOrNull(c, labelKey) ?? throw new InvalidOperationException($"입력 칸 '{L.T(labelKey)}' 이(가) 없습니다");

    private static CheckBox CheckBoxOf(CheckContext c, string labelKey) =>
        Visible<CheckBox>(c).First(b => b.Content as string == L.T(labelKey));

    /// <summary>입력 폼 아래의 오류 문구.</summary>
    private static string SheetError(CheckContext c) =>
        TextBlocks(c).FirstOrDefault(t => ReferenceEquals(t.Foreground, Avalonia.Media.Brushes.IndianRed))?.Text ?? string.Empty;

    /// <summary>쓰기 확인 창에서 진행한다.</summary>
    private static void Confirm(CheckContext c)
    {
        c.WaitFor(() => AppServices.Dialogs.Current is not null);
        c.Pump(200);
        AppServices.Dialogs.Current!.ConfirmCommand.Execute(null);
        c.Pump(300);
    }

    private static List<IReadOnlyDictionary<string, string>> Requests(CheckContext c, bool clear = false)
    {
        var read = c.Session.Api.GetTableAsync("__fake/requests" + (clear ? "?clear=1" : string.Empty));
        c.WaitFor(() => read.IsCompleted);
        return read.Result.ToList();
    }

    private static void ClearRequests(CheckContext c) => Requests(c, clear: true);

    /// <summary>게스트 설정을 서버 쪽에서 바꾼다.</summary>
    private static void FakeConfig(CheckContext c, int vmid, string keyValue)
    {
        var set = c.Session.Api.GetTableAsync($"__fake/config?vmid={vmid}&{keyValue.Split('=', 2)[0]}={Uri.EscapeDataString(keyValue.Split('=', 2)[1])}");
        c.WaitFor(() => set.IsCompleted);
    }

    private static string Text(IReadOnlyDictionary<string, string> request) =>
        string.Join(" ", request.Select(p => p.Key is "method" or "path" ? p.Value : $"{p.Key}={p.Value}"));
}
