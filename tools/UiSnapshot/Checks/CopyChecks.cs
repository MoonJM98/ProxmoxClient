using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.VisualTree;
using ProxmoxClient.Core.Api;
using ProxmoxClient.Core.Models;
using ProxmoxClient.Presentation.Shared;
using ProxmoxClient.UI.Localization;
using ProxmoxClient.UI.Platform;
using ProxmoxClient.UI.Services;
using ProxmoxClient.UI.ViewModels;
using ProxmoxClient.UI.Views;
using ProxmoxClient.UI.Views.Controls;
using ProxmoxClient.UI.Views.Main;
using ProxmoxClient.UI.Views.Shared;
using static UiSnapshot.Checks.Screen;

namespace UiSnapshot.Checks;

/// <summary>화면에 보이는 글을 다른 곳으로 옮기는 길 — 길게 누르거나(휴대폰·태블릿) 오른쪽 단추로 눌러(PC) 복사하고, 주소는 연다.</summary>
public static class CopyChecks
{
    private static CheckContext _c = null!;

    public static async Task RunAsync(CheckContext c)
    {
        _c = c;
        c.WaitFor(() => c.Cluster.Guests.Any());
        var home = c.Nav.CurrentPage;
        await SelectableTextAsync();
        InputMenu();
        await ErrorsAsync(home);
        await MemoAsync(home);
        await AddressesAsync(home);
        await SecretTextAsync(home);
        if (!c.Desktop) RowMenus();
        ServerAddress();
        await LoginChecks.LogoutAsync(c);
        if (c.Desktop) LoginError();
        await FingerprintAsync();
    }

    /// <summary>고를 수 있는 글 — 고른 것이 없으면 전체를, PC 에서 일부를 골랐으면 그것만 복사하고 알린다.</summary>
    private static async Task SelectableTextAsync()
    {
        const string message = "unable to parse volume ID 'local-lvm:vm-100-disk-9' (500)";
        var alert = AppServices.Dialogs.AlertAsync("오류", message);
        _c.Pump(300);
        var text = Find<SelectableTextBlock>(message);
        var menu = Press(text, 10);
        _c.Shot("text-menu");
        var whole = Choose("Common_Copy");
        _c.Check("고를 수 있는 글의 메뉴", "[복사] → 글 전체 · 알림", $"[{menu}] → {whole}", menu == L.T("Common_Copy") && whole == message + Told);

        if (!PlatformInfo.IsTouch)
        {
            const string part = "local-lvm:vm-100-disk-9";
            (text.SelectionStart, text.SelectionEnd) = (message.IndexOf(part, StringComparison.Ordinal), message.IndexOf(part, StringComparison.Ordinal) + part.Length);
            Press(text, text.SelectionStart + 4);
            _c.Shot("text-menu-selected");
            var kept = text.SelectedText;
            var picked = Choose("Common_Copy");
            (text.SelectionStart, text.SelectionEnd) = (0, 6);
            Press(text, message.Length - 4); // 고른 글 밖을 누르면 고른 것이 풀린다
            var outside = Choose("Common_Copy");
            _c.Check("일부를 고르고 오른쪽 클릭", $"고른 글만 · 고른 글 밖에서는 전체", $"{kept} → {picked} · {outside}",
                kept == part && picked == part + Told && outside == message + Told);
        }
        else
        {
            var from = CenterOf(text, 10);
            var finger = _c.Window.TouchBegin(from, RawInputModifiers.None);
            for (var x = 5; x <= 100; x += 5) _c.Window.TouchMove(finger, from + new Vector(x, 0), RawInputModifiers.None);
            _c.Window.TouchEnd(finger, from + new Vector(100, 0), RawInputModifiers.None);
            _c.Pump(700);
            _c.Shot("text-dragged");
            _c.Check("글 위에서 손가락으로 끌기", "고른 것 없음", text.SelectedText.Length == 0 ? "고른 것 없음" : $"'{text.SelectedText}'가 골라짐", text.SelectedText.Length == 0);
        }

        AppServices.Dialogs.HandleBack();
        await _c.Wait(alert);

        const string next = "mount error: exit code 32\nRPC: Timed out";
        alert = AppServices.Dialogs.AlertAsync("오류", next);
        _c.Pump(300);
        text = Find<SelectableTextBlock>(next);
        var left = text.SelectedText;
        _c.Check("글을 누른 뒤 뜬 다음 대화상자", "고른 것 없음", left.Length == 0 ? "고른 것 없음" : $"'{left}'가 골라짐", left.Length == 0);
        var corner = text.TranslatePoint(default, _c.Window)!.Value;
        var gaps = Enumerable.Range(1, (int)text.Bounds.Height - 2).Count(y => _c.Window.InputHitTest(corner + new Vector(10, y)) != text);
        menu = PressAt(corner + new Vector(text.Bounds.Width - 5, text.Bounds.Height - 8));
        Close();
        _c.Check("줄 사이나 짧은 줄의 옆", "빈틈 없이 [복사]", $"빈틈 {gaps}px · 옆 [{menu}]", gaps == 0 && menu == L.T("Common_Copy"));
        AppServices.Dialogs.HandleBack();
        await _c.Wait(alert);
    }

