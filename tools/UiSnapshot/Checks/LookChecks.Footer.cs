using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using ProxmoxClient.Core.Settings;
using ProxmoxClient.Core.Vnc;
using ProxmoxClient.UI.Localization;
using ProxmoxClient.UI.Platform;
using ProxmoxClient.UI.Services;
using ProxmoxClient.UI.ViewModels;
using ProxmoxClient.UI.Views;
using ProxmoxClient.UI.Views.Controls;
using ProxmoxClient.UI.Views.Guest;
using ProxmoxClient.UI.Views.Guest.Tabs;
using ProxmoxClient.UI.Views.Login;
using ProxmoxClient.UI.Views.Settings;
using ProxmoxClient.UI.Views.Shared;
using ProxmoxClient.UI.Views.SpiceSetup;
using static UiSnapshot.Checks.Screen;

namespace UiSnapshot.Checks;

/// <summary>화면 아래의 확인 줄(DialogFooter) — 순서와 자리, 입력 폭, 남는 알림, Enter·Esc.</summary>
public static partial class LookChecks
{
    /// <summary>확인 줄이 있는 화면 — 여는 법과 주 단추의 이름.</summary>
    private static List<(string Name, string Primary, Func<Task> Open)> FooterScreens(CheckContext c)
    {
        List<(string, string, Func<Task>)> screens =
        [
            ("settings", "AppSettingsWindow_12", () => PushAsync(c, new AppSettingsPage(new AppSettings()))),
            ("console-settings", "AppSettingsWindow_12", () => PushAsync(c, new ConsoleSettingsPage(new ConsoleSettings()))),
            ("clone", "CloneWindow_11", () => PushAsync(c, new CloneWindow(c.Session.Api, Guest(c, 100)))),
            ("wizard", "Wizard_Next", () => GuestChecks.OpenWizardAsync(c, "create-vm")),
            ("backup", "BackupWindow_12", () => PushAsync(c, new BackupTab(c.Session.Api, Guest(c, 100), () => { }))),
            ("backup-tab", "BackupWindow_12", () => OpenSubTabAsync("backup", "BackupList_Now")),
            ("quick-hardware", "AppSettingsWindow_12", () => OpenSubTabAsync("hardware", "GuestHardware_Quick")),
            ("server", c.Desktop ? "AppSettingsWindow_12" : "Common_Save", () => c.Wait(AppServices.Navigator.PushAsync(new ProfileEditViewModel(c.Session.Profile.Clone())))),
            ("spice", SpiceLaunchers.Current.Installer is null ? SpiceLaunchers.Current.Guide.PageButtonKey : "VirtViewerSetupWindow_06", () => PushAsync(c, new SpiceSetupPage()))
        ];
        if (c.Desktop) screens.Add(("register", "ProfileRegisterWindow_06", () => PushAsync(c, new ProfileRegisterView())));
        return screens;

        async Task OpenSubTabAsync(string tab, string subTab)
        {
            await OpenAsync(c, 100, tab);
            Click(c, subTab);
        }
    }

    private static async Task PushAsync(CheckContext c, Control view) => await c.Wait(AppServices.Navigator.PushViewAsync("창", view));

