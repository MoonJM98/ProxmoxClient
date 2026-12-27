using System.Text.RegularExpressions;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Input.TextInput;
using Avalonia.Media;
using Avalonia.VisualTree;
using ProxmoxClient.Core.Files;
using ProxmoxClient.Core.Vnc;
using ProxmoxClient.UI.Localization;
using ProxmoxClient.UI.Platform;
using ProxmoxClient.UI.Services;
using ProxmoxClient.UI.ViewModels;
using ProxmoxClient.UI.Views;
using ProxmoxClient.UI.Views.Controls;
using ProxmoxClient.UI.Views.Main;
using ProxmoxClient.UI.Views.Settings;
using static UiSnapshot.Checks.Screen;

namespace UiSnapshot.Checks;

/// <summary>SFTP 설정·내 계정·작업 로그·메모와 휴대폰 카드 — PC·태블릿·휴대폰에서 함께 돈다.</summary>
public static class MobileChecks
{
    public static async Task RunAsync(CheckContext c)
    {
        var home = c.Nav.CurrentPage;
        await SftpDelete(c);
        await Numbers(c);
        Wording(c);
        await Account(c, home);
        await TaskLog(c);
        await Chips(c, home);
        await Memo(c, home);
        if (!c.Desktop)
        {
            await NodeWake(c);
            await Cards(c, home);
            await SnapshotList(c, home);
            await NoticeRoom(c, home);
            await LowSheet(c);
            await Halted(c, home);
            await Titles(c, home);
        }

        await HomeAsync(c, home);
    }

    /// <summary>저장한 접속·계정 삭제 — 묻고, 취소하면 남고, 지우면 기억한 비밀번호도 없어진다.</summary>
    private static async Task SftpDelete(CheckContext c)
    {
        var web = new SftpAccountProfile { Name = "웹 서버 계정", UserName = "deploy", RememberPassword = true };
        var old = new SftpAccountProfile { Name = "예전 계정", UserName = "backup", RememberPassword = true };
        var server = new SftpConnectionProfile { Name = "web-01", Host = "192.168.10.21", AccountId = web.Id };
        var store = new ConsoleSettingsStore();
        await c.Wait(store.UpdateAsync(settings => settings with
        {
            SftpAccounts = new Dictionary<Guid, SftpAccountProfile> { [web.Id] = web, [old.Id] = old },
            SftpConnections = new Dictionary<Guid, SftpConnectionProfile> { [server.Id] = server },
            GuestFileConnections = new Dictionary<string, GuestFileConnection>
            {
                ["pve:100"] = new() { UseSftp = true, SftpProfileId = server.Id }
            }
        }));
        foreach (var account in new[] { web, old }) AppServices.SecretStore.Set(account.CredentialTarget, "secret");
        ConsoleSettings Saved() => store.LoadAsync().GetAwaiter().GetResult();

        await c.Wait(AppServices.Navigator.PushViewAsync(L.T("MainWindow_04"), new AppSettingsPage(c.Session.Settings)));
        c.Pump(500);
        ClickAt(c, Visible<ListBoxItem>(c).First(x => LabelOf(x) == L.T("Settings_Sftp")));
        c.Pump(500);
        Button Delete() => Visible<Button>(c).First(b => b.Content as string == L.T("Sftp_Delete"));

        ClickAt(c, Visible<Button>(c).First(b => b.Content as string == L.T("Sftp_Add")));
        var blocked = !Delete().IsEffectivelyEnabled;
        ClickAt(c, Visible<ListBoxItem>(c).First(i => i.Content is SftpConnectionProfile));
        c.Shot("sftp-connections");
        ClickAt(c, Delete());
        c.Shot("sftp-delete-connection");
        var question = AppServices.Dialogs.Current?.Message;
        AppServices.Dialogs.HandleBack();
        c.Pump(300);
        var kept = Saved().SftpConnections.Count == 1;

        ClickAt(c, SubTab(c, "Sftp_Accounts"));
        ClickAt(c, Visible<ListBoxItem>(c).First(i => i.Content is SftpAccountProfile { Name: "웹 서버 계정" }));
        ClickAt(c, Delete());
        c.Pump(300);
        var inUse = AppServices.Dialogs.Current is null && HasText(c, "Sftp_AccountInUse");
        c.Shot("sftp-account-in-use");
        ClickAt(c, Visible<ListBoxItem>(c).First(i => i.Content is SftpAccountProfile { Name: "예전 계정" }));
        ClickAt(c, Delete());
        c.Shot("sftp-delete-account");
        var accountQuestion = AppServices.Dialogs.Current?.Message;
        Confirm(c);
        c.WaitFor(() => Saved().SftpAccounts.Count == 1);

        ClickAt(c, SubTab(c, "Sftp_Connections"));
        ClickAt(c, Visible<ListBoxItem>(c).First(i => i.Content is SftpConnectionProfile));
        ClickAt(c, Delete());
        Confirm(c);
        c.WaitFor(() => Saved().SftpConnections.Count == 0);
        c.Pump(300);
        c.Shot("sftp-deleted");
        var after = Saved();
        c.Check("SFTP 접속·계정 삭제", "새 항목은 못 누름, 묻고 취소하면 남음, 쓰는 계정은 까닭, 지우면 비밀번호도, 다 지우면 안내",
            $"잠김 {blocked}, 취소 {kept}, 쓰는 계정 {inUse}, '{question?.ReplaceLineEndings(" ")}' / '{accountQuestion}'",
            blocked && kept && inUse && question?.Contains(L.T("Mb_SftpDeleteConnectionGuests", 1)) == true
            && accountQuestion == L.T("Mb_SftpDeleteAccountSecret", old.Name, old.UserName)
            && after.SftpAccounts.Keys.Single() == web.Id && after.GuestFileConnections["pve:100"].SftpProfileId is null
            && AppServices.SecretStore.Get(old.CredentialTarget) is null && AppServices.SecretStore.Get(web.CredentialTarget) is not null
            && HasText(c, "Files_NoSftpConnections"));
        await BackAsync(c);
    }

