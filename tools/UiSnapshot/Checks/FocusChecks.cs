using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using ProxmoxClient.Core.Settings;
using ProxmoxClient.Core.Vnc;
using ProxmoxClient.Presentation.Shared;
using ProxmoxClient.UI.Localization;
using ProxmoxClient.UI.Platform;
using ProxmoxClient.UI.Services;
using ProxmoxClient.UI.ViewModels;
using ProxmoxClient.UI.Views.Console;
using ProxmoxClient.UI.Views.Guest;
using ProxmoxClient.UI.Views.Login;
using ProxmoxClient.UI.Views.Settings;
using ProxmoxClient.UI.Views.Shared;
using static UiSnapshot.Checks.Screen;

namespace UiSnapshot.Checks;

/// <summary>휠과 초점 — 스크롤하다가 값을 바꾸지 않고, Tab 은 눈에 보이는 차례로 간다.</summary>
public static class FocusChecks
{
    public static async Task RunAsync(CheckContext c)
    {
        var home = c.Nav.CurrentPage;
        await WheelAsync(c);
        if (c.Desktop) await DateWheelAsync(c);
        await HomeAsync(c, home);
        if (!PlatformInfo.IsTouch) await TabOrderAsync(c, home);
        await WizardAsync(c, home);
        if (PlatformInfo.IsTouch) return;

        await LoginChecks.LogoutAsync(c); // 맨 끝에
        TabOrder(c, "로그인");
    }

    private static async Task TabOrderAsync(CheckContext c, Page? home)
    {
        var guest = c.Main!.Guests.First(g => g.VmId == 100);
        c.Main.SelectedGuest = guest;
        c.Pump(800);
        TabOrder(c, "메인");
        await OpenAsync(c, 100, "monitor");
        TabOrder(c, "모니터");
        await HomeAsync(c, home);
        await OpenAsync(c, 100, "firewall");
        ClickAt(c, Visible<CheckBox>(c).First(b => b.FindAncestorOfType<DataGridRow>() is null)); // 바꿔야 [옵션 적용]이 켜진다
        TabOrder(c, "방화벽");
        await HomeAsync(c, home);
        await OpenAsync(c, 100, "hardware");
        Click(c, "GuestHardware_Quick");
        c.Pump(500);
        TabOrder(c, "간편 설정");
        await HomeAsync(c, home);
        await OpenAsync(c, 100, "options");
        HardwareChecks.OpenRow(c, L.T("GuestSettingsWindow_09"));
        c.WaitFor(() => AppServices.Dialogs.IsSheetOpen);
        c.Pump(300);
        TabOrder(c, "부팅 순서", c.Window);
        Click(c, "Common_Cancel");
        await HomeAsync(c, home);
        await OpenAsync(c, 100, "summary");
        OpenTab(c, "GuestFiles_Toggle");
        Confirm(c);
        c.WaitFor(() => Shows(c, "etc"));
        TabOrder(c, "파일");
        await HomeAsync(c, home);
        await OpenNodeAsync(c, "pve1", "NodeTab_Syslog");
        c.Pump(500);
        TabOrder(c, "시스템 로그");
        await HomeAsync(c, home);
        await PushAsync(new AppSettingsPage(new AppSettings()), "설정");
        await PushAsync(new ConsoleSettingsPage(new ConsoleSettings()), "콘솔 설정");
        await PushAsync(new CloneWindow(c.Session.Api, guest), "복제");
        await PushAsync(new ProfileRegisterView(), "서버 추가");
        var profile = c.Session.Profile.Clone();
        profile.UseVpn = true;
        await c.Wait(AppServices.Navigator.PushAsync(new ProfileEditViewModel(profile)));
        c.Pump(500);
        TabOrder(c, "서버 편집");
        await HomeAsync(c, home);
        typeof(AppServices).Assembly.GetType("ProxmoxClient.UI.Views.Files.SshKeySetupWindow")!.GetMethod("ShowAsync")!
            .Invoke(null, ["/home/me/.ssh/id_ed25519", null, "root", false, false, AppServices.Navigator]);
        c.Pump(500);
        TabOrder(c, "SSH 키");
        await HomeAsync(c, home);

        async Task PushAsync(Control view, string name)
        {
            await c.Wait(AppServices.Navigator.PushViewAsync(name, view));
            c.Pump(500);
            TabOrder(c, name);
            await HomeAsync(c, home);
        }
    }

    /// <summary>만들기 창 — 열면 첫 칸에 초점(손가락 화면은 키보드가 올라오지 않게 두지 않는다).</summary>
    private static async Task WizardAsync(CheckContext c, Page? home)
    {
        await GuestChecks.OpenWizardAsync(c, "create-vm");
        c.Pump(300);
        var focused = c.Window.FocusManager!.GetFocusedElement();
        c.Shot("wizard-focus");
        c.Check("만들기 창을 열면", PlatformInfo.IsTouch ? "초점 없음" : "첫 칸(노드)에 초점", $"{(focused as Control)?.GetType().Name ?? "없음"}",
            focused == (PlatformInfo.IsTouch ? null : Combo(c, "Wz_Node")));
        Click(c, "Wizard_Next");
        c.Pump(500);
        if (!PlatformInfo.IsTouch) TabOrder(c, "만들기 창 · OS");
        await HomeAsync(c, home);
    }