    private static async Task FootersAsync(CheckContext c, Page? home)
    {
        var (width, height) = (c.Window.Width, c.Window.Height);
        foreach (var (name, primary, open) in FooterScreens(c))
        {
            await open();
            c.Pump(900);
            c.Shot("footer-" + name);
            var place = Place(c, primary, out var ok);
            c.Check($"확인 줄 — {name}", c.Desktop ? "칸의 오른쪽 끝에 [취소][주 단추]" : "주 단추 하나가 폭을 채움(48 이상), 취소는 뒤로 가기", place, ok);

            if (c.Desktop) // 가장 좁은 창 — 오른쪽 아래의 알림이 단추 자리까지 온다
            {
                (c.Window.Width, c.Window.Height) = (900, 600);
                c.Pump(400);
            }

            for (var i = 1; i <= 3; i++)
                AppServices.Dialogs.Notify(new Notice("백업 — web-01", $"command 'vzdump 10{i} --mode snapshot' failed: exit code 1") { ActionText = L.T("TaskNotice_OpenLog"), Action = () => Task.CompletedTask });
            AppServices.Dialogs.Toast("저장했습니다");
            c.Pump(500);
            c.Shot($"footer-{name}-notice");
            var footer = Visible<DialogFooter>(c).Single();
            var over = Floating().ToList();
            var covered = over.Count(b => Box(c, b).Intersects(Box(c, footer)));
            var buttons = new[] { footer.Cancel, footer.Primary }.OfType<Button>().Where(b => b.IsEffectivelyVisible && b.IsEffectivelyEnabled).ToList();
            c.Check($"확인 줄 — {name}: 알림이 떠 있을 때", "알림·토스트가 덮지 않고, 누르면 단추에 닿음", $"겹친 것 {covered}/{over.Count} · 닿은 단추 {buttons.Count(b => Reaches(c, b))}/{buttons.Count}",
                over.Count == (c.Desktop ? 4 : 2) && covered == 0 && buttons.Count > 0 && buttons.All(b => Reaches(c, b)));
            foreach (var notice in AppServices.Dialogs.Notices.ToList()) notice.Close();

            if (c.Desktop)
            {
                (c.Window.Width, c.Window.Height) = (1920, 1080);
                c.Pump(400);
                c.Shot($"footer-{name}-1920");
                var widest = Inputs(c).Select(box => box.Width).DefaultIfEmpty().Max();
                c.Check($"확인 줄 — {name}: 1920 폭", $"입력 칸이 {TextScale.Of(680)} 이하이고 단추가 칸 끝에", $"가장 넓은 칸 {widest:0} · {Place(c, primary, out ok)}", widest <= TextScale.Of(680) && ok);
                (c.Window.Width, c.Window.Height) = (width, height);
            }

            await HomeAsync(c, home);
        }

        // 입력 시트도 같은 순서 — 손가락 화면의 단추는 48 이상
        await OpenAsync(c, 100, "firewall");
        Click(c, "Action_Add");
        c.WaitFor(() => AppServices.Dialogs.IsSheetOpen);
        c.Pump(400);
        c.Shot("footer-sheet");
        var (no, yes) = (Box(c, Visible<Button>(c).First(b => LabelOf(b) == L.T("Common_Cancel"))), Box(c, Visible<Button>(c).First(b => LabelOf(b) == L.T("Common_Ok"))));
        var tall = PlatformInfo.IsTouch ? 48 : 40;
        c.Check("입력 시트의 단추", $"[취소][확인], 높이 {tall} 이상", $"취소 {no.Left:0}~{no.Right:0} · 확인 {yes.Left:0}~{yes.Right:0} · 높이 {no.Height:0}/{yes.Height:0}",
            no.Right <= yes.Left && Math.Min(no.Height, yes.Height) >= tall);
        AppServices.Dialogs.HandleBack();
        await HomeAsync(c, home);
        if (!c.Desktop) return;

        // 확인 줄이 닫히거나 다른 화면에 덮이면 알림은 제자리로
        AppServices.Dialogs.Notify(new Notice("백업 — web-01", "exit code 1"));
        c.Pump(400);
        var main = Below();
        await PushAsync(c, new CloneWindow(c.Session.Api, Guest(c, 100)));
        c.Pump(600);
        var lifted = Below();
        await PushAsync(c, new TextBlock { Text = "덮은 화면" });
        c.Pump(600);
        var under = Below();
        await HomeAsync(c, home);
        c.Check("알림의 자리", "확인 줄 위로 비켰다가, 덮이거나 닫히면 제자리", $"메인 {main:0} · 확인 줄 {lifted:0} · 덮임 {under:0} · 닫음 {Below():0}",
            main is > 0 and < 50 && lifted > main && under == main && Below() == main);
        foreach (var notice in AppServices.Dialogs.Notices.ToList()) notice.Close();

        double Below() => c.Window.Height - Box(c, Floating().Single(b => b.Classes.Contains("notice"))).Bottom;

        // 화면 위에 뜬 알림과 토스트
        IEnumerable<Border> Floating() =>
            c.Window.GetVisualDescendants().OfType<Border>().Where(b => b.IsEffectivelyVisible && (b.Classes.Contains("notice") || b.Name == "ToastBubble"));
    }