    /// <summary>입력 칸의 기본 메뉴도 앱의 언어로.</summary>
    private static void InputMenu()
    {
        var box = Visible<TextBox>(_c).First(b => b.IsEffectivelyEnabled);
        Type(_c, box, "web-01-web-01");
        box.SelectAll();
        var menu = PressAt(box.TranslatePoint(new Point(60, box.Bounds.Height / 2), _c.Window)!.Value);
        _c.Shot("input-menu");
        Close();
        Type(_c, box, " ");
        box.Clear();
        var expected = Names("Common_Cut", "Common_Copy", "Common_Paste");
        _c.Check("입력 칸의 메뉴", expected, menu, menu == expected && L.Has("Common_Cut"));
    }

    /// <summary>실패한 까닭은 찾아보거나 남에게 보내게 된다 — 어디에 보이든 복사할 수 있다.</summary>
    private static async Task ErrorsAsync(object? home)
    {
        const string refused = "create storage failed: mount error: mount.nfs: access denied by server while mounting 192.168.10.5:/volume1/proxmox";
        var form = FormDialog.SubmitAsync("저장소 추가", [new FormField { Key = "id", LabelKey = "Table_Name", Initial = "nas2" }], _ => throw new ProxmoxApiException(500, null, refused));
        _c.Pump(500);
        Submit(_c);
        CopyWhole("입력 창에서 서버가 거절한 까닭", refused, "error-form");
        AppServices.Dialogs.CloseSheets();
        await _c.Wait(form);

        var fails = false;
        var table = new TableTab(() => fails ? throw new ProxmoxApiException(500, null, "unable to open file - Permission denied") : Task.FromResult<IReadOnlyList<IReadOnlyDictionary<string, string>>>([new Dictionary<string, string> { ["a"] = "nas2" }]),
            [new TableColumn { Key = "a", HeaderKey = "Table_Name", Width = 0 }], string.Empty, []);
        await _c.Wait(AppServices.Navigator.PushViewAsync("표", table));
        _c.WaitFor(() => Shows(_c, "nas2"));
        fails = true;
        await _c.Wait(table.ReloadAsync());
        var unread = L.T("MainViewModel_M07", "unable to open file - Permission denied");
        CopyWhole("표를 다시 읽지 못한 까닭", unread, "error-table");
        await BackAsync(_c);
        await _c.Wait(AppServices.Navigator.PushViewAsync("표", new TableTab(() => throw new ProxmoxApiException(500, null, "unable to open file - Permission denied"), [], string.Empty, [])));
        _c.Pump(500);
        CopyWhole("표를 처음부터 읽지 못한 까닭", unread, "error-table-empty");
        await HomeAsync(_c, home);

        _c.Fake("power_fail=100&power_ms=300");
        using (WriteConfirmation.Begin("test", confirmed: true)) await _c.Wait(_c.Session.Api.RebootGuestAsync("pve1", ResourceKind.Qemu, 100));
        _c.WaitFor(() => AppServices.Dialogs.Notices.Count > 0);
        var notice = AppServices.Dialogs.Notices[0];
        CopyWhole("작업 실패 알림", notice.Message, "error-notice");
        await _c.Wait(notice.RunActionCommand.ExecuteAsync(null));
        _c.WaitFor(() => _c.Nav.CurrentPage?.DataContext is TaskLogViewModel { IsLoaded: true });
        CopyWhole("작업 로그의 실패한 까닭", ErrorText.Explain(((TaskLogViewModel)_c.Nav.CurrentPage!.DataContext!).TaskItem.Status!), "error-tasklog");
        _c.Fake("power_fail=&power_ms=1500");
        await HomeAsync(_c, home);
    }