    /// <summary>숫자 칸 — 숫자 자판이 뜨고, 범위를 벗어나면 그 칸 아래에 알리고 보내지 않는다.</summary>
    private static async Task Numbers(CheckContext c)
    {
        await OpenDatacenterAsync(c, "DcTab_Ha");
        ClickAt(c, Visible<Control>(c).Last(x => x is ListBoxItem or RadioButton && LabelOf(x) == L.T("DcHa_Resources"))); // 영어는 왼쪽 묶음 이름도 Resources
        c.WaitFor(() => HasText(c, "Action_Add"));
        Click(c, "Action_Add");
        c.WaitFor(() => AppServices.Dialogs.Sheet is not null);
        var restarts = Field(c, "Table_MaxRestart");
        ClearRequests(c);
        Combo(c, "Table_Guest").SelectedIndex = 0;
        Type(c, restarts, "11");
        Click(c, "Common_Ok");
        c.Shot("number-out-of-range");
        var errors = SheetErrors(c);
        var sent = Requests(c).Count(r => r["method"] == "POST");
        c.Check("숫자 칸", "숫자 자판, HA 재시작 횟수 11 은 칸 아래에 알리고 보내지 않음",
            $"{TextInputOptions.GetContentType(restarts)}, [{string.Join(" / ", errors)}], POST {sent}",
            TextInputOptions.GetContentType(restarts) == TextInputContentType.Digits
            && errors.SequenceEqual([L.T("FormDialog_NumberRange", 0, 10)]) && sent == 0);
        AppServices.Dialogs.HandleBack();
        c.Pump(300);
        await BackAsync(c);
    }

    /// <summary>꺼진 노드는 상세에서 깨운다 — 깨우지 못하면 까닭, 켜지면 단추가 사라진다.</summary>
    private static async Task NodeWake(CheckContext c)
    {
        c.Fake("offline=pve2", "phone");
        await c.Wait(c.Cluster.OpenNodeCommand.ExecuteAsync(c.Cluster.Nodes.First(n => n.Node == "pve2")));
        c.WaitFor(() => Visible<Button>(c).Any(b => LabelOf(b) == L.T("NodeWake_Button")));
        c.Pump(300);
        c.Shot("node-offline");
        var quiet = c.Nav.CurrentPage?.DataContext is NodeDetailViewModel { HasError: false } && HasText(c, "Nh_NodeOffline");
        ClearRequests(c);
        Click(c, "NodeWake_Button");
        var asked = AppServices.Dialogs.Current?.Message;
        Confirm(c);
        c.WaitFor(() => AppServices.Dialogs.IsToastVisible);
        c.Shot("node-wake-sent");
        var sent = Requests(c).Select(Text).ToList();
        var toast = AppServices.Dialogs.ToastText;

        c.Fake("wake_fail=1");
        Click(c, "NodeWake_Button");
        Confirm(c);
        c.WaitFor(() => AppServices.Dialogs.Current is not null);
        c.Pump(300);
        c.Shot("node-wake-failed");
        var failed = AppServices.Dialogs.Current?.Message;
        AppServices.Dialogs.HandleBack();
        c.Fake("wake_fail=");
        c.Fake("online=pve2", "phone");
        c.WaitFor(() => ((NodeDetailViewModel)c.Nav.CurrentPage!.DataContext!).ReloadCommand.ExecuteAsync(null).IsCompleted);
        c.Pump(300);
        var back = !Visible<Button>(c).Any(b => LabelOf(b) == L.T("NodeWake_Button")) && HasText(c, "Common_Memory");
        c.Check("꺼진 노드 깨우기", "MAC 이 있어야 한다고 묻고 한 번 보내고, 실패하면 까닭, 켜지면 단추 대신 사용량",
            $"조용함 {quiet}, '{asked?.ReplaceLineEndings(" ")}', [{string.Join(", ", sent)}], {toast}, '{failed?.ReplaceLineEndings(" ")}', 켜진 뒤 {back}",
            quiet && asked == $"pve2\n\n{L.T("NodeWake_Hint")}" && sent is ["POST /nodes/pve2/wakeonlan"] && toast == L.T("NodeWake_Sent", "pve2")
            && failed?.Contains("WoL") == true && back);
        await BackAsync(c);
    }

    /// <summary>이 기기에 없는 것(Windows 자격 증명, 휴대폰의 두 번 누르기·끌어다 놓기·Ctrl 단축키)을 말하지 않는다.</summary>
    private static void Wording(CheckContext c)
    {
        string[] keys =
        [
            "Sftp_PasswordLong", "Sftp_PassphraseLong", "SshSetup_PassphraseHint", "SshSetup_GenerationHint", "Gs_CtNetHint", "FileRestore_Hint", "DcFirewall_IpSetsHint",
            "DcSearch_Hint", "OptionsTab_Hint", "Tables_TasksHint", "GuestFiles_Upload"
        ];
        string[] foreign = c.Desktop ? ["Windows"] : ["Windows", "PC", "두 번 누", "두 번 눌", "끌어다", "마우스", "Ctrl+", "ouble-click", "drag files", "mouse"];
        var wrong = keys.Select(key => L.T(key)).Where(text => foreign.Any(text.Contains)).ToList();
        c.Check("기기에 맞는 안내", "0개", wrong.Count == 0 ? "0개" : string.Join(" / ", wrong), wrong.Count == 0);
    }