    /// <summary>화면 키보드의 [완료]는 Enter 로 들어온다 — 다 적기 전에 보내지 않는다. 이어 둔 키보드의 Enter 는 [추가]다.</summary>
    private static async Task DoneKeyAsync(CheckContext c, Page? home)
    {
        var shell = c.Window.GetVisualDescendants().OfType<AppShell>().First();
        await OpenDatacenterAsync(c, "DcTab_Users");
        Click(c, "Action_Add");
        c.WaitFor(() => AppServices.Dialogs.Sheet is not null);
        ClearRequests(c);
        var name = Field(c, "DcUsers_UserName");
        Type(c, name, "kim");
        shell.ApplyKeyboardInset(300);
        c.Pump(300);
        c.Window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
        c.Window.KeyReleaseQwerty(PhysicalKey.Enter, RawInputModifiers.None);
        c.Pump(500);
        var early = Requests(c).Count + SheetErrors(c).Count;
        var typing = name.IsFocused;
        shell.ApplyKeyboardInset(0);
        c.Pump(300);
        c.Shot("done-key");
        ClickAt(c, name);
        c.Window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
        c.Window.KeyReleaseQwerty(PhysicalKey.Enter, RawInputModifiers.None);
        c.Pump(500);
        var sent = Requests(c).Count + SheetErrors(c).Count;
        c.Check("화면 키보드의 [완료]", "추가하지 않고 적던 칸에서 나옴, 이어 둔 키보드의 Enter 는 추가를 누름", $"[완료] {early} · 칸에 남음 {typing} · Enter {sent}", early == 0 && !typing && sent > 0);
        if (AppServices.Dialogs.Sheet is not null) Click(c, "Common_Cancel");
        c.Pump(300);
        if (AppServices.Dialogs.IsDialogOpen) Confirm(c);
        await HomeAsync(c, home);
    }