    /// <summary>휴대폰의 게스트·작업 메뉴 — 셸에 옮겨 적게 되는 이름과 작업 번호.</summary>
    private static void RowMenus()
    {
        var (name, buttons) = CopyFrom(row => row is PveResource { VmId: 100 }, "Main2_CopyName", "guest-menu");
        _c.Check("게스트 메뉴의 [이름 복사]", "web-01", $"{name} · 단추 {buttons}개", name == "web-01" + Told);
        BigText(true);
        Hold(_c, Visible<Button>(_c).First(b => b.DataContext is PveResource { VmId: 100 }));
        _c.WaitFor(() => AppServices.Dialogs.IsSheetOpen);
        _c.Pump(300);
        _c.Shot("guest-menu-big");
        var close = AppServices.Dialogs.Sheet!.GetVisualDescendants().OfType<Button>().Single(b => LabelOf(b) == L.T("Common_Close"));
        _c.Check("작은 휴대폰에서 글자를 키운 게스트 메뉴", "[닫기]가 다 보임", IsWhole(close) ? "다 보임" : "잘림", IsWhole(close));
        AppServices.Dialogs.CloseSheets();
        BigText(false);

        Tap(_c, Visible<TabItem>(_c).ElementAt(3));
        (name, buttons) = CopyFrom(row => row is PveTask { IsFailed: true }, "Mb_CopyTaskNumber", "task-menu");
        _c.Check("작업 메뉴의 [작업 번호 복사]", "UPID:…", $"{name} · 단추 {buttons}개", name.StartsWith("UPID:") && name.EndsWith(Told));

        static void BigText(bool on)
        {
            (_c.Window.Width, _c.Window.Height) = on ? (360, 560) : (412, 860);
            TextScale.UserPercent = on ? 180 : 100;
            _c.Pump(800);
        }

        static (string Copied, int Buttons) CopyFrom(Func<object?, bool> isRow, string key, string shot)
        {
            Hold(_c, Visible<Button>(_c).First(b => isRow(b.DataContext)));
            _c.WaitFor(() => AppServices.Dialogs.IsSheetOpen);
            _c.Pump(300);
            _c.Shot(shot);
            var buttons = AppServices.Dialogs.Sheet!.GetVisualDescendants().OfType<Button>().ToList();
            var copy = buttons.FirstOrDefault(b => LabelOf(b) == L.T(key));
            var copied = copy is null ? "항목 없음" : Pick(copy);
            if (AppServices.Dialogs.IsSheetOpen) AppServices.Dialogs.CloseSheets();
            _c.Pump(300);
            return (copied, buttons.Count);
        }
    }