    /// <summary>내 계정 — 누구로 접속했는지 보이고, 암호·2단계 인증·토큰이 내 것으로 바로 열린다.</summary>
    private static async Task Account(CheckContext c, object? home)
    {
        await HomeAsync(c, home);
        var me = c.Session.UserDisplay;
        string[] items = [L.T("DcUsers_Password"), L.T("DcTab_Tfa"), L.T("DcTokens_Button"), L.T("DcUsers_Permissions")];
        var section = c.Cluster.SectionIndex;
        if (!c.Desktop) c.Cluster.SectionIndex = 4;
        c.Pump(400);
        var shown = HasText(c, me);
        c.Shot("account");

        List<string?> menu = [];
        void Open(string label)
        {
            if (c.Desktop)
            {
                var button = Visible<AccountButton>(c).Single();
                menu = [.. ((MenuFlyout)button.Flyout!).Items.OfType<MenuItem>().Select(i => i.Header as string)];
                ClickMenuItem(c, button, label);
                return;
            }

            ClickAt(c, TextBlocks(c).First(t => t.Text == me));
            c.Pump(300);
            if (menu.Count == 0) c.Shot("account-sheet");
            menu = [.. Visible<Button>(c).Select(LabelOf)];
            ClickAt(c, Visible<Button>(c).First(b => LabelOf(b) == label));
        }

        Open(items[0]);
        c.WaitFor(() => HasText(c, "DcUsers_PasswordTitle", me), 3000);
        var password = HasText(c, "DcUsers_PasswordTitle", me);
        c.Shot("account-password");
        AppServices.Dialogs.CloseSheet();
        c.Pump(400);

        Open(items[1]);
        c.WaitFor(() => HasText(c, "YubiKey 5C") || TextBlocks(c).Any(t => t.Text?.Contains("YubiKey") == true), 3000);
        c.Shot("account-tfa");
        var texts = string.Join(" ", TextBlocks(c).Select(t => t.Text));
        await BackAsync(c);
        if (!c.Desktop) c.Cluster.SectionIndex = section;
        c.Check("내 계정", $"{me} · {string.Join(" · ", items)}, 암호 창과 내 2단계 인증만",
            $"{(shown ? me : "이름 없음")} · {string.Join(" · ", menu)}, 암호 창 {password}, YubiKey {texts.Contains("YubiKey 5C")}, 남의 것 {texts.Contains("alice@pve") || texts.Contains("휴대폰 인증 앱")}",
            shown && items.All(menu.Contains) && password && texts.Contains("YubiKey 5C") && !texts.Contains("휴대폰 인증 앱"));
        if (c.Desktop) Narrow(c);
    }

    /// <summary>가장 좁은 창(태블릿은 세로로 든 화면)에서 계정 이름이 길어도 도구 모음의 연결 상태와 단추가 남는다.</summary>
    private static void Narrow(CheckContext c)
    {
        var account = Visible<AccountButton>(c).Single();
        var name = (TextBlock)account.Content!;
        var (width, user) = (c.Window.Width, name.Text);
        c.Window.Width = PlatformInfo.IsTouch ? 800 : 900;
        name.Text = "operations-team@corp-directory";
        c.Pump(400);
        c.Shot("account-narrow");
        // 도구 모음의 단추와 글을 왼쪽부터 — 앞의 것이 끝난 뒤에 시작해야 한다
        var bar = account.GetVisualParent()!.GetVisualDescendants().OfType<Control>()
            .Where(x => x.IsEffectivelyVisible && (x is Button && x is not ToggleButton || x is CheckBox || x.Name == "ConnectionText"))
            .Select(x => (Left: x.TranslatePoint(default, c.Window)!.Value.X, x.Bounds.Width)).OrderBy(x => x.Left).ToList();
        var state = Visible<TextBlock>(c).Single(t => t.Name == "ConnectionText");
        c.Check("좁은 창의 도구 모음", "연결 상태가 잘리지 않고 서로 겹치지 않음",
            $"{state.Text}, {string.Join(' ', bar.Select(x => $"{x.Left:0}~{x.Left + x.Width:0}"))} / {c.Window.Width:0}",
            !state.TextLayout.TextLines[0].HasCollapsed && bar[^1].Left + bar[^1].Width <= c.Window.Width
            && bar.Zip(bar.Skip(1)).All(pair => pair.First.Left + pair.First.Width <= pair.Second.Left));
        c.Window.Width = width;
        name.Text = user;
        c.Pump(400);
    }

    /// <summary>작업 로그 — 도는 동안은 시작만, 끝나면 끝난 시각도. [자세히]에서 PID 를 보고 작업 번호를 복사한다.</summary>
    private static async Task TaskLog(CheckContext c)
    {
        c.Fake("power_ms=3000");
        var model = await RebootAsync();
        c.WaitFor(() => model.IsLoaded);
        c.Pump(300);
        var running = model.Times;
        c.WaitFor(() => !model.TaskItem.IsRunning && model.Times != running, 10000);
        c.Pump(300);
        c.Shot("tasklog");
        ClickAt(c, Visible<ToggleButton>(c).First(b => b.Name == "DetailsButton"));
        c.Pump(300);
        c.Shot("tasklog-details");
        Click(c, "Mb_CopyTaskNumber");
        var copied = await c.Window.Clipboard!.TryGetTextAsync();
        var pid = Convert.ToInt32(model.TaskItem.Upid.Split(':')[2], 16).ToString();
        c.Check("작업 로그의 시각·번호", "도는 동안 시작만 → 끝난 시각, PID 는 10진수, UPID 복사",
            $"{running} → {model.Times} · PID {string.Join('/', model.Details.Select(d => d.Value))} · 복사 {copied}",
            !running.Contains(L.T("Mb_TaskEnd", string.Empty)) && model.Times.Contains(L.T("Mb_TaskEnd", string.Empty)) &&
            HasText(c, pid) && copied == model.TaskItem.Upid);
        c.Fake("power_ms=1500");
        await BackAsync(c);

        c.Fake("tasklog_delay_ms=2000"); // 끝나기 전에 읽은 로그가 끝난 뒤에 온다
        model = await RebootAsync();
        c.WaitFor(() => model.IsLoaded, 12000);
        c.Pump(300);
        c.Check("작업 로그의 마지막 줄", "로그를 받는 사이 끝나도 TASK OK 까지", string.Join(" / ", model.Lines),
            model.Lines.SequenceEqual(["starting task", "doing things...", "TASK OK"]));
        c.Fake("tasklog_delay_ms=0");
        await BackAsync(c);

        async Task<TaskLogViewModel> RebootAsync()
        {
            var guest = Guest(c, 100);
            Task<string> reboot;
            using (WriteConfirmation.Begin("test", confirmed: true))
                reboot = c.Session.Api.RebootGuestAsync(guest.Node, guest.Kind, guest.VmId);
            await c.Wait(reboot);
            c.WaitFor(() => c.Session.Tasks.HasRunning);
            var log = new TaskLogViewModel(c.Session.Api, c.Session.Tasks.Items[0]);
            await c.Wait(AppServices.Navigator.PushAsync(log));
            return log;
        }
    }

