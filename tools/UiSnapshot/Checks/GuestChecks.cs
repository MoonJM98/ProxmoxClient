using System.Text.RegularExpressions;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.VisualTree;
using ProxmoxClient.Core.Models;
using ProxmoxClient.Presentation.Guest;
using ProxmoxClient.UI.Localization;
using ProxmoxClient.UI.Services;
using ProxmoxClient.UI.ViewModels;
using ProxmoxClient.UI.Views.Controls;
using ProxmoxClient.UI.Views.Guest;
using ProxmoxClient.UI.Views.Guest.Tabs;
using ProxmoxClient.UI.Views.Shared;
using static UiSnapshot.Checks.Screen;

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
                     ("settings", SettingsAsync), ("unread", UnreadAsync), ("options", OptionsAsync), ("header", HeaderAsync),
                     ("files", FilesAsync), ("summary", SummaryAsync), ("snapshots", SnapshotsAsync), ("backup", BackupAsync),
                     ("clone", CloneAsync), ("clonefrom", CloneFromAsync), ("unlink", UnlinkAsync), ("template", TemplateAsync),
                     ("migrate", MigrateAsync), ("restore", RestoreAsync),
                     ("delete", DeleteAsync), ("wizard", WizardAsync)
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
                Console.WriteLine(ex.StackTrace);
                c.Check(name, "끝까지 진행", $"{ex.GetType().Name}: {ex.Message}", false);
                AppServices.Dialogs.CloseSheets(); // 적던 창은 뒤로 가기에 물어 끝나지 않는다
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
        Click(c, "GuestHardware_Quick");
        c.WaitFor(() => Notice(c).Length > 0);
        c.Shot("settings-waiting");
        c.Check("대기 중인 값", "지금 값 → 새 값으로 알림", Notice(c), Notice(c).Contains("4096 → 8192"));

        // 코어를 바꾸면 켜져 있는 게스트에는 대기로 남는다
        Type(c, Field(c, "CreateGuestWindow_08"), "6");
        Field(c, "CreateGuestWindow_08").FindAncestorOfType<ScrollViewer>()!.ScrollToEnd();
        Click(c, "AppSettingsWindow_12");
        Confirm(c);
        c.WaitFor(() => Notice(c).Contains("4 → 6"));
        c.Pump(300);
        c.Shot("settings-saved");
        c.Check("저장 결과", "재부팅해야 적용된다고 알리고, 아래로 내려 두었어도 [지금 재부팅]이 보임", Notice(c),
            HasText(c, "Guest2_SavedAfterReboot", L.T("CreateGuestWindow_08")) && IsWhole(Visible<Button>(c).First(b => LabelOf(b) == L.T("Guest2_RebootNow"))));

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

        // 노드의 논리 CPU(16)보다 코어가 많은 VM — 코어를 바꿀 때만 막는다
        FakeConfig(c, 100, "cores=20");
        await OpenAsync(c, 100, "hardware");
        Click(c, "GuestHardware_Quick");
        c.WaitFor(() => FieldOrNull(c, "CreateGuestWindow_08")?.Text == "20");
        ClearRequests(c);
        Type(c, Field(c, "CreateGuestWindow_09"), "6144");
        Click(c, "AppSettingsWindow_12");
        c.WaitFor(() => AppServices.Dialogs.Current is not null || HasText(c, "HostLimit_TooManyCores", 20, 16));
        c.Shot("settings-many-cores");
        AppServices.Dialogs.Current?.ConfirmCommand.Execute(null);
        c.WaitFor(() => Requests(c).Count > 0, 3000);
        c.Check("코어가 이미 많은 VM 의 메모리만", "막지 않고 메모리만 보냄", string.Join(" / ", Requests(c).Select(Text)),
            Requests(c).Count == 1 && Requests(c)[0].GetValueOrDefault("memory") == "6144" && !Requests(c)[0].ContainsKey("cores"));
        c.WaitFor(() => Notice(c).Length > 0);
        ClearRequests(c);
        Type(c, Field(c, "CreateGuestWindow_08"), "24");
        Click(c, "AppSettingsWindow_12");
        c.Check("코어를 더 늘리면", "시작하지 못한다고 막음", $"요청 {Requests(c).Count}건", HasText(c, "HostLimit_TooManyCores", 24, 16) && Requests(c).Count == 0);
        Type(c, Field(c, "CreateGuestWindow_08"), "20");
        FakeConfig(c, 100, "cores=6");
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

    private static string Notice(CheckContext c) => Visible<NoticeBar>(c).FirstOrDefault()?.Text ?? string.Empty;

    // ---------------------------------------------------------------- 설정을 읽지 못한 간편 설정

    private static async Task UnreadAsync(CheckContext c)
    {
        TextBox Cores() => Field(c, "CreateGuestWindow_08");
        Button Save() => Visible<Button>(c).First(b => LabelOf(b) == L.T("AppSettingsWindow_12"));
        void ReadAgain() // 저절로 다시 읽는 차례처럼 — 이 화면으로 돌아올 때도 읽는다
        {
            c.Fake("config_denied=0");
            Click(c, "GuestHardware_All");
            Click(c, "GuestHardware_Quick");
            c.WaitFor(() => Cores().Text == "8");
        }

        c.Fake("config_denied=101");
        await OpenAsync(c, 101, "hardware");
        Click(c, "GuestHardware_Quick");
        c.WaitFor(() => Shows(c, "VM.Audit"));
        Type(c, Cores(), "6");
        ClearRequests(c);
        ClickAt(c, Save());
        c.Shot("unread");
        c.Check("설정을 읽지 못함", "까닭을 보이고 [저장]이 꺼짐 — 빈 칸으로 네트워크를 덮어쓰지 않음", $"저장 {Save().IsEnabled}, 물음 {AppServices.Dialogs.IsDialogOpen}, 요청 {Requests(c).Count}건",
            Shows(c, "VM.Audit") && !Save().IsEnabled && !AppServices.Dialogs.IsDialogOpen && Requests(c).Count == 0);
        ReadAgain();
        c.Check("서버가 다시 답하면", "칸이 채워지고 저장할 수 있음", $"코어 {Cores().Text}, 저장 {Save().IsEnabled}", Cores().Text == "8" && Save().IsEnabled);

        // 저장은 됐는데 다시 읽지 못함 — 적은 값이 저장하지 않은 변경으로 남지 않는다
        Type(c, Cores(), "6");
        Field(c, "CreateGuestWindow_09").Text = string.Empty;
        c.Fake("config_denied=101");
        Click(c, "AppSettingsWindow_12");
        Confirm(c);
        c.WaitFor(() => Shows(c, "VM.Audit"));
        var sent = Text(Requests(c).Single());
        var closed = !Save().IsEnabled;
        ReadAgain();
        c.Check("저장한 뒤 읽지 못함", "바꾼 것만 보내고(비운 칸은 delete), 다시 읽을 때까지 [저장]이 꺼짐", $"{sent} · 읽기 전 [저장] 꺼짐 {closed} · 코어 {Cores().Text}",
            closed && sent.EndsWith("/101/config cores=6 delete=memory digest=aaa") && Cores().Text == "8" && Save().IsEnabled);
        await BackAsync(c);
    }

    // ---------------------------------------------------------------- 옵션·Cloud-Init

    private static async Task OptionsAsync(CheckContext c)
    {
        // 차례가 뜻이 있는 칸 — 차례만 바꿔도 확인 창에 앞뒤가 보인다
        async Task OrderTagsAsync(string by)
        {
            c.Fake($"tag_ordering={by}");
            await c.Wait(GuestTags.LoadAsync(c.Session.Api)); // 접속할 때 읽어 두는 값
        }

        await OrderTagsAsync("config");
        FakeConfig(c, 100, "boot=cn"); // 옛 형식(디스크 → 네트워크)
        FakeConfig(c, 100, "bootdisk=scsi0");
        await OpenAsync(c, 100, "options");
        Edit(c, "MainWindow_23");
        MoveSecondUp(c);
        c.Shot("options-tags");
        var (asked, sent) = Saved(c);
        c.Check("태그의 차례만 바꿈", "확인 창에 앞뒤가 보임", $"{asked} → {sent}",
            asked.EndsWith($"{L.T("MainWindow_23")}: web, prod → prod, web") && sent.Contains("tags=prod;web"));
        Edit(c, "GuestSettingsWindow_09");
        MoveSecondUp(c);
        (asked, sent) = Saved(c);
        c.Check("부팅 순서를 바꿈", "옛 형식도 장치 이름으로 앞뒤가 보임", $"{asked} → {sent}",
            asked.EndsWith($"{L.T("GuestSettingsWindow_09")}: scsi0, net0 → net0, scsi0") && sent.Contains("boot=order=net0;scsi0"));
        await BackAsync(c);
        FakeConfig(c, 100, "tags=web;prod");
        await OrderTagsAsync("alphabetical");

        // Cloud-Init 비밀번호 — 서버는 가린 값만 준다
        FakeConfig(c, 100, "ide3=local-lvm:vm-100-cloudinit,media=cdrom");
        FakeConfig(c, 100, "cipassword=**********");
        FakeConfig(c, 100, "ipconfig0=ip=dhcp");
        c.Fake($"vmid=100&net0={Uri.EscapeDataString("virtio=BC:24:11:AA:BB:CC,bridge=vmbr1")}&ipconfig0=ip%3D10.0.0.9%2F24", "pending");
        await OpenAsync(c, 100, "cloudinit");
        ClearRequests(c);
        Edit(c, "CloudInit_Password");
        c.Shot("options-password");
        Click(c, "Common_Ok");
        c.WaitFor(() => !AppServices.Dialogs.IsSheetOpen);
        c.Check("비밀번호를 비워 둠", "묻지도 보내지도 않음", $"물음 {AppServices.Dialogs.IsDialogOpen}, 요청 {Requests(c).Count}건",
            !AppServices.Dialogs.IsDialogOpen && Requests(c).Count == 0);
        Edit(c, "CloudInit_Password");
        Type(c, Field(c, "CloudInit_Password"), "secret");
        (asked, sent) = Saved(c);
        c.Check("새 비밀번호", "값은 가리고 적었다고만", $"{asked} → {sent}",
            asked.EndsWith($"{L.T("CloudInit_Password")}: {L.T("FormChange_Entered")}") && sent.Contains("cipassword=secret"));
        Edit(c, "CloudInit_Password");
        ClickAt(c, CheckBoxOf(c, "CloudInit_PasswordClear"));
        c.Shot("options-password-clear");
        (asked, sent) = Saved(c);
        c.Check("[비밀번호 지우기]", "지운다고 묻고 지움", $"{asked} → {sent}",
            asked.EndsWith($"{L.T("CloudInit_PasswordClear")}: {L.T("FormChange_On")}") && sent.Contains("delete=cipassword"));

        // 네트워크 카드의 변경도 재부팅을 기다린다 — IP 줄에서 되돌리는 것은 IP 뿐이다
        ClearRequests(c);
        if (c.Desktop) SelectRow(c, "(net0)");
        else TextBlocks(c).First(t => t.Text?.Contains("(net0)") == true).RaiseEvent(new ContextRequestedEventArgs()); // 길게 누름
        c.Pump(400);
        Click(c, "OptionsTab_Revert");
        Confirm(c);
        c.WaitFor(() => Requests(c).Count > 0);
        c.Pump(500);
        c.Check("IP 되돌리기", "네트워크 카드의 변경은 두고 IP 만", Text(Requests(c).Single()), Requests(c).Single()["revert"] == "ipconfig0");
        await BackAsync(c);
    }

    /// <summary>옵션 한 줄을 고치는 창을 연다 — 휴대폰은 줄을 누르면 바로 열린다.</summary>
    private static void Edit(CheckContext c, string labelKey)
    {
        SelectRow(c, L.T(labelKey));
        if (c.Desktop) Click(c, "Action_Edit");
        c.WaitFor(() => AppServices.Dialogs.Sheet is FormSheet);
        c.Pump(200);
    }

    /// <summary>차례를 정하는 칸에서 둘째를 맨 위로.</summary>
    private static void MoveSecondUp(CheckContext c) =>
        ClickAt(c, Visible<Button>(c).Where(b => ToolTip.GetTip(b) as string == L.T("BootOrder_Up")).ElementAt(1));

    /// <summary>창의 값을 보낸다 — 확인 창의 글과 보낸 요청.</summary>
    private static (string Asked, string Sent) Saved(CheckContext c)
    {
        ClearRequests(c);
        Click(c, "Common_Ok");
        c.WaitFor(() => AppServices.Dialogs.Current is not null);
        var asked = AppServices.Dialogs.Current!.Message;
        Confirm(c);
        c.WaitFor(() => !AppServices.Dialogs.IsSheetOpen);
        c.Pump(800);
        return (asked.ReplaceLineEndings(" "), Text(Requests(c).Single()));
    }

    // ---------------------------------------------------------------- 관리 창 머리글

    private static async Task HeaderAsync(CheckContext c)
    {
        if (!c.Desktop) return; // 휴대폰에는 관리 창이 없다(상세 화면이 전원·콘솔을 둔다)

        await OpenAsync(c, 100, "summary");
        c.WaitFor(() => HeaderButtons(c).Count > 0);
        c.Shot("header-running");
        c.Check("켜진 게스트", "종료·재부팅·콘솔·전원", string.Join(" · ", HeaderButtons(c)),
            HeaderButtons(c).SequenceEqual([L.T("GuestPower_Shutdown"), L.T("GuestPower_Reboot"), L.T("GuestTab_Console"), L.T("Guest_Power")]));

        var menu = Visible<ListBox>(c).First(list => list.Classes.Contains("nav")).FindAncestorOfType<ScrollViewer>()!;
        var top = menu.TranslatePoint(default, c.Window)!.Value.Y;
        ClearRequests(c);
        Click(c, "GuestPower_Shutdown");
        c.WaitFor(() => AppServices.Dialogs.Current is not null);
        c.Shot("header-confirm");
        Confirm(c);
        c.WaitFor(() => HeaderButtons(c).Contains(L.T("GuestPower_Start")), 15000);
        c.Shot("header-stopped");
        c.Check("종료", "상태와 단추가 바뀜", string.Join(" · ", HeaderButtons(c)) + " / " + Text(Requests(c).Single()),
            HasText(c, "Status_Stopped") && HeaderButtons(c)[0] == L.T("GuestPower_Start") && Requests(c).Single()["path"].EndsWith("/100/status/shutdown"));
        var (moved, task) = (menu.TranslatePoint(default, c.Window)!.Value.Y, CenterOf(c, Tip(c, "Guest2_TaskLog")).Y);
        c.Check("작업을 걸면", "메뉴는 제자리, 작업은 메뉴 아래에", $"메뉴 {top:0} → {moved:0} · 작업 {task:0}",
            Math.Abs(moved - top) < 3 && task > moved + menu.Bounds.Height);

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
        c.WaitFor(() => c.Nav.CurrentPage?.Header as string == L.T("Sftp_Connect"));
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
        c.WaitFor(() => Notes(c).Contains("운영팀"));
        c.Shot("summary-notes");
        c.Check("요약의 메모", "HTML 은 글과 제목만, 나머지는 그대로", Notes(c).Replace("\n", " / "), Notes(c) == "Web\n\n접속: http://10.0.0.10\n담당: 운영팀");
        c.Check("태그 색", "데이터센터에서 정한 prod 만 그 색", string.Join(" · ", Tags(c)), Tags(c).SequenceEqual(["prod #ff6a1b9a", "web #ffd95a5a"]));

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

    private static string Notes(CheckContext c) => string.Join("\n\n", Visible<MarkdownView>(c)
        .SelectMany(memo => memo.GetVisualDescendants().OfType<TextBlock>()).Select(t => AutomationProperties.GetName(t) ?? t.Text));

    /// <summary>요약의 태그 칩 — "이름 #배경색".</summary>
    private static List<string> Tags(CheckContext c) => Visible<SummaryTab>(c).SelectMany(s => s.GetVisualDescendants().OfType<TagList>())
        .SelectMany(tags => tags.GetVisualDescendants().OfType<Border>())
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
        var raw = TextBlocks(c).Select(t => t.Text ?? "").FirstOrDefault(t => Regex.IsMatch(t, @"\b1\d{9}\b"));
        c.Check("스냅숏의 생성 시각", "유닉스 초가 아니라 날짜", raw ?? "날짜", raw is null);

        SelectRow(c, "weekly-2026-10");
        NodeChecks.TableAction(c, "Gs_SnapshotConfig");
        c.WaitFor(() => Shows(c, L.T("Hw_Usb", "usb0")));
        c.Pump(400);
        c.Shot("snapshots-config");
        var then = c.Desktop ? NodeChecks.RowTexts(c, L.T("Hw_Memory"), L.T("Hw_Usb", "usb0")).Select(row => string.Join(" | ", row)).ToList()
            : [NodeChecks.CardText(c, L.T("Hw_Memory")), NodeChecks.CardText(c, L.T("Hw_Usb", "usb0"))];
        c.Check("당시 설정", "지금과 다른 것에는 지금 값도 — 메모리 · 나중에 붙인 USB, 스냅숏의 정보는 뺌", string.Join(" / ", then),
            then[0].Contains("2.00 GiB") && then.Count == 2 && then[0].Contains(L.T("Gs_SnapshotNow", "").Trim()) && then[1].Contains(L.T("Common_None")) && then[1].Contains("host=1234:5678")
            && !Shows(c, "runningmachine") && !Shows(c, "snaptime"));
        await BackAsync(c);

        ClearRequests(c);
        SelectRow(c, "weekly-2026-10");
        Click(c, "Snapshot_Rollback");
        c.WaitFor(() => AppServices.Dialogs.Current is not null);
        c.Shot("snapshots-rollback-ram");
        var asked = AppServices.Dialogs.Current!;
        c.Check("되돌리기 단추(RAM 포함)", "붉은 [되돌리기]", $"{asked.ConfirmText} · 붉음 {asked.IsDestructive}", asked.IsDestructive && asked.ConfirmText == L.T("Snapshot_Rollback"));
        Confirm(c);
        c.WaitFor(() => Tree(c).FirstOrDefault()?.Contains('←') == true, 15000);
        c.Check("되돌리기(RAM 포함)", "한 번만 묻고 지금 위치가 바뀜", Text(Requests(c).Single()),
            Requests(c).Single()["path"].EndsWith("/snapshot/weekly-2026-10/rollback") && Tree(c)[0].Contains('←'));

        Click(c, "SnapshotDialog_08");
        c.WaitFor(() => AppServices.Dialogs.IsSheetOpen);
        c.Shot("snapshots-new");
        Click(c, "Common_Ok"); // 이름을 적은 창이 확인을 대신한다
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
            TextBlocks(c).Any(t => t.Text?.Contains(L.T("Snapshot_RollbackText", "before-upgrade", "100 web-01")) == true) && CheckBoxOf(c, "Snapshot_RollbackStart").IsChecked == true);
        c.Check("되돌리기 단추", "RAM 이 없어도 붉은 [되돌리기]", $"{SubmitButton().Content} · 붉음 {SubmitButton().Classes.Contains("destructive")}",
            SubmitButton().Content as string == L.T("Snapshot_Rollback") && SubmitButton().Classes.Contains("destructive"));
        Submit(c);
        c.WaitFor(() => Tree(c).Count == 3 && Tree(c)[1].Contains('←'), 15000);
        c.Check("되돌리기", "start=1", Text(Requests(c).Single()), Requests(c).Single()["start"] == "1" && Tree(c)[1].Contains('←'));

        SelectRow(c, "snap-");
        Click(c, "Common_Delete");
        Confirm(c);
        c.WaitFor(() => Tree(c).Count == 2, 15000);
        c.Check("스냅숏 삭제", "목록에서 빠짐", string.Join(" | ", Tree(c)), Tree(c).Count == 2);

        c.Fake("guest_task_fail=qmsnapshot&guest_task_ms=1500"); // 작업을 묻는 때와 어긋나게 끝난다
        var failed = Make();
        c.Shot("snapshots-failed");
        c.Check("스냅숏을 만들지 못함", "까닭이 실패 색으로", failed, failed == "Error:" + L.T("TableTab_ActionFailed", "ERROR: unexpected status"));
        c.Fake("guest_task_fail=none&guest_task_warn=qmsnapshot&guest_task_ms=1500");
        var warned = Make();
        c.Shot("snapshots-warned");
        c.Check("경고와 함께 만들어짐", "실패가 아니라 완료(경고 1개)", warned, warned.StartsWith("Warning:") && warned.EndsWith(L.T("Task_DoneWithWarnings", "", 1)));
        c.Fake("guest_task_warn=none&guest_task_ms=600");
        await BackAsync(c);

        if (!c.Desktop)
        {
            await OpenActionsAsync(c, 100);
            c.WaitFor(() => Shows(c, "before-upgrade"));
            ClearRequests(c);
            ClickAt(c, Visible<Button>(c).First(b => b.DataContext is PveSnapshot { Name: "before-upgrade" } && ToolTip.GetTip(b) as string == L.T("Snapshot_Rollback")));
            c.WaitFor(() => AppServices.Dialogs.IsSheetOpen || AppServices.Dialogs.Current is not null);
            c.Shot("snapshots-card-rollback");
            c.Check("상세 카드의 되돌리기", "스냅숏 화면과 같은 창 — 켜져 있으면 다시 켬", "",
                AppServices.Dialogs.IsSheetOpen && CheckBoxOf(c, "Snapshot_RollbackStart").IsChecked == true);
            Submit(c);
            c.WaitFor(() => Requests(c).Count > 0 && Guest(c, 100).RunningTask is null, 15000);
            c.Check("카드에서 되돌림", "start=1", Text(Requests(c).Single()), Requests(c).Single()["start"] == "1");
            await BackAsync(c);
        }

        string Make()
        {
            Click(c, "SnapshotDialog_08");
            c.WaitFor(() => AppServices.Dialogs.IsSheetOpen);
            Click(c, "Common_Ok");
            c.WaitFor(() => !AppServices.Dialogs.IsSheetOpen && LookChecks.Results(c).Count > 0, 15000);
            return string.Join(" ", LookChecks.Results(c));
        }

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
        c.WaitFor(() => Shows(c, L.T("Guest2_BackupRunning")));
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
        var storages = Combo(c, "CloneWindow_09").Items.Select(i => $"{i}").ToList();
        c.Check("대상 저장소", "디스크를 담을 수 있는 것만", string.Join(", ", storages), storages.Count == 2 && storages[1].StartsWith("local-lvm"));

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

    /// <summary>스냅숏에서 연 복제 — 목록을 읽지 못하거나 늦어도 그 시점으로, 적은 번호 그대로.</summary>
    private static async Task CloneFromAsync(CheckContext c)
    {
        c.Fake("guest_pools_down=1&guest_nextid_ms=1500&guest_task_warn=qmclone");
        var (asked, sent) = await StartAsync(777, 3000);
        c.Check("풀 목록을 읽지 못함", "고른 시점과 적은 번호로 복제하고, 보내기 전에 둘을 보임", $"{asked} → {sent}",
            asked.Contains($"{L.T("CloneWindow_03")}: 777") && asked.Contains($"{L.T("Bk_CloneFrom")}: before-upgrade") && sent.Contains("newid=777") && sent.Contains("snapname=before-upgrade"));
        var done = L.T("Task_DoneWithWarnings", L.T("Guest2_Cloned", 777), 1);
        c.WaitFor(() => Shows(c, done), 15000);
        c.Shot("clone-warned");
        c.Check("경고와 함께 끝난 복제", "됐다고 알리고 [닫기]만 남음", string.Join(" ", LookChecks.Results(c)),
            Shows(c, done) && Visible<Button>(c).All(b => LabelOf(b) != L.T("CloneWindow_11")));
        await BackAsync(c);

        c.Fake("guest_pools_down=0&guest_snapshots_ms=3000&guest_nextid_ms=0&guest_task_warn=none");
        (asked, sent) = await StartAsync(778, 0);
        c.Check("스냅숏 목록이 오기 전에 시작", "고른 시점으로 복제", $"{asked} → {sent}",
            asked.Contains($"{L.T("Bk_CloneFrom")}: before-upgrade") && sent.Contains("newid=778") && sent.Contains("snapname=before-upgrade"));
        c.WaitFor(() => HasText(c, "Guest2_Cloned", 778), 15000);
        c.Fake("guest_snapshots_ms=0");
        await BackAsync(c);

        async Task<(string Asked, string Sent)> StartAsync(int id, int wait)
        {
            await c.Wait(AppServices.Navigator.PushViewAsync(L.T("CloneWindow_01"), new CloneWindow(c.Session.Api, Guest(c, 100), "before-upgrade")));
            Type(c, Field(c, "CloneWindow_03"), $"{id}");
            c.Pump(wait);
            ClearRequests(c);
            Click(c, "CloneWindow_11");
            c.WaitFor(() => AppServices.Dialogs.Current is not null);
            c.Pump(300);
            c.Shot("clone-from-" + id);
            var asked = AppServices.Dialogs.Current!.Message.Replace("\n", " / ");
            Confirm(c);
            c.WaitFor(() => Requests(c).Count > 0);
            return (asked, Text(Requests(c).Single()));
        }
    }

    // ---------------------------------------------------------------- 안 쓰는 디스크 지우기

    private static async Task UnlinkAsync(CheckContext c)
    {
        await OpenActionsAsync(c, 100);
        Open();
        FakeConfig(c, 100, "unused0=local-lvm:vm-100-disk-77"); // 다른 곳에서 붙이고 떼어 같은 번호에 다른 디스크가 들었다
        FakeConfig(c, 100, "digest=abd");
        Submit(c);
        c.WaitFor(() => SheetErrors(c).Count > 0 || !AppServices.Dialogs.IsSheetOpen);
        c.Pump(300);
        c.Shot("unlink-outdated");
        c.Check("고른 뒤 바뀐 디스크", "이름은 받고, 지우지 않고 알림", $"{SheetError(c)} · {string.Join(" / ", Requests(c).Select(Text))}",
            SheetError(c) == L.T("FormDialog_Outdated") && Requests(c).All(r => r.ContainsKey("digest")));
        Click(c, "Common_Cancel");
        c.WaitFor(() => Shows(c, L.T("Digest_Changed")) || AppServices.Dialogs.Current is not null);
        c.Pump(300);
        c.Shot("unlink-closed");
        c.Check("닫은 뒤", "서버의 영어 대신, 바뀌어서 하지 않았다고 알림", AppServices.Dialogs.Current?.Message ?? string.Join(" ", LookChecks.Results(c)),
            Shows(c, L.T("Digest_Changed")) || AppServices.Dialogs.Current?.Message == L.T("Digest_Changed"));
        while (AppServices.Dialogs.HandleBack()) c.Pump(300);

        Open();
        Submit(c);
        c.WaitFor(() => Requests(c).Count > 0 && !AppServices.Dialogs.IsSheetOpen);
        c.Pump(800);
        c.Shot("unlink-done");
        var sent = Requests(c).Single();
        c.Check("지우기", "고른 것만, 창을 열 때 읽은 digest 와 함께", Text(sent),
            sent["path"].EndsWith("/qemu/100/config") && sent.GetValueOrDefault("delete") == "unused0" && sent.GetValueOrDefault("digest") == "abd");
        FakeConfig(c, 100, "unused0=local-lvm:vm-100-disk-3");
        FakeConfig(c, 100, "digest=abc");
        await BackAsync(c);

        void Open()
        {
            Act(c, "GuestLife_UnlinkUnused");
            c.WaitFor(() => AppServices.Dialogs.IsSheetOpen);
            ClickAt(c, Visible<CheckBox>(c).First(b => (b.Content as string)?.StartsWith("unused0") == true));
            Type(c, Field(c, AskName("web-01")), "web-01");
            ClearRequests(c);
        }
    }

    // ---------------------------------------------------------------- 템플릿 변환

    private static async Task TemplateAsync(CheckContext c)
    {
        c.Fake("vmid=104&node=pve1&type=qemu&name=mail", "add-guest");
        await c.Wait(c.Cluster.RefreshAsync(false));
        await OpenActionsAsync(c, 104);
        bool Told() => HasText(c, "GuestLife_Templated") || AppServices.Dialogs.ToastText == L.T("GuestLife_Templated");

        c.Fake("guest_task_ms=2000&guest_task_fail=qmtemplate");
        Act(c, "GuestLife_Template");
        c.WaitFor(() => AppServices.Dialogs.Current is not null);
        c.Shot("template-confirm");
        var asked = AppServices.Dialogs.Current!;
        c.Check("템플릿으로 바꾸기 전", "어느 게스트인지와 붉은 단추", $"{asked.Message} [{asked.ConfirmText}] · 붉음 {asked.IsDestructive}",
            asked.IsDestructive && asked.ConfirmText == L.T("GuestLife_Template") && asked.Message.Contains("104 mail"));
        Confirm(c);
        c.Pump(1000);
        c.Shot("template-running");
        var early = Told();
        c.WaitFor(() => AppServices.Dialogs.Notices.Count > 0, 15000);
        c.Pump(500);
        c.Shot("template-failed");
        c.Check("템플릿으로 바꾸지 못함", "끝까지 기다려 까닭을 알리고, 바꿨다고 하지 않음", $"끝나기 전 {early}, 끝난 뒤 {Told()}, 알림 {AppServices.Dialogs.Notices.Count}",
            !early && !Told() && AppServices.Dialogs.Notices.Count > 0 && !Guest(c, 104).IsTemplate);

        c.Fake("guest_task_ms=600&guest_task_fail=none");
        Act(c, "GuestLife_Template");
        Confirm(c);
        c.WaitFor(() => Told() && Guest(c, 104).IsTemplate, 15000);
        c.Shot("template-done");
        c.Check("템플릿 변환", "바뀐 뒤에 알림", $"{Told()}, 템플릿 {Guest(c, 104).IsTemplate}", Told() && Guest(c, 104).IsTemplate);
        await BackAsync(c);
        await OpenActionsAsync(c, 104);
        c.Shot("template-actions");
        var offered = Visible<Button>(c).Select(LabelOf)
            .Concat(Visible<Button>(c).Select(b => b.Flyout).OfType<MenuFlyout>().SelectMany(menu => menu.Items.OfType<MenuItem>()).Select(i => i.Header as string)).ToList();
        c.Check("템플릿의 작업", "삭제는 있고, 다시 바꾸기와 에이전트는 없음", string.Join(" · ", offered.Where(label => label?.Length > 0)),
            offered.Contains(L.T("GuestLife_Delete")) && !offered.Contains(L.T("GuestLife_Template")) && !offered.Contains(L.T("GuestLife_AgentMenu")));
        await BackAsync(c);

        c.Fake("vmid=300&node=pve1&type=lxc&name=cache", "add-guest");
        await c.Wait(c.Cluster.RefreshAsync(false));
        await OpenActionsAsync(c, 300);
        var notices = AppServices.Dialogs.Notices.Count;
        Act(c, "GuestLife_Template");
        Confirm(c);
        c.WaitFor(() => Guest(c, 300).IsTemplate);
        c.Pump(300);
        c.Shot("template-ct");
        c.Check("CT 템플릿 변환", "작업 없이 바로 바뀌고, 휴대폰의 관리 목록에서 스냅숏이 빠짐", $"템플릿 {Guest(c, 300).IsTemplate}",
            Guest(c, 300).IsTemplate && AppServices.Dialogs.Notices.Count == notices && (c.Desktop || !HasText(c, "GuestTab_Snapshots")));
        await BackAsync(c);
    }

    /// <summary>템플릿 변환·삭제가 있는 화면 — 휴대폰은 상세 화면의 "관리" 목록에 있다.</summary>
    private static async Task OpenActionsAsync(CheckContext c, int vmid)
    {
        if (c.Desktop)
        {
            await OpenAsync(c, vmid, "summary");
            return;
        }

        await c.Wait(AppServices.Navigator.PushAsync(new GuestDetailViewModel(c.Session, Guest(c, vmid))));
        c.Pump(800);
    }

    internal static void Act(CheckContext c, string labelKey)
    {
        if (c.Desktop) ClickMenu(c, "GuestLife_MoreMenu", labelKey);
        else Click(c, labelKey);
    }

    private static async Task MigrateAsync(CheckContext c)
    {
        c.Fake("guest=200&source=pve2&target=pve1", "replication/101-0");
        await OpenAsync(c, 200, c.Desktop ? "replication" : "summary");
        if (c.Desktop) OpenNavTab(c, "GuestTab_Summary");
        ClearRequests(c);
        Click(c, "GuestLife_Migrate");
        c.WaitFor(() => AppServices.Dialogs.IsSheetOpen);
        c.Pump(300);
        var label = LabelOf(SubmitButton());
        if (c.Desktop) c.Window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None); // 고르는 칸에 있어도 Enter 는 주 단추
        else Submit(c);
        c.WaitFor(() => TextBlocks(c).Any(t => t.Text == L.T("Guest2_TaskRunning", TaskTypes.Name("vzmigrate"))));
        c.Window.KeyReleaseQwerty(PhysicalKey.Enter, RawInputModifiers.None);
        c.Shot("migrate-running");
        c.WaitFor(() => HasText(c, "Hw_TaskDone"), 15000);
        c.WaitFor(() => Guest(c, 200).Node == "pve1", 15000);
        c.Shot("migrate-done");
        c.Check("이전", "[이전]을 누르면 다시 묻지 않고 보내며, 끝까지 기다려 결과를 보이고 새 노드로 바뀜", $"[{label}] {Text(Requests(c).Single())} → {Guest(c, 200).Node}",
            label == L.T("GuestLife_Migrate") && Requests(c).Single()["target"] == "pve1" && Guest(c, 200).Node == "pve1");
        if (c.Desktop) // 이전하기 전에 연 탭
        {
            c.Fake("source=pve1&target=pve2", "replication/101-0"); // 서버는 이전한 뒤 방향을 뒤집는다
            OpenTab(c, "DcTab_Replication"); // 태블릿은 메뉴가 길어 화면 밖에 있다
            SelectRow(c, "101-0");
            ClearRequests(c);
            Click(c, "NodeReplication_RunNow");
            Confirm(c);
            c.WaitFor(() => Requests(c).Count > 0);
            c.Shot("migrate-replication");
            c.Check("이전한 뒤의 복제 탭", "새 노드에 물음", Text(Requests(c).Single()), Requests(c).Single()["path"] == "/nodes/pve1/replication/101-0/schedule_now");
        }

        await BackAsync(c);
    }

    // ---------------------------------------------------------------- 삭제

    private static async Task DeleteAsync(CheckContext c)
    {
        var pages = c.Nav.NavigationStack.Count;
        await OpenActionsAsync(c, 101);
        ClearRequests(c);
        Act(c, "GuestLife_Delete");
        c.WaitFor(() => AppServices.Dialogs.Current is not null);
        c.Shot("delete-stop-first");
        c.Check("켜진 게스트 삭제", "먼저 끄고 지울지 물음", AppServices.Dialogs.Current?.Message ?? string.Empty,
            AppServices.Dialogs.Current?.Message.Contains("db-01") == true && Requests(c).Count == 0);
        Confirm(c);
        c.WaitFor(() => FieldOrNull(c, AskName("db-01")) is not null);
        Type(c, Field(c, AskName("db-01")), "db");
        Submit(c);
        c.Shot("delete-name");
        c.Check("삭제 창의 단추", "[확인] 대신 붉은 [삭제]", $"{SubmitButton().Content} · 붉음 {SubmitButton().Classes.Contains("destructive")}",
            SubmitButton().Content as string == L.T("Action_Delete") && SubmitButton().Classes.Contains("destructive"));
        c.Check("이름 확인", "다르면 아무것도 보내지 않음", $"요청 {Requests(c).Count}건 · {SheetError(c)}", Requests(c).Count == 0 && SheetError(c).Contains("db-01"));

        // 정지하지 못하면 지우지 않는다
        c.Fake("power_fail=101");
        Type(c, Field(c, AskName("db-01")), "db-01");
        Submit(c);
        c.WaitFor(() => TextBlocks(c).Any(t => t.Text?.Contains("timeout") == true), 15000);
        c.Shot("delete-stop-failed");
        c.Check("정지 실패", "까닭을 보이고 삭제는 보내지 않음", string.Join(" → ", Requests(c).Select(Text)),
            Requests(c).Single()["path"].EndsWith("/101/status/stop"));
        c.Fake("power_fail=none&stop_warn=101");

        // 창이 남아 있어 그대로 다시 누르면 된다. 경고와 함께 꺼져도 이어서 지운다
        ClearRequests(c);
        Submit(c);
        c.WaitFor(() => Requests(c).Count == 2, 15000);
        var sent = Requests(c);
        c.Check("끄고 삭제", "정지 → 삭제(고르지 않은 purge·남은 디스크는 0)", string.Join(" → ", sent.Select(Text)),
            sent.Count == 2 && sent[0]["path"].EndsWith("/101/status/stop") && sent[1]["method"] == "DELETE" && sent[1]["path"].EndsWith("/qemu/101")
            && sent[1]["purge"] == "0" && sent[1]["destroy-unreferenced-disks"] == "0");
        c.WaitFor(() => c.Nav.NavigationStack.Count == pages, 15000);
        c.Fake("stop_warn=none");
        c.Shot("delete-done");
        c.Check("삭제한 뒤", "그 게스트의 화면에서 나옴", $"쌓인 화면 {pages} → {c.Nav.NavigationStack.Count}", c.Nav.NavigationStack.Count == pages);

        c.Fake("vmid=160&node=pve1&type=qemu&name=old", "add-guest");
        await c.Wait(c.Cluster.RefreshAsync(false));
        await OpenActionsAsync(c, 160);
        c.Fake("guest_task_warn=qmdestroy");
        Act(c, "GuestLife_Delete");
        c.WaitFor(() => FieldOrNull(c, AskName("old")) is not null);
        Type(c, Field(c, AskName("old")), "old");
        Submit(c);
        c.WaitFor(() => c.Nav.NavigationStack.Count == pages, 6000);
        c.Shot("delete-warned");
        c.Check("경고와 함께 지워지면", "그래도 그 게스트의 화면에서 나옴", $"쌓인 화면 {pages} → {c.Nav.NavigationStack.Count}", c.Nav.NavigationStack.Count == pages);
        c.Fake("guest_task_warn=none");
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
        c.WaitFor(() => FieldOrNull(c, AskName("web-01")) is not null);
        Type(c, Field(c, AskName("web-01")), "100");
        Submit(c);
        c.Shot("restore-overwrite");
        c.Check("덮어쓰기 창의 단추", "하는 일이 적힘", $"{SubmitButton().Content}", SubmitButton().Content as string == L.T("Guest2_Overwrite"));
        c.Check("덮어쓰기 확인", "이름이 다르면 진행하지 않음", $"요청 {Requests(c).Count}건 · {SheetError(c)}",
            Requests(c).Count == 0 && SheetError(c).Contains("web-01"));
        Type(c, Field(c, AskName("web-01")), "web-01");
        Submit(c);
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
        OpenRestore(c, "150 · ");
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
        CancelPage(c);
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
        c.WaitFor(() => Field(c, "DeviceTable_Iso").Text?.EndsWith("alpine.iso") == true, 15000);
        c.Shot("wizard-downloaded");
        c.Check("ISO 받기", "받은 파일을 고른 채 이어서 입력", $"{Text(Requests(c).Single())} → {Field(c, "DeviceTable_Iso").Text}",
            Requests(c).Single()["content"] == "iso" && Field(c, "DeviceTable_Iso").Text == "local:iso/alpine.iso");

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
        ClearRequests(c);
        if (c.Desktop)
        {
            // 누르고 있는 Enter 는 되풀이해 들어온다
            for (var i = 0; i < 4; i++)
            {
                c.Window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
                c.Pump(300);
            }

            c.Window.KeyReleaseQwerty(PhysicalKey.Enter, RawInputModifiers.None);
            c.Shot("wizard-held-enter");
            c.Check("Enter 를 누르고 있기", "다음 단계로 한 번만", $"{Step(c)} · 보낸 것 {Requests(c).Count}", Step(c) == L.T("Wz_Memory") && Requests(c).Count == 0);
        }

        NextTo(c, "Wz_Confirm");
        Click(c, "Wizard_Finish");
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
        c.WaitFor(() => TextBlocks(c).Any(t => t.Text == "debian-13-standard"));
        SelectRow(c, "debian-13-standard");
        Click(c, "FileRestore_Download");
        Confirm(c);
        c.WaitFor(() => Field(c, "Wz_Template").Text is { Length: > 0 }, 15000);
        c.Shot("wizard-template");
        c.Check("공식 템플릿 받기", "받은 템플릿을 고름", $"{Text(Requests(c).Single())} → {Field(c, "Wz_Template").Text}",
            Field(c, "Wz_Template").Text!.Contains(Requests(c).Single()["template"]));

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
        c.WaitFor(() => TextBlocks(c).Any(t => t.Text?.Contains("unexpected status") == true), 15000);
        c.Shot("wizard-failed");
        c.Check("만들기 실패", "복사할 수 있는 까닭을 보이고 입력은 남음", Step(c), Step(c) == L.T("Wz_Confirm") && TextBlocks(c).First(t => t.Text?.Contains("unexpected status") == true) is SelectableTextBlock);
        c.Fake("guest_task_fail=none");
        ClearRequests(c);
        Click(c, "Wizard_Finish");
        c.WaitFor(() => c.Nav.CurrentPage?.Header as string == "121 · ct-01", 15000);
        sent = Requests(c).Single();
        c.Check("CT 만들기", "입력한 값을 보내고 만든 게스트를 엶", $"net0={sent["net0"]} nameserver={sent["nameserver"]} → {c.Nav.CurrentPage?.Header}",
            sent["path"] == "/nodes/pve2/lxc" && sent["vmid"] == "121" && sent["net0"].Contains("ip=192.168.1.10/24,gw=192.168.1.1")
            && sent["nameserver"] == "1.1.1.1 8.8.8.8" && c.Nav.CurrentPage?.Header as string == "121 · ct-01");
        await BackAsync(c);
        c.Fake("guest_no_files=0");
    }

    internal static async Task OpenWizardAsync(CheckContext c, string id)
    {
        await c.Wait(FeatureRegistry.ClusterFeatures.First(f => f.Id == id).Run(c.Session));
        c.WaitFor(() => Visible<TextBox>(c).Any());
        c.Pump(500);
    }

    /// <summary>[다음]을 눌러 그 단계까지 간다.</summary>
    internal static void NextTo(CheckContext c, string stepKey)
    {
        for (var i = 0; i < 8 && Step(c) != L.T(stepKey); i++)
        {
            var before = Step(c);
            Click(c, "Wizard_Next");
            c.WaitFor(() => Step(c) != before, 2000);
        }

        if (Step(c) != L.T(stepKey)) throw new InvalidOperationException($"'{Step(c)}' 단계에서 막힘: {Problems(c)}");
    }

    internal static string Step(CheckContext c) => StepOrNull(c) ?? throw new InvalidOperationException("마법사 화면이 아닙니다");

    private static string? StepOrNull(CheckContext c) => TextBlocks(c).FirstOrDefault(t => t.Classes.Contains("headline"))?.Text;

    /// <summary>칸 아래와 상태 줄에 붉은 글씨로 보이는 문제들.</summary>
    internal static string Problems(CheckContext c) => string.Join(" / ", SheetErrors(c).Distinct());

    private static string Selected(CheckContext c, string labelKey) => (Combo(c, labelKey).SelectedItem as ComboBoxItem)?.Tag as string ?? "";

    // ---------------------------------------------------------------- 공통

    private static string NextId(CheckContext c)
    {
        var next = c.Session.Api.GetNextVmIdAsync();
        c.WaitFor(() => next.IsCompleted);
        return $"{next.Result}";
    }

    /// <summary>관리 창의 탭을 누른다(휴대폰은 목록에서 새 페이지로).</summary>
    private static void OpenNavTab(CheckContext c, string labelKey)
    {
        c.Pump(300);
        if (c.Desktop) OpenTab(c, labelKey);
        else Click(c, labelKey);
        c.Pump(500);
    }
}