    /// <summary>로그인한 뒤에도 접속한 서버의 웹 화면을 열고 주소를 복사한다 — PC·태블릿은 계정 메뉴, 휴대폰은 관리 탭.</summary>
    private static void ServerAddress()
    {
        var address = $"https://127.0.0.1:{_c.Session.Profile.Port}";
        if (!_c.Desktop) Tap(_c, Visible<TabItem>(_c).Last());
        else ClickAt(_c, Visible<AccountButton>(_c).Single());
        _c.Pump(300);
        _c.Shot("server-address");
        var copied = Run("Term_CopyLink") ? Clipboard() : "항목 없음";
        if (_c.Desktop) ClickAt(_c, Visible<AccountButton>(_c).Single());
        var opened = Run("Cluster_OpenWeb") ? Opened() : "항목 없음";
        Close();
        _c.Check("접속한 서버의 주소", $"복사 {address} · 열기 {address}/", $"복사 {copied} · 열기 {opened}", copied == address + Told && opened == address + "/");
        if (!_c.Desktop) Tap(_c, Visible<TabItem>(_c).First()); // 뒤로 가기로 로그아웃하는 다음 검사가 첫 탭에서 시작하게

        bool Run(string key)
        {
            Clear();
            var item = _c.Desktop ? (Control?)Menu().FirstOrDefault(i => i.Header as string == L.T(key)) : Visible<Button>(_c).FirstOrDefault(b => LabelOf(b).StartsWith(L.T(key)));
            if (item is not null) ClickAt(_c, item);
            return item is not null;
        }
    }

    /// <summary>서버 편집 창의 신뢰한 인증서 지문과 [연결 확인]의 결과.</summary>
    private static async Task FingerprintAsync()
    {
        var list = (ProfilesViewModel)_c.Nav.CurrentPage!.DataContext!;
        await _c.Wait(list.EditCommand.ExecuteAsync(list.Profiles[0]));
        _c.WaitFor(() => Shows(_c, "SHA-256"));
        CopyWhole("신뢰한 지문", TextBlocks(_c).First(t => t.Text?.Contains("SHA-256") == true).Text!, "fingerprint");

        var profile = (ProfileEditViewModel)_c.Nav.CurrentPage!.DataContext!;
        profile.Port = $"{_c.Port + 1}"; // 꺼진 서버
        await _c.Wait(profile.VerifyCertificateCommand.ExecuteAsync(null));
        CopyWhole("[연결 확인]이 실패한 까닭", profile.Status, "error-verify");
    }

    /// <summary>PC·태블릿 로그인 화면 — 휴대폰은 창으로 알린다(고를 수 있는 글).</summary>
    private static void LoginError()
    {
        Type(_c, Visible<TextBox>(_c).First(b => b.PasswordChar != default), "wrong");
        Click(_c, "LoginWindow_10");
        var login = (ProfilesViewModel)_c.Nav.CurrentPage!.DataContext!;
        _c.WaitFor(() => login.StatusLevel == StatusLevel.Error);
        CopyWhole("로그인 실패", login.Status!, "error-login");
    }

    private static void CopyWhole(string name, string error, string shot)
    {
        var text = _c.Window.GetVisualDescendants().OfType<TextBlock>().First(t => t is { IsEffectivelyVisible: true, Name: not "Announcer" } && t.Text == error);
        var menu = Press(text, 3);
        _c.Shot(shot);
        var copied = Choose("Common_Copy");
        _c.Check(name, "[복사] → 글 전체", $"[{menu}] → {copied}", menu.Length > 0 && copied == error + Told);
    }