    /// <summary>Enter 는 주 단추, Esc 는 취소 — 감춘 줄이나 덮인 화면의 단추는 누르지 않는다. 휴대폰의 설정은 check:access 가 본다.</summary>
    private static async Task FooterKeysAsync(CheckContext c, Page? home)
    {
        if (!c.Desktop)
        {
            // 화면 키보드의 [완료]도 Enter 로 들어온다
            await PushAsync(c, new CloneWindow(c.Session.Api, Guest(c, 100)));
            c.Pump(600);
            ClearRequests(c);
            Type(c, Field(c, "CloneWindow_03"), "150");
            Press(PhysicalKey.Enter);
            c.Check("휴대폰에서 적다가 누른 Enter", "복제를 시작하지 않음", $"물음 {AppServices.Dialogs.IsDialogOpen} · 보낸 것 {Requests(c).Count}", !AppServices.Dialogs.IsDialogOpen && Requests(c).Count == 0);
            Press(PhysicalKey.Escape);
            c.Check("휴대폰에 이어 둔 키보드의 Esc", "[취소]가 없어도 화면을 나감", c.Nav.CurrentPage == home ? "나감" : "남음", c.Nav.CurrentPage == home);
            await HomeAsync(c, home);
            await DoneKeyAsync(c, home);
            return;
        }

        if (PlatformInfo.IsTouch) await DoneKeyAsync(c, home);

        // 설정 — 취소하면 그대로, 저장하면 새 값
        var seen = new List<string>();
        foreach (var key in new[] { PhysicalKey.Escape, PhysicalKey.Enter })
        {
            await PushAsync(c, new AppSettingsPage(new AppSettings()));
            c.Pump(400);
            Type(c, Visible<TextBox>(c).First(), "9");
            Press(key);
            var interval = new AppSettingsStore().LoadAsync().GetAwaiter().GetResult().RefreshIntervalSeconds;
            seen.Add($"{key} {(c.Nav.CurrentPage == home ? "닫힘" : "남음")} {interval}초");
            await HomeAsync(c, home);
        }

        c.Check("설정의 Esc·Enter", "Esc 는 저장하지 않고, Enter 는 저장하고 닫음", string.Join(" · ", seen), seen is ["Escape 닫힘 1초", "Enter 닫힘 9초"]);

        // 고르는 칸에 있어도 Enter 는 주 단추 — 목록은 스페이스로 편다
        await PushAsync(c, new BackupTab(c.Session.Api, Guest(c, 100), () => _ = AppServices.Navigator.PopAsync()));
        c.WaitFor(() => Combo(c, "BackupWindow_03").Items.Count > 0);
        c.Pump(400);
        ClearRequests(c);
        var storages = Combo(c, "BackupWindow_03");
        storages.Focus();
        Press(PhysicalKey.Space);
        var spread = storages.IsDropDownOpen;
        Press(PhysicalKey.Escape);
        Press(PhysicalKey.Enter);
        c.WaitFor(() => Requests(c).Count > 0);
        c.Check("고르는 칸의 스페이스·Enter", "스페이스는 목록을 펴고, Enter 는 백업을 시작", $"펼침 {spread} · {Text(Requests(c).Single())}",
            spread && Requests(c).Single()["path"].EndsWith("/vzdump"));
        await HomeAsync(c, home);

        // SFTP 탭은 설정의 확인 줄을 감춘다
        await PushAsync(c, new AppSettingsPage(new AppSettings()));
        c.Pump(400);
        Click(c, "Settings_Sftp");
        c.Pump(400);
        Click(c, "Sftp_Add");
        c.Pump(400);
        Visible<TextBox>(c).First(box => box.IsEffectivelyEnabled).Focus();
        Press(PhysicalKey.Enter);
        c.Shot("footer-settings-sftp");
        c.Check("SFTP 탭에서 Enter", "적던 화면이 그대로", c.Nav.CurrentPage == home ? "설정이 닫힘" : "그대로", c.Nav.CurrentPage != home);
        await HomeAsync(c, home);

        // 마법사 위에 다른 화면(작업 로그 등)이 덮인 동안
        await GuestChecks.OpenWizardAsync(c, "create-vm");
        var wizard = c.Nav.CurrentPage!;
        var first = Visible<TextBlock>(c).First(t => t.Classes.Contains("headline"));
        await PushAsync(c, new TextBlock { Text = "덮은 화면" });
        c.Pump(400);
        var cover = c.Nav.CurrentPage;
        Press(PhysicalKey.Enter);
        Press(PhysicalKey.Escape);
        c.Check("덮인 화면의 단추", "위 화면에서 누른 Enter·Esc 에 움직이지 않음", $"{first.Text} · 위 화면 {(c.Nav.CurrentPage == cover ? "그대로" : "닫힘")}",
            first.Text == L.T("Wz_General") && c.Nav.CurrentPage == cover);
        await BackAsync(c);

        Press(PhysicalKey.Enter);
        var next = first.Text;
        Press(PhysicalKey.Escape);
        c.Check("마법사의 Enter·Esc", "Enter 는 다음 단계, Esc 는 나가기", $"{next} · {(c.Nav.CurrentPage == wizard ? "남음" : "나감")}", next == L.T("Wz_Os") && c.Nav.CurrentPage == home);
        await HomeAsync(c, home);

        // 화면을 연 Enter 를 누르고 있으면 되풀이해 들어온다 — 그 화면의 주 단추까지 누르지 않는다
        await PushAsync(c, new TextBlock { Text = "앞 화면" });
        c.Pump(400);
        c.Window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
        await PushAsync(c, new AppSettingsPage(new AppSettings()));
        c.Pump(400);
        var opened = c.Nav.CurrentPage;
        for (var i = 0; i < 3; i++) c.Window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
        c.Window.KeyReleaseQwerty(PhysicalKey.Enter, RawInputModifiers.None);
        c.Pump(600);
        var held = c.Nav.CurrentPage == opened;
        Press(PhysicalKey.Enter);
        c.Check("화면을 연 Enter 를 누르고 있기", "새 화면은 그대로, 떼었다 누르면 저장하고 닫음", $"{(held ? "그대로" : "닫힘")} → {(c.Nav.CurrentPage == opened ? "그대로" : "닫힘")}",
            held && c.Nav.CurrentPage != opened);
        await HomeAsync(c, home);

        void Press(PhysicalKey key)
        {
            c.Window.KeyPressQwerty(key, RawInputModifiers.None);
            c.Window.KeyReleaseQwerty(key, RawInputModifiers.None);
            c.Pump(600);
        }
    }

