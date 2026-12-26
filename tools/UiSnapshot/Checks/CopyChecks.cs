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
        if (c.Desktop) await LoginErrorAsync(); // 로그아웃한다 — 마지막에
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
        var expected = string.Join(" | ", new[] { "Common_Cut", "Common_Copy", "Common_Paste" }.Select(L.T));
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
        CopyWhole("작업 로그의 실패한 까닭", ((TaskLogViewModel)_c.Nav.CurrentPage!.DataContext!).TaskItem.Status!, "error-tasklog");
        _c.Fake("power_fail=&power_ms=1500");
        await HomeAsync(_c, home);
    }

    /// <summary>PC·태블릿 로그인 화면 — 휴대폰은 창으로 알린다(고를 수 있는 글).</summary>
    private static async Task LoginErrorAsync()
    {
        await LoginChecks.LogoutAsync(_c);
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
        var box = text.TextLayout.HitTestTextPosition(index);
        return PressAt(text.TranslatePoint(box.Center + new Point(text.Padding.Left, text.Padding.Top), _c.Window)!.Value);
    }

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
        AppServices.Dialogs.Toast(Untouched);
        var set = _c.Window.Clipboard!.SetTextAsync(Untouched);
        _c.WaitFor(() => set.IsCompleted);
        if (Menu().FirstOrDefault(i => i.Header as string == L.T(key)) is { } item) ClickAt(_c, item);
        Close();
        return Clipboard();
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