    /// <summary>메모의 링크 창과 열지 못한 창의 [주소 복사], 코드 조각의 [복사].</summary>
    private static async Task MemoAsync(object? home)
    {
        const string address = "https://grafana.example.lan/d/abc?orgId=1";
        const string code = "docker compose pull\n\ndocker compose up -d\ndocker image prune -f\njournalctl -fu docker";
        FakeConfig(_c, 100, $"description=# web-01\n관리 페이지: [그라파나]({address})\n\n```\n{code}\n```\n끝");
        if (_c.Desktop) await OpenAsync(_c, 100, "summary");
        else await _c.Wait(AppServices.Navigator.PushAsync(new GuestDetailViewModel(_c.Session, Guest(_c, 100))));
        _c.WaitFor(() => Link() is not null && Shows(_c, "2001:db8::21")); // 주소가 오면 메모가 아래로 밀린다
        _c.Pump(500);

        OpenLink();
        _c.Shot("memo-link");
        var asked = DialogButtons();
        var copied = Pick("Term_CopyLink");
        _c.Check("메모의 링크 창", "[주소 복사] → 주소만 · 창이 닫힘", $"[{asked}] → {copied} · 창 {AppServices.Dialogs.IsDialogOpen}",
            asked == Names("Term_CopyLink", "Common_Cancel", "Mb_OpenLink") && copied == address + Told && !AppServices.Dialogs.IsDialogOpen);

        OpenLink();
        AppServices.Dialogs.Current!.ConfirmCommand.Execute(null); // 헤드리스에는 브라우저가 없다
        _c.WaitFor(() => AppServices.Dialogs.Current?.Message == L.T("Mb_OpenLinkFailed", address));
        _c.Pump(300);
        _c.Shot("memo-link-failed");
        asked = DialogButtons();
        copied = Pick("Term_CopyLink");
        _c.Check("링크를 열지 못한 창", "[주소 복사]·[닫기] → 주소만", $"[{asked}] → {copied}", asked == Names("Common_Close", "Term_CopyLink") && copied == address + Told);
        AppServices.Dialogs.HandleBack();

        var cut = _c.Desktop ? 0 : CodeButtons().Count;
        if (!_c.Desktop) ClickAt(_c, Visible<Button>(_c).First(b => b.Classes.Contains("link") && b.Content as string == L.T("Common_More")));
        _c.Pump(300);
        Visible<MarkdownView>(_c).First().BringIntoView();
        _c.Shot("memo-code");
        copied = CodeButtons().Count == 0 ? "단추 없음" : Pick(CodeButtons()[0]);
        _c.Check("메모의 코드 조각", "[복사] → 빈 줄까지 그대로 · 앞부분만 보일 때는 단추 없음", $"{copied.Replace("\n", "⏎")} · 앞부분 {cut}개", copied == code + Told && cut == 0);
        await HomeAsync(_c, home);
        FakeConfig(_c, 100, "description= ");

        SelectableTextBlock? Link() => Visible<MarkdownView>(_c).SelectMany(v => v.GetVisualDescendants().OfType<SelectableTextBlock>())
            .FirstOrDefault(t => t.Inlines?.Text?.Contains("그라파나") == true);

        void OpenLink()
        {
            var text = Link()!;
            text.BringIntoView();
            _c.Window.MouseMove(default); // 떠 있던 툴팁이 누르기를 가로챈다
            _c.Pump(200);
            var at = CenterOf(text, text.Inlines!.Text!.IndexOf("그라파나", StringComparison.Ordinal) + 1);
            _c.Window.MouseMove(at);
            _c.Window.MouseDown(at, MouseButton.Left);
            _c.Window.MouseUp(at, MouseButton.Left);
            _c.WaitFor(() => AppServices.Dialogs.IsDialogOpen);
            _c.Pump(300);
        }

        List<Button> CodeButtons() => [.. Visible<MarkdownView>(_c).SelectMany(v => v.GetVisualDescendants().OfType<Button>())];
    }