    /// <summary>꺼진 작업의 다음 실행, '보호됨'(PC 도 글로), 휴대폰 카드의 '연결 끊김' 칩(PC 는 열의 체크 표시 그대로).</summary>
    private static async Task Chips(CheckContext c, object? home)
    {
        await OpenDatacenterAsync(c, "GuestTab_Backup");
        var weekdays = DatacenterChecks.Weekdays(c);
        c.WaitFor(() => TextBlocks(c).Any(t => t.Text?.Contains(weekdays) == true), 3000);
        c.Shot("chips-backup-jobs");
        var off = RowTexts(c).First(text => text.Contains(weekdays));
        c.Check("꺼진 작업의 다음 실행", "PC 는 '— (꺼짐)', 휴대폰은 칩만", off,
            c.Desktop ? off.Contains(L.T("Mb_NextRunOff")) : off.Contains($"{L.T("Common_Disabled")} {weekdays} · pbs-main"));
        if (!c.Desktop)
        {
            SelectRow(c, weekdays);
            c.Check("상세 시트의 일정", "서버의 글 그대로", "", HasText(c, "mon..fri 23:30"));
            AppServices.Dialogs.HandleBack();
            c.Pump(300);
        }

        await HomeAsync(c, home);

        await OpenStorageAsync(c, "local", "GuestTab_Backup");
        await Chip("web-01 주간", "db 백업", L.T("Bk_Protected"), "chips-storage-backups", onDesktop: c.Desktop);
        await OpenAsync(c, 100, "backup");
        await Chip("web-01 주간", "nas (pve2)", L.T("Bk_Protected"), "chips-guest-backups", onDesktop: c.Desktop);
        FakeConfig(c, 200, "net1=name=eth1,bridge=vmbr1,ip=dhcp,link_down=1");
        await OpenAsync(c, 200, "network");
        await Chip("eth1", "eth0", L.T("Main2_Lost"), "chips-ct-network");

        async Task Chip(string marked, string plain, string chip, string shot, bool onDesktop = false)
        {
            c.WaitFor(() => RowTexts(c).Any(text => text.Contains(marked)), 3000);
            c.Shot(shot);
            var (with, without) = (RowTexts(c).First(text => text.Contains(marked)), RowTexts(c).First(text => text.Contains(plain)));
            var dimmed = Visible<DataGridRow>(c).Count(row => row.Classes.Contains("off"));
            c.Check($"'{chip}'", $"{marked} 에만, 흐린 줄 없음", $"{with} / {without} · 흐림 {dimmed}",
                with.Contains(chip) == (onDesktop || !c.Desktop) && !without.Contains(chip) && !without.Contains(L.T("Common_Disabled")) && dimmed == 0);
            await HomeAsync(c, home);
        }
    }