    /// <summary>확인 줄의 순서와 자리.</summary>
    private static string Place(CheckContext c, string primaryKey, out bool ok)
    {
        var footer = Visible<DialogFooter>(c).Single();
        var column = Box(c, footer.GetVisualDescendants().OfType<DockPanel>().First());
        var primary = Box(c, footer.Primary!);
        var cancel = footer.Cancel is { IsEffectivelyVisible: true } button ? Box(c, button) : (Rect?)null;
        var inputs = Inputs(c).DefaultIfEmpty(column).ToList();
        var (left, right) = (inputs.Min(box => box.Left), inputs.Max(box => box.Right));
        ok = LabelOf(footer.Primary!) == L.T(primaryKey) && footer.Primary!.GetVisualAncestors().OfType<ScrollViewer>().All(s => s is LowScreenScroll) &&
             Box(c, footer).Bottom <= c.Window.Height && left >= column.Left - 1 && right <= column.Right + 1 && Math.Abs(primary.Right - column.Right) <= 1;
        if (c.Desktop) ok &= (cancel is null || cancel.Value.Right <= primary.Left) && column.Width <= TextScale.Of(680) + 1;
        else ok &= cancel is null && primary.Height >= 48 && (footer.Left.Count > 0 || Math.Abs(primary.Left - column.Left) <= 1);
        return $"{LabelOf(footer.Primary!)} {primary.Left:0}~{primary.Right:0} · 취소 {(cancel is { } box ? $"{box.Left:0}~{box.Right:0}" : "없음")} · 칸 {left:0}~{right:0} · 줄 {column.Left:0}~{column.Right:0}";
    }

    /// <summary>본문의 입력 칸 자리.</summary>
    private static List<Rect> Inputs(CheckContext c) =>
        Visible<Control>(c).Where(x => x is TextBox or ComboBox or CheckBox or Slider && x.FindAncestorOfType<DialogFooter>() is null).Select(x => Box(c, x)).ToList();

    private static Rect Box(CheckContext c, Control target) => new(target.TranslatePoint(default, c.Window)!.Value, target.Bounds.Size);

    /// <summary>실제 마우스로 눌러 그 단추에 닿는지 — 단추의 일은 하지 않는다.</summary>
    private static bool Reaches(CheckContext c, Button button)
    {
        var reached = false;
        c.Window.AddHandler(InputElement.PointerPressedEvent, Stop, RoutingStrategies.Tunnel);
        var at = Box(c, button).Center;
        c.Window.MouseMove(at);
        c.Window.MouseDown(at, MouseButton.Left);
        c.Window.MouseUp(at, MouseButton.Left);
        c.Window.RemoveHandler(InputElement.PointerPressedEvent, Stop);
        c.Pump(50);
        return reached;

        void Stop(object? sender, PointerPressedEventArgs e)
        {
            reached = e.Source is Visual source && (source == button || button.IsVisualAncestorOf(source));
            e.Handled = true;
        }
    }
}