    /// <summary>로그·표·상세 시트에 나온 주소를 복사하고 연다. 손에 드는 기기의 로그는 줄을 바꿔 다 보인다.</summary>
    private static async Task AddressesAsync(object? home)
    {
        const string first = "https://enterprise.proxmox.com/debian/pve";
        const string second = "https://pve.proxmox.com/wiki/Package_Repositories";
        const string start = "starting apt-get update";
        const string refused = $"Err:5 {first} trixie InRelease 401 Unauthorized [IP: 212.224.123.70 443] ({second}), the repository is not signed and can not be used until a valid subscription key has been uploaded";
        await _c.Wait(AppServices.Navigator.PushViewAsync("로그", new LogView([start, refused], "log")));
        _c.Pump(500);
        var line = Find<LogLine>(refused);
        var rows = line.TextLayout.TextLines.Count;
        _c.Check("긴 로그 줄", PlatformInfo.IsTouch ? "줄을 바꿔 다 보임" : "한 줄(옆으로 민다)", $"{rows}줄", rows > 1 == PlatformInfo.IsTouch);

        var items = Names("Tables_CopyLine", "Task_LogCopyAll");
        var brief = Find<LogLine>(start);
        var plain = PressAt(brief.TranslatePoint(new Point(brief.TextLayout.Width + 40, brief.Bounds.Height - 2), _c.Window)!.Value); // 글자 밖이어도 그 줄이다
        Close();
        var menu = Press(line, refused.IndexOf(second, StringComparison.Ordinal) + 10);
        _c.Shot("log-address");
        var there = Choose("Term_CopyLink");
        Press(line);
        var nearest = Choose("Term_CopyLink");
        Press(line);
        var opened = OpenAddress();
        _c.Check("주소가 있는 로그 줄", "[주소 복사]·[주소 열기] — 누른 자리의 주소, 아니면 첫 주소", $"[{menu}] → {there} · {nearest} · 열기 {opened} · 짧은 줄의 옆 [{plain}]",
            menu == items + " | " + Names("Term_CopyLink", "Tables_OpenAddress") && there == second + Told && nearest == first + Told && opened == first && plain == items);
        await HomeAsync(_c, home);

        await OpenNodeAsync(_c, "pve1", "NodeTab_Updates");
        ClickAt(_c, SubTab(_c, "NodeApt_Repositories"));
        _c.WaitFor(() => Shows(_c, _c.Desktop ? first : "pve-enterprise"));
        _c.Pump(500);
        if (!_c.Desktop)
        {
            Tap(_c, Visible<ListBoxItem>(_c).First(i => i.Parent is ListBox list && list.Classes.Contains("cards") && LabelOf(i).Contains("pve-enterprise")));
            _c.WaitFor(() => AppServices.Dialogs.IsSheetOpen);
            _c.Pump(500);
            var row = Visible<TextBlock>(_c).Last(t => t.Text == "deb").FindAncestorOfType<Border>()!;
            row.BringIntoView();
            _c.Pump(200);
            PressAt(row.TranslatePoint(new Point(row.Bounds.Width - 30, 5), _c.Window)!.Value); // 맨 끝에는 스크롤 막대가 있다
            var end = Choose("Common_Copy");
            _c.Check("상세 시트의 짧은 값", "줄의 오른쪽 끝을 눌러도 deb", end, end == "deb" + Told);
        }

        var value = Visible<TextBlock>(_c).Last(t => t.Text == first);
        menu = Press(value, 5);
        _c.Shot("cell-address");
        opened = OpenAddress();
        _c.Check(_c.Desktop ? "표의 값이 주소" : "상세 시트의 값이 주소", "[주소 열기]", $"[{menu}] → {opened}", menu.EndsWith(L.T("Tables_OpenAddress")) && opened == first);
        if (AppServices.Dialogs.IsSheetOpen) AppServices.Dialogs.CloseSheets();
        await HomeAsync(_c, home);
    }

    /// <summary>떠 있는 메뉴의 [주소 열기].</summary>
    /// <summary>복구 코드처럼 비밀인 글 — 복사하면 클립보드 기록에 남기지 말라는 표시가 붙는다.</summary>
    private static async Task SecretTextAsync(object? home)
    {
        var marked = new List<bool>();
        foreach (var secret in new[] { false, true })
        {
            TextViewWindow.ShowModal(null, "코드", "1234-5678\n9abc-def0", secret);
            _c.Pump(500);
            Click(_c, "Task_LogCopyAll");
            var formats = _c.Window.Clipboard!.GetDataFormatsAsync();
            _c.WaitFor(() => formats.IsCompleted);
            marked.Add(Clipboard().Contains("9abc-def0") && formats.Result.Any(f => f.Identifier.Contains("passwordManagerHint") || f.Identifier.Contains("Monitor") || f.Identifier.Contains("Concealed")));
            await HomeAsync(_c, home);
        }

        _c.Check("비밀인 글 복사", "그 글에만 비밀 표시", string.Join(" / ", marked), marked is [false, true]);
    }

    private static string OpenAddress()
    {
        if (Menu().FirstOrDefault(i => i.Header as string == L.T("Tables_OpenAddress")) is not { } item)
        {
            Close();
            return "항목 없음";
        }

        ClickAt(_c, item);
        return Opened();
    }