    /// <summary>표의 줄(PC)·카드(휴대폰)마다 보이는 글.</summary>
    private static List<string> RowTexts(CheckContext c)
    {
        return Visible<Control>(c).Where(x => x is DataGridRow or ListBoxItem)
            .Select(x => string.Join(' ', x.GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text))).ToList();
    }

    /// <summary>메모 — 데이터센터·노드·게스트가 같은 모양으로 보이고, 여러 줄로 고치고, 링크는 주소를 보이고 묻는다.</summary>
    private static async Task Memo(CheckContext c, object? home)
    {
        const string memo = "# 운영 메모\n- 담당: **인프라팀** (내선 1234)\n- 점검 절차: [위키 문서](https://wiki.lab.example/pve?page=check)\n\n재부팅 전에 `qm list` 로 확인";
        var link = new Uri("https://wiki.lab.example/pve?page=check").AbsoluteUri;

        await OpenDatacenterAsync(c, "NodeTab_Notes");
        c.WaitFor(() => HasText(c, "Guest2_NoNotes"));
        c.Shot("memo-empty");
        var sent = await Edit(memo);
        c.Shot("memo-datacenter");
        c.Check("데이터센터 메모", "빈 메모 → 여러 줄로 저장(줄바꿈 그대로) → 꾸며서 보임", $"{sent.GetValueOrDefault("description")?.Replace("\n", "⏎")} · 보임 {Shown()}",
            sent["path"].EndsWith("/cluster/options") && sent.GetValueOrDefault("description") == memo && Shown() == Expected);

        var text = Visible<SelectableTextBlock>(c).First(t => TextOf(t).Contains("위키 문서"));
        var at = text.TextLayout.HitTestTextPosition(TextOf(text).IndexOf("문서", StringComparison.Ordinal)).Center;
        ClickPoint(c, text, at);
        c.WaitFor(() => AppServices.Dialogs.Current is not null, 2000);
        c.Shot("memo-link");
        c.Check("메모의 링크", $"열기 전에 {link} 를 보이고 묻는다", AppServices.Dialogs.Current?.Message ?? "묻지 않음", AppServices.Dialogs.Current?.Message == link);
        AppServices.Dialogs.HandleBack();
        c.Pump(300);
        ClickPoint(c, text, new Point(at.X + 200, at.Y));
        c.Check("링크 옆의 빈 곳", "아무 일 없음", $"{AppServices.Dialogs.Current?.Title}", AppServices.Dialogs.Current is null);
        await HomeAsync(c, home);

        await OpenDatacenterAsync(c, "GuestTab_Summary");
        c.WaitFor(() => HasText(c, "Common_More"), 5000);
        c.Pump(500);
        c.Shot("memo-datacenter-summary");
        var preview = Shown();
        Click(c, "Common_More");
        c.WaitFor(() => Shown() == Expected, 3000);
        c.Check("데이터센터 요약의 메모", "앞 세 줄과 [더 보기] → 메모 탭", $"{preview} → {Shown()}", preview == Expected[..Expected.LastIndexOf('|')] && Shown() == Expected);
        await HomeAsync(c, home);

        await OpenNodeAsync(c, "pve1", "NodeTab_Notes");
        c.WaitFor(() => Shown().Contains("랩 노드"), 3000);
        sent = await Edit("첫 줄\n둘째 줄");
        c.Check("노드 메모", "줄바꿈을 그대로, 읽은 때의 digest 와 함께", Text(sent) + " · 보임 " + Shown(),
            sent["path"].EndsWith("/nodes/pve1/config") && sent.GetValueOrDefault("description") == "첫 줄\n둘째 줄" && sent.ContainsKey("digest") && Shown() == "첫 줄\n둘째 줄");
        sent = await Edit("");
        c.Check("메모 지우기", "비우면 delete=description", Text(sent) + " · 보임 " + Shown(), sent.GetValueOrDefault("delete") == "description" && HasText(c, "Guest2_NoNotes"));
        await HomeAsync(c, home);

        const string script = "<div align='center'>\n  <a href='https://example.org'><img src='https://example.org/logo.png' alt='Logo'/></a>\n  <h2 style='font-size:24px'>Docker LXC</h2>\n"
                              + "  <span><i class='fa fa-github'></i> <a href='https://example.org/repo'>GitHub</a></span>\n</div>\n";
        FakeConfig(c, 100, "description=" + script + memo + "\n\n```\nqm shutdown 100\n```\n끝");
        const string whole = "Docker LXC|GitHub|" + Expected + "|qm shutdown 100|끝";
        if (c.Desktop)
        {
            await OpenAsync(c, 100, "summary");
        }
        else
        {
            await c.Wait(AppServices.Navigator.PushAsync(new GuestDetailViewModel(c.Session, Guest(c, 100))));
            c.WaitFor(() => Shown().Contains("GitHub"), 3000);
            c.Pump(500);
            c.Shot("memo-guest-preview");
            c.Check("휴대폰 상세의 메모", "긴 메모는 앞부분만", Shown(), whole.StartsWith(Shown(), StringComparison.Ordinal) && Shown().Length < whole.Length);
            Swipe(c);
            ClickAt(c, Visible<Button>(c).First(b => b.Classes.Contains("link") && b.Content as string == L.T("Common_More")));
        }

        c.WaitFor(() => Shown().Contains("qm shutdown"), 3000);
        c.Pump(500);
        c.Shot("memo-guest");
        c.Check("게스트 메모", "HTML 은 글과 링크만, 코드 블록까지", Shown(), Shown() == whole);
        await HomeAsync(c, home);
        FakeConfig(c, 100, "description= ");

        // 그 화면의 메모 — 덩어리마다 | 로 나눈다
        string Shown() => string.Join('|', Visible<MarkdownView>(c).SelectMany(v => v.GetVisualDescendants().OfType<SelectableTextBlock>()).Select(TextOf));

        async Task<IReadOnlyDictionary<string, string>> Edit(string value)
        {
            ClearRequests(c);
            Click(c, "Action_Edit");
            c.WaitFor(() => AppServices.Dialogs.IsSheetOpen);
            Field(c, "NodeTab_Notes").Clear();
            Type(c, Field(c, "NodeTab_Notes"), value);
            c.Shot("memo-edit");
            Click(c, "Common_Ok");
            c.WaitFor(() => AppServices.Dialogs.Current is not null);
            c.Shot("memo-confirm");
            Confirm(c);
            c.WaitFor(() => !AppServices.Dialogs.IsSheetOpen);
            c.Pump(500);
            return Requests(c).Single();
        }
    }

    /// <summary>메모 위에서 밀어도 화면이 밀린다(글자가 골라지지 않는다).</summary>
    private static void Swipe(CheckContext c)
    {
        var text = Visible<SelectableTextBlock>(c).First(t => TextOf(t).Contains("담당"));
        var scroll = text.FindAncestorOfType<ScrollViewer>()!;
        var at = text.TranslatePoint(new Point(40, 8), c.Window)!.Value;
        var touch = c.Window.TouchBegin(at, RawInputModifiers.None);
        for (var step = 1; step <= 8; step++)
        {
            c.Window.TouchMove(touch, at - new Vector(0, step * 25), RawInputModifiers.None);
            c.Pump(30);
        }

        c.Window.TouchEnd(touch, at - new Vector(0, 200), RawInputModifiers.None);
        double moved;
        do
        {
            moved = scroll.Offset.Y;
            c.Pump(500);
        } while (scroll.Offset.Y != moved); // 미끄러지는 사이에 다음 단추를 누르면 빗나간다

        c.Shot("memo-swipe");
        c.Check("메모 위에서 밀기", "화면이 밀리고 고른 글자는 없음", $"{moved:0} · 고름 '{text.SelectedText}'", moved > 100 && text.SelectedText.Length == 0);
    }

    /// <summary>위 메모가 꾸며진 뒤의 글.</summary>
    private const string Expected = "운영 메모|담당: 인프라팀 (내선 1234)|점검 절차: 위키 문서|재부팅 전에 qm list 로 확인";

    private static string TextOf(SelectableTextBlock text) => AutomationProperties.GetName(text) ?? string.Empty;

    private static void ClickPoint(CheckContext c, Control control, Point point)
    {
        var at = control.TranslatePoint(point, c.Window)!.Value;
        if (c.Desktop)
        {
            c.Window.MouseMove(at);
            c.Window.MouseDown(at, MouseButton.Left);
            c.Window.MouseUp(at, MouseButton.Left);
        }
        else
        {
            c.Window.TouchEnd(c.Window.TouchBegin(at, RawInputModifiers.None), at, RawInputModifiers.None);
        }

        c.Pump(300);
    }

    /// <summary>휴대폰 상세의 스냅숏 — 전체 목록에서 바꾸고 돌아오면(작업이 끝나기 전이라도) 바뀐 목록이 보인다.</summary>
    private static async Task SnapshotList(CheckContext c, object? home)
    {
        await c.Wait(AppServices.Navigator.PushAsync(new GuestDetailViewModel(c.Session, Guest(c, 100))));
        c.WaitFor(() => Shows("before-upgrade"));
        Delete("before-upgrade");
        c.WaitFor(() => !Shows("before-upgrade"), 15000);
        await BackAsync(c);
        c.WaitFor(() => !Shows("before-upgrade"), 3000);
        c.Shot("snapshots-after-delete");
        var deleted = !Shows("before-upgrade") && Shows("weekly-2026-10");

        c.Fake("guest_task_ms=6000");
        Delete("weekly-2026-10");
        await BackAsync(c);
        c.Shot("snapshots-deleting");
        var deleting = Shows("weekly-2026-10");
        c.WaitFor(() => !Shows("weekly-2026-10"), 15000);
        c.Shot("snapshots-empty");
        c.Fake("guest_task_ms=600");
        c.Check("상세의 스냅숏 목록", "전체 목록에서 지우고 돌아오면 빠져 있고, 끝나기 전에 돌아와도 끝나면 빠짐",
            $"지운 뒤 {deleted}, 지우는 중에는 {deleting}, 끝나면 {!Shows("weekly-2026-10")}", deleted && deleting && !Shows("weekly-2026-10"));
        await HomeAsync(c, home);

        bool Shows(string name) => TextBlocks(c).Any(t => t.Text?.Contains(name) == true);

        void Delete(string name)
        {
            Click(c, "GuestTab_Snapshots");
            c.WaitFor(() => Shows(name));
            SelectRow(c, name);
            Click(c, "Common_Delete");
            Confirm(c);
        }
    }

    /// <summary>닫을 때까지 남는 알림 — 하나씩 보이고, 아래쪽 입력 칸을 가리지 않고, 키보드가 떠 있는 동안은 감춘다.</summary>
    private static async Task NoticeRoom(CheckContext c, object? home)
    {
        var shell = c.Window.GetVisualDescendants().OfType<AppShell>().Single();
        var notices = c.Window.GetVisualDescendants().OfType<ItemsControl>().Single(x => x.Name == "NoticeHost");
        AppServices.Dialogs.Notify(new Notice("VM 종료 · 101 db-01 실패", "ERROR: VM quit/powerdown failed - got timeout") { ActionText = L.T("TaskNotice_OpenLog"), Action = () => Task.CompletedTask });
        AppServices.Dialogs.Notify(new Notice("VM 백업 · 100 web-01 실패", "ERROR: Backup of VM 100 failed - no space left on device") { ActionText = L.T("TaskNotice_OpenLog"), Action = () => Task.CompletedTask });
        c.Pump(300);
        c.Shot("notice-home");
        await OpenAsync(c, 100, "monitor");
        c.Shot("notice-monitor");
        var above = Edge(Command(), 1) <= Edge(notices, 0);
        var latest = Shown();

        shell.ApplyKeyboardInset(300);
        c.Pump(300);
        c.Shot("notice-keyboard");
        var typing = !notices.IsVisible && Math.Abs(Edge(Command(), 1) - (c.Window.Height - 300)) < 60;
        shell.ApplyKeyboardInset(0);
        c.Pump(300);

        AppServices.Dialogs.Notices[^1].Close();
        c.Pump(300);
        var next = Shown();
        AppServices.Dialogs.Notices[^1].Close();
        c.Pump(300);
        c.Check("남는 알림의 자리", "입력 칸 아래에 하나씩, 키보드가 뜨면 감추고, 다 닫으면 화면이 다시 길어짐",
            $"입력 칸 아래 {above}, 키보드 {typing}, {latest} → {next}, 끝 {Edge(Command(), 1):0}/{c.Window.Height:0}",
            above && typing && latest.StartsWith("VM 백업") && next.StartsWith("VM 종료") && c.Window.Height - Edge(Command(), 1) < 60);
        await HomeAsync(c, home);

        TextBox Command() => Visible<TextBox>(c).Last();

        double Edge(Control control, int bottom) => control.TranslatePoint(new Point(0, control.Bounds.Height * bottom), c.Window)!.Value.Y;

        string Shown() => string.Join(" / ", notices.GetVisualDescendants().OfType<TextBlock>().Where(t => t.FontWeight == FontWeight.SemiBold && t.FindAncestorOfType<Button>() is null).Select(t => t.Text));
    }

    /// <summary>눕힌 휴대폰 — 단추가 많은 시트도 [닫기]는 늘 보이고 나머지는 밀어서 누른다. 시트를 연 채 눕혀도 같다.</summary>
    private static async Task LowSheet(CheckContext c)
    {
        var (width, height) = (c.Window.Width, c.Window.Height);
        foreach (var turned in new[] { false, true })
        {
            if (!turned) Turn(780, 360);
            var sheet = GuestTasks.ShowMenuAsync(c.Session, Guest(c, 100));
            c.Pump(800);
            if (turned) Turn(780, 360);
            c.Shot(turned ? "sheet-low-turned" : "sheet-low");
            var close = Button("Common_Close");
            var end = Bottom(close);
            var stop = Button("GuestPower_Stop");
            var widest = Visible<Button>(c).Max(b => b.Bounds.Width);
            stop.BringIntoView();
            c.Pump(300);
            var reached = Bottom(stop) <= close.TranslatePoint(default, c.Window)!.Value.Y;
            c.Shot(turned ? "sheet-low-turned-end" : "sheet-low-end");
            c.Check($"시트의 단추 폭({(turned ? "연 채 눕힘" : "눕힘")})", "400 까지", $"가장 넓은 단추 {widest:0}", widest <= 400);
            ClickAt(c, close);
            c.Check(turned ? "시트를 연 채 눕힌 화면" : "낮은 화면의 시트", "[닫기]가 화면 안에 있어 눌리고, 맨 아래 작업까지 밀어서 보인다",
                $"[닫기] 끝 {end:0} / {c.Window.Height:0} · 닫힘 {sheet.IsCompleted} · 강제 정지 {reached}", end <= 360 && sheet.IsCompleted && reached);
            if (!sheet.IsCompleted) AppServices.Dialogs.CloseSheet();
            await c.Wait(sheet);
            Turn(width, height);
        }

        Button Button(string key) => Visible<Button>(c).First(b => LabelOf(b) == L.T(key));

        double Bottom(Control control) => control.TranslatePoint(new Point(0, control.Bounds.Height), c.Window)!.Value.Y;

        void Turn(double toWidth, double toHeight)
        {
            (c.Window.Width, c.Window.Height) = (toWidth, toHeight);
            c.Pump(500);
        }
    }

    /// <summary>디스크 오류로 멈춘 VM — 목록과 문제 띠에서 알아보고, 상세에서 [시작]이 아니라 [재개]로 이어서 켠다.</summary>
    private static async Task Halted(CheckContext c, object? home)
    {
        c.Fake("vmid=101&status=io-error", "guest");
        c.Cluster.RefreshCommand.Execute(null);
        c.WaitFor(() => Guest(c, 101).Status == "io-error" && c.Cluster.Problems.Any(p => p.Text.Contains("db-01")));
        c.Pump(300);
        c.Shot("halted-list");
        var inList = HasText(c, "Status_Io-error");

        ClickAt(c, Visible<Button>(c).First(b => b.Classes.Contains("problem")));
        if (AppServices.Dialogs.IsSheetOpen)
        {
            c.Shot("halted-problems");
            ClickAt(c, Visible<Button>(c).First(b => LabelOf(b).Contains("db-01")));
        }

        c.WaitFor(() => c.Nav.CurrentPage?.DataContext is GuestDetailViewModel);
        c.Pump(500);
        c.Shot("halted-detail");
        var detail = (GuestDetailViewModel)c.Nav.CurrentPage!.DataContext!;
        var power = Visible<Button>(c).Where(b => b.Classes.Contains("tile")).Select(LabelOf).ToList();
        var opened = detail.Guest.VmId == 101 && HasText(c, "Status_Io-error");

        ClearRequests(c);
        Click(c, "GuestPower_Resume");
        c.WaitFor(() => AppServices.Dialogs.Current is not null);
        c.Shot("halted-resume");
        Confirm(c);
        c.WaitFor(() => detail.Guest is { Status: "running", RunningTask: null }, 15000);
        c.Pump(500);
        c.Shot("halted-running");
        c.Check("디스크 오류로 멈춘 VM", "목록과 문제 띠에 보이고, 상세에서 [시작] 없이 [재개]로 다시 켜짐",
            $"목록 {inList}, 상세 {opened}, [{string.Join("·", power)}], {Text(Requests(c).Single())}, {detail.Guest.Status}",
            inList && opened && power.Contains(L.T("GuestPower_Resume")) && power.Contains(L.T("GuestPower_Stop")) && !power.Contains(L.T("GuestPower_Start"))
            && Requests(c).Single()["path"].EndsWith("/qemu/101/status/resume") && detail.Guest.Status == "running");
        await HomeAsync(c, home);
    }

    /// <summary>하위 화면의 제목 — 게스트도 노드도 '기능 · 대상'(좁은 화면에서 잘려도 어느 화면인지는 남는다).</summary>
    private static async Task Titles(CheckContext c, object? home)
    {
        var titles = new List<string>();
        await c.Wait(AppServices.Navigator.PushAsync(new GuestDetailViewModel(c.Session, Guest(c, 100))));
        c.Pump(500);
        Open("GuestTab_Snapshots");
        await BackAsync(c);
        Open("Phone_UsageGraph");
        await BackAsync(c);
        Open("Shell_BackupNow");
        await HomeAsync(c, home);
        await c.Wait(AppServices.Navigator.PushAsync(new GuestDetailViewModel(c.Session, Guest(c, 200))));
        c.Pump(500);
        Open("GuestAgent_CtNetwork");
        await HomeAsync(c, home);
        await c.Wait(AppServices.Navigator.PushAsync(new NodeDetailViewModel(c.Session, c.Cluster.Nodes.First(n => n.Node == "pve1"), c.Cluster.Guests)));
        c.Pump(500);
        Open("Phone_UsageGraph");
        await BackAsync(c);
        Open("NodeTab_Shell");
        c.Check("하위 화면 제목", "기능 · 대상", string.Join(" | ", titles), titles.SequenceEqual(
        [
            $"{L.T("GuestTab_Snapshots")} · 100 web-01", $"{L.T("Phone_UsageGraph")} · 100 web-01", $"{L.T("Shell_BackupNow").TrimEnd('…')} · 100 web-01",
            $"{L.T("GuestAgent_CtNetwork")} · 200 dns", $"{L.T("Phone_UsageGraph")} · pve1", $"{L.T("NodeTab_Shell")} · pve1"
        ]));
        await HomeAsync(c, home);

        void Open(string labelKey)
        {
            var before = c.Nav.CurrentPage;
            Click(c, labelKey);
            c.WaitFor(() => c.Nav.CurrentPage != before);
            c.Pump(500);
            titles.Add($"{c.Nav.CurrentPage?.Header}");
        }
    }

    /// <summary>
    ///     목록 카드 — 표의 열 이름이 없어도 뜻을 알 수 있는 글로, 시각이나 바이트 수가 숫자째 남지 않게.
    ///     상세 시트의 칸은 서버 값 그대로다.
    /// </summary>
    private static async Task Cards(CheckContext c, object? home)
    {
        c.Fake("cards=1");
        (string Tab, string? Sub, string[] Expected)[] datacenter =
        [
            ("DcTab_Users", null, [$"backup@pve {L.T("Tables_State_expired")}"]),
            ("DcTab_Permissions", null, [$"devs PVEVMUser /vms/100 · {L.T("Mb_AclGroup")} · {L.T("Mb_AclHere")}", $"root@pam Administrator / · {L.T("Mb_AclUser")}"]),
            ("DcTab_Roles", null, [L.T("Mb_PrivCount", 0)]),
            ("DcTab_Realms", null, [$"LDAP · {L.T("Mb_TfaRequired", "TOTP")}"]),
            ("DcTab_Tfa", null, [$"alice@pve {L.T("Common_Enabled")} {L.T("DcTfa_RecoveryTitle")} · {L.T("DcTfa_Created")} 20"]),
            ("DcTab_Mappings", null, [L.T("Mb_AndMore", "pve1 0000:01:00.0", 1)]),
            ("DcTab_Notifications", null, [$"{L.T("Mb_MailSendmail")} · {L.T("Dc2_Origin_user-created")}", $"{L.T("Mb_MailSendmail")} · {L.T("Dc2_Origin_builtin")}"]),
            ("GuestTab_Firewall", null, [$"#0 ACCEPT · {L.T("Sec_FwIn")}", $"{L.T("Mb_FwFrom", "10.0.0.0/8")} · SSH · tcp/22",
                $"{L.T("Mb_FwFrom", "+trusted")} → {L.T("Mb_FwTo", "10.0.0.0/8")} · tcp/25", $"#4 {L.T("FwRule_SecurityGroup")} web"]),
            ("DcTab_Ha", "DcTab_HaRules", [$"{L.T("Dc2_NodesPrefer")} · vm:100 · {L.T("Dc2_NodePriority", "pve1", 2)}, {L.T("Dc2_NodePriority", "pve2", 1)}", $"{L.T("DcHaRules_Apart")} · vm:100, vm:101"]),
            ("DcTab_Sdn", "DcSdn_Vnets", [$"{L.T("DcSdn_Zone")} prod · {L.T("DcSdn_Tag")} 100"]),
            ("DcTab_Storage", null, [$"{L.T("StorageType_Dir")} · {L.T("StorageContent_Iso")}"]),
            ("GuestTab_Backup", null, [$"{L.T("Mb_AndMore", "101 db-01", 1)} {L.T("Common_Enabled")} {L.T("Dc2_Daily")} · {L.T("Table_NextRun")} 20",
                L.T("DcBackup_AllExcept", "9000 debian-12-template"), L.T("DcBackup_PoolSelection", "prod")]),
            ("DcTab_Replication", null, [$"100 web-01 {L.T("Common_Enabled")} pve1 → pve2 · {L.T("Dc2_Every15")}"]),
            ("ClusterLog_Tab", null, [L.T("Mb_LogTaskEnd", $"{L.T("TaskType_vzdump")} · 100 OK"), L.T("Mb_LogTaskStart", L.T("TaskType_qmstart"))])
        ];
        var wrong = new List<string>();
        foreach (var (tab, sub, expected) in datacenter)
        {
            await OpenDatacenterAsync(c, tab);
            if (sub is not null) Click(c, sub);
            await Read(sub ?? tab, expected);
        }

        c.Fake("cards=0");
        await OpenNodeAsync(c, "pve1", "NodeTab_Network");
        await Read("NodeTab_Network", $"{L.T("Nh_IfaceBridge")} · {L.T("Table_Ports")} bond0");
        await OpenNodeAsync(c, "pve1", "NodeTab_Subscription");
        await Read("NodeTab_Subscription", $"{L.T("NodeSubscription_Level")} Community", $"{L.T("NodeSubscription_CheckTime")} 20");
        await OpenNodeAsync(c, "pve1", "DcTab_Replication");
        await Read("NodeReplication", $"100 web-01 → pve2 {L.T("Tables_State_ok")} {L.T("Dc2_Every15")} · {L.T("NodeReplication_LastSync")} 20");
        await OpenAsync(c, 100, "snapshots");
        await Read("Snapshots", "weekly-2026-10 20");
        c.Check("카드의 글", "값마다 이름이 있고 숫자째 남은 시각·바이트 수가 없음", wrong.Count == 0 ? "모두 보임" : string.Join(" / ", wrong), wrong.Count == 0);

        async Task Read(string name, params string[] expected)
        {
            c.WaitFor(() => Visible<ListBoxItem>(c).Any(), 3000);
            c.Pump(300);
            c.Shot("cards-" + name);
            var cards = RowTexts(c);
            wrong.AddRange(expected.Where(text => !cards.Any(card => card.Contains(text))).Select(text => $"{name}: '{text}' 없음 [{string.Join(" | ", cards)}]"));
            wrong.AddRange(cards.Where(card => Regex.IsMatch(card, @"(?<![\w.:-])\d{9,}(?![\w.:-])")).Select(card => $"{name}: 이름 없는 숫자 [{card}]"));
            await HomeAsync(c, home);
        }
    }
}