    /// <summary>Tab 을 눌러 한 바퀴 돈다 — 같은 줄에서 왼쪽으로, 또는 같은 단에서 위로 되돌아가지 않는다.</summary>
    private static void TabOrder(CheckContext c, string name, Visual? within = null)
    {
        var page = within ?? c.Nav.CurrentPage!;
        List<(Control Control, Rect Area)> stops = [];
        if (within is null) // 시트는 열릴 때 준 초점에서 시작한다
        {
            c.Window.FocusManager!.Focus(null);
            Tab();
        }

        for (var i = 0; i < 100; i++, Tab())
        {
            // 제목 줄은 화면보다 뒤다
            if (c.Window.FocusManager!.GetFocusedElement() is not Control stop || !page.IsVisualAncestorOf(stop) || stops.Any(s => s.Control == stop)) break;

            if (stop.FindAncestorOfType<DataGridRow>() is null) stops.Add((stop, new Rect(stop.TranslatePoint(default, c.Window)!.Value, stop.Bounds.Size)));
        }

        var back = stops.Zip(stops.Skip(1)).Where(pair => IsBack(pair.First.Area, pair.Second.Area))
            .Select(pair => $"{NameOf(pair.First.Control)} → {NameOf(pair.Second.Control)}").ToList();
        c.Check($"Tab 차례 — {name}", "눈에 보이는 차례", back.Count > 0 ? string.Join(", ", back) : $"{stops.Count}곳", back.Count == 0 && stops.Count > 3);

        void Tab()
        {
            c.Window.KeyPressQwerty(PhysicalKey.Tab, RawInputModifiers.None);
            c.Window.KeyReleaseQwerty(PhysicalKey.Tab, RawInputModifiers.None);
            c.Pump(30);
        }
    }

    private static bool IsBack(Rect from, Rect to) =>
        to.X < from.Right && (to.Bottom <= from.Y + 1 || to.Right <= from.X + 1 && to.Bottom > from.Y && to.Y < from.Bottom);

    private static string NameOf(Control control) =>
        LabelOf(control) is { Length: > 0 } label ? label.Trim() : ToolTip.GetTip(control) as string ?? AutomationProperties.GetName(control) ?? control.GetType().Name;

    /// <summary>닫힌 고르기 칸 위의 휠은 바깥을 스크롤하고, 펼친 목록 위의 휠은 목록을 스크롤한다.</summary>
    private static async Task WheelAsync(CheckContext c)
    {
        var nodes = Enumerable.Range(1, 40).Select(i => ($"{i}", $"pve{i}")).ToList();
        var form = FormDialog.ShowAsync(L.T("Action_Edit"),
        [
            new FormField { Key = "name", LabelKey = "Table_Name" }, // 스크롤해도 아래 칸이 화면에 남는다
            new FormField { Key = "node", LabelKey = "Wz_Node", Kind = FormFieldKind.Choice, Choices = nodes, Initial = "20" },
            new FormField { Key = "note", LabelKey = "Table_Comment", Kind = FormFieldKind.Multiline, Rows = 60 }
        ]);
        c.Pump(300);
        var box = Combo(c, "Wz_Node");
        var outer = box.FindAncestorOfType<ScrollViewer>()!;
        box.Focus();
        Wheel(c, box, -1);
        var (down, movedTo) = (box.SelectedItem, outer.Offset.Y);
        c.Shot("wheel-closed");
        Wheel(c, box, 1);
        c.Check("닫힌 고르기 칸 위의 휠", "값은 그대로, 바깥이 내려갔다 올라옴", $"{down} · {movedTo:0} → {box.SelectedItem} · {outer.Offset.Y:0}",
            down is "pve20" && box.SelectedItem is "pve20" && movedTo > 0 && outer.Offset.Y == 0);

        box.IsDropDownOpen = true;
        c.Pump(300);
        var item = box.GetRealizedContainers().OfType<Control>().First(IsWhole);
        var list = item.FindAncestorOfType<ScrollViewer>()!;
        var from = list.Offset.Y;
        Wheel(c, item, -1);
        c.Shot("wheel-open");
        c.Check("펼친 목록 위의 휠", "목록만 내려감", $"목록 {from:0} → {list.Offset.Y:0} · 바깥 {outer.Offset.Y:0} · {box.SelectedItem}",
            list.Offset.Y > from && outer.Offset.Y == 0 && box.SelectedItem is "pve20");
        box.IsDropDownOpen = false;
        c.Pump(200);
        AppServices.Dialogs.CloseSheet();
        await c.Wait(form);
    }

    /// <summary>작업 기록의 날짜 칸 — 휠로 조회 기간이 바뀌지 않는다.</summary>
    private static async Task DateWheelAsync(CheckContext c)
    {
        await OpenNodeAsync(c, "pve1", "GuestTab_Tasks");
        var period = Visible<ComboBox>(c).First(b => b.Items.Contains(L.T("Tables_PeriodPick")));
        period.SelectedItem = L.T("Tables_PeriodPick");
        c.Pump(500);
        var date = Visible<CalendarDatePicker>(c).First();
        date.SelectedDate = DateTime.Today;
        c.Pump(500);
        Wheel(c, date, 1);
        c.Shot("wheel-date");
        c.Check("날짜 칸 위의 휠", "날짜는 그대로", $"{date.SelectedDate:yyyy-MM-dd}", date.SelectedDate == DateTime.Today);
        date.SelectedDate = null;
        c.Pump(500);
    }

    private static void Wheel(CheckContext c, Control over, double lines)
    {
        var window = TopLevel.GetTopLevel(over)!; // 펼친 목록은 다른 창일 수 있다
        window.MouseWheel(over.TranslatePoint(new Point(over.Bounds.Width / 2, over.Bounds.Height / 2), window)!.Value, new Vector(0, lines));
        c.Pump(200);
    }
}