    /// <summary>열려던 주소 — 헤드리스에는 브라우저가 없어 열지 못했다는 창에 보인다.</summary>
    private static string Opened()
    {
        _c.WaitFor(() => AppServices.Dialogs.IsDialogOpen);
        var message = AppServices.Dialogs.Current!.Message;
        AppServices.Dialogs.HandleBack();
        _c.Pump(300);
        return message.Split('\n')[^1];
    }

    private static List<Button> DialogButtonList() => [.. _c.Window.GetVisualDescendants().OfType<DialogLayer>().SelectMany(l => l.GetVisualDescendants().OfType<Button>()).Where(b => b.IsEffectivelyVisible)];

    private static string DialogButtons() => string.Join(" | ", DialogButtonList().Select(LabelOf));

    private static string Names(params string[] keys) => string.Join(" | ", keys.Select(L.T));

    /// <summary>대화상자의 단추를 눌러 클립보드에 들어간 글과 알림.</summary>
    private static string Pick(string key) => DialogButtonList().FirstOrDefault(b => LabelOf(b) == L.T(key)) is { } button ? Pick(button) : "단추 없음";

    private static string Pick(Button button)
    {
        Clear();
        ClickAt(_c, button);
        return Clipboard();
    }

    private const string Untouched = "(그대로)";

    /// <summary>복사한 글 뒤에 붙는 알림.</summary>
    private static string Told => " · " + L.T("Common_Copied");

    private static T Find<T>(string text) where T : TextBlock =>
        _c.Window.GetVisualDescendants().OfType<T>().First(t => t.IsEffectivelyVisible && t.Text == text);

    /// <summary>글자 위를 눌러 메뉴를 연다.</summary>
    private static string Press(TextBlock text, int index = 0)
    {
        text.BringIntoView();
        _c.Pump(200);
        return PressAt(CenterOf(text, index));
    }

    /// <summary>그 글자의 한가운데(창 기준).</summary>
    private static Point CenterOf(TextBlock text, int index) =>
        text.TranslatePoint(text.TextLayout.HitTestTextPosition(index).Center + new Point(text.Padding.Left, text.Padding.Top), _c.Window)!.Value;

    /// <summary>길게(PC 는 오른쪽 단추로) 눌러 뜬 메뉴 — 꺼진 것은 괄호로.</summary>
    private static string PressAt(Point at)
    {
        if (PlatformInfo.IsTouch)
        {
            var finger = _c.Window.TouchBegin(at, RawInputModifiers.None);
            TablesChecks.RunTimers(_c, 900);
            _c.Window.TouchEnd(finger, at, RawInputModifiers.None);
        }
        else
        {
            _c.Window.MouseMove(at);
            _c.Window.MouseDown(at, MouseButton.Right);
            _c.Window.MouseUp(at, MouseButton.Right);
        }

        TablesChecks.RunTimers(_c, 400);
        return string.Join(" | ", Menu().Select(i => i.IsEffectivelyEnabled ? i.Header : $"({i.Header})"));
    }

    private static List<MenuItem> Menu() => [.. _c.Window.GetVisualDescendants().OfType<MenuItem>().Where(i => i.IsEffectivelyVisible)];

    /// <summary>떠 있는 메뉴에서 골라 클립보드에 들어간 글과 알림 — 없으면 메뉴만 닫는다.</summary>
    private static string Choose(string key)
    {
        Clear();
        if (Menu().FirstOrDefault(i => i.Header as string == L.T(key)) is { } item) ClickAt(_c, item);
        Close();
        return Clipboard();
    }

    private static void Clear()
    {
        AppServices.Dialogs.Toast(Untouched);
        var set = _c.Window.Clipboard!.SetTextAsync(Untouched);
        _c.WaitFor(() => set.IsCompleted);
    }

    private static string Clipboard()
    {
        var read = _c.Window.Clipboard!.TryGetTextAsync();
        _c.WaitFor(() => read.IsCompleted);
        return $"{read.Result} · {AppServices.Dialogs.ToastText}";
    }

    private static void Close()
    {
        if (Menu().Count == 0) return;

        _c.Window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
        _c.Window.KeyRelease(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
        _c.Pump(200);
    }
}
