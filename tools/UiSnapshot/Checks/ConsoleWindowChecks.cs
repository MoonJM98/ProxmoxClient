using System.Reflection;
using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Platform.Storage;
using Avalonia.VisualTree;
using ProxmoxClient.Core.Api;
using ProxmoxClient.Core.Models;
using ProxmoxClient.Core.Profiles;
using ProxmoxClient.Core.Rdp;
using ProxmoxClient.Core.Vnc;
using ProxmoxClient.Presentation.Guest;
using ProxmoxClient.UI.Localization;
using ProxmoxClient.UI.Platform;
using ProxmoxClient.UI.Services;
using ProxmoxClient.UI.ViewModels;
using ProxmoxClient.UI.Views;
using ProxmoxClient.UI.Views.Console;
using ProxmoxClient.UI.Views.Controls;
using ProxmoxClient.UI.Views.Main;
using ProxmoxClient.UI.Views.Terminal;
using SkiaSharp;

namespace UiSnapshot.Checks;

/// <summary>
///     콘솔·터미널 — 전원, 다시 연결, 터미널 찾기·저장·글자 크기, PC 는 여러 창(대화상자 자리·키·전체 화면·닫기 확인),
///     휴대폰·태블릿은 여는 방식·조작 안내·고정 키·뒤로 가기 확인.
/// </summary>
public static class ConsoleWindowChecks
{
    private static CheckContext _c = null!;
    private static string _out = string.Empty, _log = string.Empty;

    public static async Task RunAsync(CheckContext c)
    {
        _c = c;
        var args = Environment.GetCommandLineArgs();
        _out = args[Array.IndexOf(args, "--out") + 1];
        _log = args[Array.IndexOf(args, "--serverlog") + 1];
        if (PlatformInfo.IsTouch)
        {
            await TouchConsoleAsync();
            await TouchTerminalAsync();
            await TokenAsync(_c.Cluster.Guests);
            return;
        }

        var main = c.Main!;
        ConsoleWindows.IsEnabled = true;
        ConsoleWindows.FollowMain(c.Window); // 앱에서는 App 이 건다
        await TokenAsync(main.Guests);
        await PowerAsync(main);
        await ReconnectAsync(main);
        await TerminalToolsAsync();
        await ContainerAsync();
        await CephInstallAsync();
        await RdpSizeAsync();
        await WindowsAsync(main); // 마지막에 서버를 떠난다
    }

    /// <summary>API 토큰으로 접속 — 세션 티켓이 드는 VNC·터미널은 열지 않고 까닭을 알린다. 되는 SPICE 로는 갈 수 있다.</summary>
    private static async Task TokenAsync(IReadOnlyList<PveResource> guests)
    {
        var profile = _c.Session.Profile.Clone();
        (profile.AuthMode, profile.ApiTokenId) = (AuthMode.ApiToken, "root@pam!pc");
        profile.ApiTokenSecret = SecureStringHelper.FromString("secret");
        using var session = new ServerSession(new ProxmoxApiClient(profile), profile, "9.0");
        typeof(ServerSession).GetProperty(nameof(ServerSession.Permissions))!.SetValue(session, PermissionsInfo.Admin);
        var (vm, ct, page) = (guests.First(g => g.VmId == 100), guests.First(g => g.VmId == 200), _c.Nav.CurrentPage);

        var told = new List<string>();
        foreach (var (name, open) in new (string, Func<Task>)[]
                 {
                     ("VM", () => ConsoleLauncher.OpenGuestAsync(session, vm)), ("CT", () => ConsoleLauncher.OpenGuestAsync(session, ct)),
                     ("VNC", () => ConsoleLauncher.OpenAsync(session, vm, ConsoleProtocol.Vnc)), ("직렬", () => ConsoleLauncher.OpenSerialAsync(session, vm)),
                     ("셸", () => ConsoleLauncher.OpenNodeShellAsync(session.Api, "pve1"))
                 })
        {
            AppServices.Dialogs.Toast("-");
            var opening = open();
            _c.WaitFor(() => opening.IsCompleted || AppServices.Dialogs.IsSheetOpen);
            _c.Pump(300);
            if (told.Count == 0) Shot(_c.Window, "token-vm");
            if (AppServices.Dialogs.Sheet is { } sheet) // 휴대폰은 여는 방식을 고른다
            {
                var ways = sheet.GetVisualDescendants().OfType<Button>().Where(b => b.IsEffectivelyEnabled).Select(b => b.Content as string);
                var reason = sheet.GetVisualDescendants().OfType<TextBlock>().Any(t => t.Text == L.T("Con_NeedsPassword"));
                told.Add($"{name}: {string.Join("·", ways)} {(reason ? "까닭" : "까닭 없음")}");
                AppServices.Dialogs.CloseSheet();
            }
            else
            {
                told.Add($"{name}: {(AppServices.Dialogs.ToastText == L.T("Con_NeedsPassword") ? "까닭" : AppServices.Dialogs.ToastText)}");
            }

            await _c.Wait(opening);
            if (_c.Nav.CurrentPage != page || ConsoleWindows.All.Count > 0) told[^1] += " 열림";
            foreach (var window in ConsoleWindows.All.ToList()) window.Close();
            while (_c.Nav.CurrentPage != page) await _c.Wait(_c.Nav.PopAsync());
        }

        var vmTold = _c.Desktop ? "VM: 까닭" : $"VM: SPICE·{L.T("Common_Close")} 까닭";
        _c.Check("API 토큰으로 콘솔", "열 수 없는 까닭을 알리고, 휴대폰의 고르기에는 되는 SPICE 가 남는다", $"{string.Join(", ", told)} · 단추 {GuestTasks.CanOpenConsole(session, ct)}",
            told.SequenceEqual([vmTold, "CT: 까닭", "VNC: 까닭", "직렬: 까닭", "셸: 까닭"]) && GuestTasks.CanOpenConsole(session, ct));
    }

    /// <summary>휴대폰·태블릿 콘솔 — 앱 화면 안의 페이지. 꺼진 게스트, 여는 방식 고르기, 조작 안내, 버블 메뉴, 고정 키, 화면 저장.</summary>
    private static async Task TouchConsoleAsync()
    {
        await _c.Wait(new ConsoleSettingsStore().UpdateAsync(s => s with { TouchGuideShown = false }));
        var guest = _c.Cluster.Guests.First(g => g.VmId == 102);
        if (_c.Desktop)
        {
            await _c.Wait(ConsoleLauncher.OpenAsync(_c.Session, guest, ConsoleProtocol.Vnc)); // 태블릿은 PC 와 같은 메뉴에서 고른다
        }
        else
        {
            var detail = new GuestDetailViewModel(_c.Session, guest);
            await _c.Wait(AppServices.Navigator.PushAsync(detail));
            _c.Pump(500);
            Shot(_c.Window, "phone-guest-off");
            Click(_c.Window.GetVisualDescendants().OfType<Button>().First(b => b.Command == detail.OpenConsoleCommand));
            _c.WaitFor(() => AppServices.Dialogs.IsSheetOpen);
            _c.Pump(300);
            Shot(_c.Window, "phone-choose");
            var ways = AppServices.Dialogs.Sheet!.GetVisualDescendants().OfType<Button>().Select(b => b.Content as string).ToList();
            _c.Check("꺼진 게스트의 [콘솔]", "단추가 있고, RDP 디스플레이면 RDP·VNC 중에 고른다", string.Join(" / ", ways),
                ways.SequenceEqual([L.T("Console_KindRdp"), L.T("Console_KindVnc"), L.T("Common_Close")]));
            Click(ButtonOf(_c.Window, L.T("Console_KindVnc")));
            _c.Pump(500);
        }

        var page = (ConsolePage)_c.Nav.CurrentPage!;
        var vm = (ConsoleViewModel)page.DataContext!;
        _c.WaitFor(() => vm.IsGuestOff);
        _c.Pump(200);
        Shot(_c.Window, "touch-off");
        Click(ButtonOf(_c.Window, L.T("GuestPower_Start")));
        Answer(_c.Window, GuestPowerRules.Label(GuestPowerAction.Start));
        _c.WaitFor(() => vm.IsConnected && AppServices.Dialogs.IsSheetOpen, 10000);
        _c.Pump(300);
        Shot(_c.Window, "touch-guide");
        _c.Check("꺼진 VM 켜기 → 조작 안내", "저절로 연결되고, 처음 연결하면 손가락 조작을 알려 준다",
            $"연결 {vm.IsConnected} · 안내 {AppServices.Dialogs.IsSheetOpen}", vm.IsConnected && AppServices.Dialogs.IsSheetOpen);
        Click(ButtonOf(_c.Window, L.T("Common_Close")));
        await _c.Wait(vm.ReconnectAsync());
        _c.WaitFor(() => vm.IsConnected);
        _c.Pump(500);
        _c.Check("다시 연결", "조작 안내는 다시 뜨지 않는다", $"연결 {vm.IsConnected} · 안내 {AppServices.Dialogs.IsSheetOpen}",
            vm.IsConnected && !AppServices.Dialogs.IsSheetOpen);

        Click(page.GetVisualDescendants().OfType<FloatingBubble>().Single());
        ServerLog("RFB");
        Pick(_c.Window, L.T("Con_SendKeys"), "Alt+Tab", "touch-menu-keys");
        var keys = string.Join(" ", ServerLog("RFB qkey").Select(KeyCode));
        _c.Check("키 보내기 Alt+Tab", "Alt↓ Tab↓ Tab↑ Alt↑", keys, keys == "↓0x38 ↓0xf ↑0xf ↑0x38");
        Click(KeyOf(page, "Shift"));
        Click(KeyOf(page, "Tab"));
        keys = string.Join(" ", ServerLog("RFB qkey").Select(KeyCode));
        _c.Check("Shift 한 번 + Tab", "다음 키 하나에만 붙는다", keys, keys == "↓0x2a ↓0xf ↑0xf ↑0x2a" && KeyOf(page, "Shift") is ToggleButton { IsChecked: false });
        Click(KeyOf(page, "Alt"));
        Click(KeyOf(page, "Alt"));
        Shot(_c.Window, "touch-sticky");
        Click(KeyOf(page, "Tab"));
        Click(KeyOf(page, "Tab"));
        Click(KeyOf(page, "Alt"));
        keys = string.Join(" ", ServerLog("RFB qkey").Select(KeyCode));
        _c.Check("Alt 두 번 + Tab 두 번 + Alt", "다시 누를 때까지 Alt 를 눌러 둔다", keys, keys == "↓0x38 ↓0xf ↑0xf ↓0xf ↑0xf ↑0x38");
        Click(KeyOf(page, "⋯"));
        Shot(_c.Window, "touch-more-keys");
        Click(KeyOf(page, "⋯"));
        Click(ButtonOf(_c.Window, L.T("Con_Power")));
        Shot(_c.Window, "touch-menu-power");
        Click(page.GetVisualDescendants().OfType<VncSurface>().Single()); // 메뉴 닫기

        var more = page.GetVisualDescendants().OfType<Button>().First(b => ToolTip.GetTip(b) as string == L.T("Common_More"));
        Pick(more, L.T("Con_Guide"), "touch-menu-more");
        _c.Check("[더 보기] 조작 안내", "언제든 다시 볼 수 있다", $"{AppServices.Dialogs.IsSheetOpen}", AppServices.Dialogs.IsSheetOpen);
        Click(ButtonOf(_c.Window, L.T("Common_Close")));
        CheckScreenFile(vm, () => Pick(more, L.T("Con_SaveScreen")), _c.Window);

        await _c.Wait(_c.Nav.PopAsync()); // 기기의 뒤로 가기
        _c.Check("콘솔에서 뒤로 가기", "묻지 않고 닫힌다", $"대화상자 {AppServices.Dialogs.IsDialogOpen}",
            _c.Nav.CurrentPage != page && !AppServices.Dialogs.IsDialogOpen);
    }

    /// <summary>휴대폰·태블릿 터미널 — 도구 막대, 찾기, 글자 크기 저장, 뒤로 가기 확인.</summary>
    private static async Task TouchTerminalAsync()
    {
        await _c.Wait(ConsoleLauncher.OpenGuestAsync(_c.Session, _c.Cluster.Guests.First(g => g.VmId == 200)));
        var page = (TerminalPage)_c.Nav.CurrentPage!;
        var vm = (TerminalViewModel)page.DataContext!;
        _c.WaitFor(() => vm.IsConnected);
        _c.Pump(500);
        Shot(_c.Window, "touch-terminal");
        Find(_c.Window, page, "touch-find");
        if (!_c.Desktop)
        {
            var more = page.GetVisualDescendants().OfType<Button>().First(b => ToolTip.GetTip(b) as string == L.T("Common_More"));
            var before = page.Terminal.TerminalFontSize;
            Pick(more, L.T("Terminal_FontLarger"), "touch-terminal-more");
            _c.Pump(700);
            var load = new ConsoleSettingsStore().LoadAsync();
            await _c.Wait(load);
            var saved = load.Result;
            _c.Check("글자 크게(휴대폰)", "1 크게, PC 크기와 따로 기억", $"{before} → {page.Terminal.TerminalFontSize} · 저장 {saved.PhoneTerminalFontSize} · PC {saved.TerminalFontSize}",
                page.Terminal.TerminalFontSize == before + 1 && saved.PhoneTerminalFontSize == before + 1 && saved.TerminalFontSize == new ConsoleSettings().TerminalFontSize);
            await _c.Wait(new ConsoleSettingsStore().UpdateAsync(s => s with { PhoneTerminalFontSize = null }));
        }

        var back = _c.Window.GetVisualDescendants().OfType<Button>().First(b => b.Name == "PART_BackButton" && b.IsEffectivelyVisible);
        Click(back);
        Shot(_c.Window, "touch-leave-confirm");
        _c.Check("터미널에서 뒤로 가기", "연결된 셸을 끊어도 되는지 묻는다", $"대화상자 {DialogIn(_c.Window)} · 화면 그대로 {_c.Nav.CurrentPage == page}",
            DialogIn(_c.Window) && _c.Nav.CurrentPage == page);
        Answer(_c.Window, L.T("Common_Cancel"));
        _c.Check("취소", "셸 연결 유지", $"{vm.IsConnected}", vm.IsConnected && _c.Nav.CurrentPage == page);
        ServerLog("TERM");
        Click(back);
        Answer(_c.Window, L.T("MainWindow_02"));
        _c.WaitFor(() => _c.Nav.CurrentPage != page);
        _c.Check("끊고 나가기", "화면이 닫히고 셸도 끝남", string.Join(" ", ServerLog("TERM closed")), _c.Nav.CurrentPage != page && !vm.IsConnected);
    }

    /// <summary>터미널 도구 — 찾기, 전체 복사, 파일로 저장, 글자 크기 기억, 끝까지 끌어 고르기, 전체 화면.</summary>
    private static async Task TerminalToolsAsync()
    {
        await _c.Wait(ConsoleLauncher.OpenNodeShellAsync(_c.Session.Api, "pve1"));
        var window = Connected(0);
        var page = window.GetVisualDescendants().OfType<TerminalPage>().Single();
        Find(window, page, "terminal-find");

        Pick(window, L.T("Common_More"), L.T("Con_CopyAll"), "terminal-menu-more");
        var copied = await window.Clipboard!.TryGetTextAsync() ?? string.Empty;
        _c.Check("전체 복사", "지난 출력(1~300)까지 모두", $"{copied.Split('\n').Length}줄", copied.Contains("\n1\n2\n3\n") && copied.Contains("\n299\n300\n"));
        SavePicker.Use(window);
        Pick(window, L.T("Common_More"), L.T("Con_SaveOutput"));
        var saved = File.ReadAllText(SavePicker.Saved!);
        _c.Check("출력을 파일로 저장", "전체 복사와 같은 내용", $"{Path.GetFileName(SavePicker.Saved)} · {saved.Length}자", saved.TrimEnd() == copied.TrimEnd());

        // 끌어 고르기 — 위쪽 끝을 넘어가면 지난 출력으로 스크롤
        var from = page.Terminal.TranslatePoint(new Point(60, 200), window)!.Value;
        window.MouseWheel(from, new Vector(0, -200)); // 찾느라 위로 간 화면을 맨 아래로
        _c.Pump(200);
        window.MouseDown(from, MouseButton.Left);
        window.MouseMove(from - new Vector(0, 100), RawInputModifiers.LeftMouseButton);
        window.MouseMove(from - new Vector(0, 230), RawInputModifiers.LeftMouseButton);
        _c.Pump(800);
        window.MouseUp(from - new Vector(0, 230), MouseButton.Left);
        _c.Pump(200);
        var selected = page.Terminal.GetSelectedText();
        var lines = selected.Split('\n').Length;
        Shot(window, "terminal-drag-select");
        _c.Check("끌어 고르기", "위쪽 끝을 넘기면 저절로 스크롤해 한 화면보다 길게", $"{page.Terminal.ScrollOffset}줄 위로 · {lines}줄 고름",
            page.Terminal.ScrollOffset > 0 && lines > 15);
        window.KeyPress(Key.C, RawInputModifiers.Meta, PhysicalKey.C, "c");
        _c.Pump(200);
        copied = await window.Clipboard!.TryGetTextAsync() ?? string.Empty;
        _c.Check("⌘C(맥)", "고른 글이 클립보드로", $"{copied.Split('\n').Length}줄", copied == selected);

        // 글자 크기 — Ctrl+=, Ctrl+휠. 다시 열어도 그대로
        var before = page.Terminal.TerminalFontSize;
        window.KeyPress(Key.OemPlus, RawInputModifiers.Control, PhysicalKey.Equal, "=");
        window.MouseWheel(from, new Vector(0, 1), RawInputModifiers.Control);
        _c.Pump(900);
        window.Close();
        await _c.Wait(ConsoleLauncher.OpenNodeShellAsync(_c.Session.Api, "pve1"));
        window = Connected(0);
        page = window.GetVisualDescendants().OfType<TerminalPage>().Single();
        _c.Check("글자 크기", "Ctrl+=·Ctrl+휠로 2 크게, 다시 열어도 그대로", $"{before} → {page.Terminal.TerminalFontSize}", page.Terminal.TerminalFontSize == before + 2);
        window.KeyPress(Key.D0, RawInputModifiers.Control, PhysicalKey.Digit0, "0");
        _c.Pump(900);
        _c.Check("Ctrl+0", "처음 크기로", $"{page.Terminal.TerminalFontSize}", page.Terminal.TerminalFontSize == before);

        window.KeyPress(Key.F11, RawInputModifiers.None, PhysicalKey.F11, null);
        _c.Pump(500);
        Shot(window, "terminal-fullscreen");
        var full = window.WindowState;
        window.KeyPress(Key.F11, RawInputModifiers.None, PhysicalKey.F11, null);
        _c.Pump(300);
        _c.Check("터미널 F11", "전체 화면 → 다시 누르면 원래대로", $"{full} → {window.WindowState}", full == WindowState.FullScreen && window.WindowState == WindowState.Normal);
        window.Close();
    }

    /// <summary>지난 출력에서 찾기 — 실제 키 입력으로.</summary>
    private static void Find(Window window, TerminalPage page, string shot)
    {
        var terminal = page.Terminal;
        terminal.Send("ls\r", false);
        terminal.Send("seq 300\r", false);
        _c.WaitFor(() => terminal.GetAllText().Contains("\n300\n"));
        _c.Pump(300);
        if (PlatformInfo.IsTouch) Click(window.GetVisualDescendants().OfType<Button>().First(b => ToolTip.GetTip(b) as string == L.T("Con_FindHint")));
        else window.KeyPress(Key.F, RawInputModifiers.Control | RawInputModifiers.Shift, PhysicalKey.F, "F");
        _c.Pump(200);
        window.KeyTextInput("19");
        _c.Pump(200);
        var expected = terminal.GetAllText().Split("19").Length - 1;
        string Count() => page.GetVisualDescendants().OfType<TextBlock>().First(t => t.IsEffectivelyVisible && t.Text?.Contains('/') == true && t.MinWidth == 48).Text!;
        var first = $"{Count()} · {terminal.ScrollOffset}줄 위";
        window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
        _c.Pump(200);
        Shot(window, shot);
        var second = Count();
        window.KeyPress(Key.Enter, RawInputModifiers.Shift, PhysicalKey.Enter, null);
        _c.Pump(200);
        _c.Check("터미널 찾기", $"'19' {expected}곳, 아래에서 위로, Shift+Enter 는 아래로, 그 줄이 보이게", $"{first} → {second} → {Count()}",
            first.StartsWith($"{expected}/{expected}") && second == $"{expected - 1}/{expected}" && Count() == $"{expected}/{expected}" && terminal.ScrollOffset > 0);
        var found = new[] { NormalizationForm.FormC, NormalizationForm.FormD }.Select(form =>
        {
            ((TextBox)window.FocusManager!.GetFocusedElement()!).Text = "한글".Normalize(form);
            _c.Pump(200);
            return Count();
        }).ToList();
        _c.Check("한글 찾기", "배너와, 자모를 풀어 쓴 파일 이름(ls) 두 곳 — 찾는 글을 풀어 써도 같다", string.Join(" · ", found), found.All(f => f == "2/2"));
        window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
        _c.Pump(200);
        _c.Check("찾기 닫기(Esc)", "막대가 사라지고 터미널로 포커스", $"포커스 {terminal.IsInputFocused}", terminal.IsInputFocused);
    }

    /// <summary>[화면 저장] — 저장된 그림이 원래 해상도이고 빈 화면이 아니다.</summary>
    private static void CheckScreenFile(ConsoleViewModel vm, Action save, TopLevel top)
    {
        SavePicker.Use(top);
        save();
        using var image = SKBitmap.Decode(SavePicker.Saved);
        var colors = image is null ? 0 : image.Pixels.Where((_, i) => i % 97 == 0).Distinct().Count();
        _c.Check("화면 저장", $"원래 해상도 {vm.Vnc.Width}×{vm.Vnc.Height} 의 PNG", $"{Path.GetFileName(SavePicker.Saved)} {image?.Width}×{image?.Height} · 색 {colors}가지",
            image is not null && image.Width == vm.Vnc.Width && image.Height == vm.Vnc.Height && colors > 5);
    }

    /// <summary>꺼진 게스트는 [시작], 켜지면 저절로 연결. 꺼져서 끊긴 것은 다시 연결하려 하지 않는다.</summary>
    private static async Task PowerAsync(MainViewModel main)
    {
        var guest = main.Guests.First(g => g.VmId == 102);
        ServerLog("RFB");
        await _c.Wait(ConsoleLauncher.OpenAsync(_c.Session, guest, ConsoleProtocol.Vnc)); // 디스플레이는 RDP 인 VM
        var window = ConsoleWindows.All[0];
        var vm = (ConsoleViewModel)window.Console;
        _c.WaitFor(() => vm.IsGuestOff);
        _c.Pump(200);
        Shot(window, "power-off");
        _c.Check("꺼진 VM 의 콘솔", "연결 오류 대신 꺼져 있다고 알리고 [시작]", $"{vm.Status} · 시작 {vm.CanStart} · 연결 시도 {ServerLog("RFB connected").Count}번",
            vm is { IsGuestOff: true, CanStart: true, CanReconnect: false } && ServerLog("RFB connected").Count == 0);

        Click(ButtonOf(window, L.T("GuestPower_Start")));
        Shot(window, "power-start-confirm");
        Answer(window, GuestPowerRules.Label(GuestPowerAction.Start));
        _c.WaitFor(() => vm.Status == L.T("Console_WaitingBoot"), 3000);
        Shot(window, "power-booting");
        var booting = $"{vm.Status} · 시작 {vm.CanStart}";
        _c.WaitFor(() => vm.IsConnected, 10000);
        _c.Check("[시작]", "부팅을 기다렸다가 저절로 연결", $"{booting} → 연결 {vm.IsConnected}", vm.IsConnected && booting.StartsWith(L.T("Console_WaitingBoot"), StringComparison.Ordinal));

        Pick(window, L.T("Con_Power"), GuestPowerRules.Label(GuestPowerAction.Stop), "window-menu-power");
        Shot(window, "power-stop-confirm");
        ServerLog("RFB");
        window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
        window.KeyRelease(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
        var leaked = ServerLog("RFB qkey");
        _c.Pump(200);
        _c.Check("위험한 확인 창에서 Enter", "취소로 닫히고 뒤의 게스트로 가지 않는다", $"{string.Join(" ", leaked.Select(KeyCode))} · 떠 있음 {DialogIn(window)}",
            leaked.Count == 0 && !DialogIn(window) && vm.IsConnected);
        Pick(window, L.T("Con_Power"), GuestPowerRules.Label(GuestPowerAction.Stop), "window-menu-power-again");
        Answer(window, GuestPowerRules.Label(GuestPowerAction.Stop));
        _c.WaitFor(() => vm.IsGuestOff, 10000);
        _c.Check("전원 메뉴 [강제 정지]", "묻고 끈다. 꺼져서 끊긴 것은 다시 연결하지 않고 [시작]", $"{vm.Status} · 재시도 {vm.IsRetrying}",
            vm is { IsGuestOff: true, CanStart: true, IsRetrying: false });

        using (WriteConfirmation.Begin("test", confirmed: true))
            await _c.Wait(_c.Session.Api.StartGuestAsync(guest.Node, guest.Kind, guest.VmId));
        _c.WaitFor(() => vm.IsConnected, 10000);
        _c.Check("다른 곳에서 켜면", "저절로 연결", $"{vm.IsConnected}", vm.IsConnected);
        window.Close();
    }

    /// <summary>뜻하지 않게 끊김 — 콘솔은 저절로 다시 연결(횟수 제한·그만), 터미널은 [다시 연결].</summary>
    private static async Task ReconnectAsync(MainViewModel main)
    {
        await _c.Wait(ConsoleLauncher.OpenGuestAsync(_c.Session, main.Guests.First(g => g.VmId == 100)));
        var window = Connected(0);
        var vm = (ConsoleViewModel)window.Console;
        _c.Fake("console_drop=1");
        _c.WaitFor(() => vm.IsRetrying);
        _c.Pump(100);
        Shot(window, "reconnect-countdown");
        double stop = ButtonOf(window, L.T("Con_StopRetry")).Bounds.X, again = ButtonOf(window, L.T("Console_Reconnect")).Bounds.X;
        _c.Check("다시 연결하는 동안의 단추", "[그만] 오른쪽에 [다시 연결]", $"{stop:0} · {again:0}", stop < again);
        var status = vm.Status;
        _c.WaitFor(() => vm.IsConnected);
        _c.Check("콘솔 끊김", "몇 초 뒤 저절로 다시 연결", $"{status?.ReplaceLineEndings(" ")} → 연결 {vm.IsConnected}", vm.IsConnected && status?.Contains("1/5") == true);

        _c.Fake("console_fail=1");
        _c.Fake("console_drop=2");
        _c.WaitFor(() => vm.Status?.Contains("2/5") == true);
        status = vm.Status;
        Click(ButtonOf(window, L.T("Con_StopRetry")));
        _c.Pump(3000);
        Shot(window, "reconnect-stopped");
        _c.Check("[그만]", "다시 연결하기를 멈추고 까닭과 [다시 연결]만 남음", $"{status?.ReplaceLineEndings(" ")} → {vm.Status?.ReplaceLineEndings(" ")}",
            vm is { IsRetrying: false, IsConnected: false, CanReconnect: true, HasStatus: true });
        _c.Fake("console_fail=0");
        Click(ButtonOf(window, L.T("Console_Reconnect")));
        _c.WaitFor(() => vm.IsConnected);
        _c.Check("[다시 연결]", "바로 연결", $"{vm.IsConnected}", vm.IsConnected);

        _c.Fake("console_fail=1");
        _c.Fake("console_drop=3");
        var start = DateTime.UtcNow;
        _c.WaitFor(() => vm.Status?.Contains("5/5") == true, 60000);
        _c.WaitFor(() => !vm.IsRetrying, 30000);
        _c.Check("계속 실패", "다섯 번 해 보고 멈춤", $"{(DateTime.UtcNow - start).TotalSeconds:0}초 뒤 {vm.Status?.ReplaceLineEndings(" ")}",
            vm is { IsRetrying: false, IsConnected: false, CanReconnect: true });
        _c.Fake("console_fail=0");
        window.Close();

        await _c.Wait(ConsoleLauncher.OpenNodeShellAsync(_c.Session.Api, "pve1"));
        window = Connected(0);
        var terminal = (TerminalViewModel)window.Console;
        _c.Fake("console_drop=4");
        _c.WaitFor(() => terminal.CanReconnect);
        _c.Pump(1500);
        Shot(window, "terminal-dropped");
        _c.Check("터미널 끊김", "저절로 새 셸을 열지 않고 [다시 연결]", $"{terminal.Status?.ReplaceLineEndings(" ")} · 재시도 {terminal.IsRetrying}",
            terminal is { IsConnected: false, IsRetrying: false, CanReconnect: true });
        Click(window.GetVisualDescendants().OfType<StatusCard>().Single().GetVisualDescendants().OfType<Button>().First(b => b.IsEffectivelyVisible));
        _c.WaitFor(() => terminal.IsConnected);
        _c.Check("터미널 [다시 연결]", "연결", $"{terminal.IsConnected}", terminal.IsConnected);

        _c.Fake("term_reject=1");
        _ = terminal.ReconnectAsync();
        _c.WaitFor(() => terminal.CanReconnect);
        _c.Pump(300);
        Shot(window, "terminal-rejected");
        _c.Check("터미널 인증 거절", "'인증 중' 에서 멈추지 않고 복사할 수 있는 까닭과 [다시 연결]", $"{terminal.Status?.ReplaceLineEndings(" ")}",
            terminal is { IsConnected: false, IsConnecting: false, CanReconnect: true } && terminal.Status!.Contains(L.T("ConsoleWindow_M06", "").Trim())
            && window.GetVisualDescendants().OfType<SelectableTextBlock>().Any(t => t.Text == terminal.Status));
        _c.Fake("term_reject=0");
        window.Close();
    }

    /// <summary>컨테이너 터미널에서 전원 — 끄면 [시작], 켜지면 저절로 새 셸.</summary>
    private static async Task ContainerAsync()
    {
        var guest = new PveResource(); // 바로 찾기에서 연 것처럼 — 목록을 새로 읽어도 따라 바뀌지 않는다
        guest.CopyFrom(_c.Main!.Guests.First(g => g.VmId == 200));
        await _c.Wait(ConsoleLauncher.OpenGuestAsync(_c.Session, guest));
        var window = Connected(0);
        var terminal = (TerminalViewModel)window.Console;
        Pick(window, L.T("Con_Power"), GuestPowerRules.Label(GuestPowerAction.Shutdown), "terminal-menu-power");
        Answer(window, GuestPowerRules.Label(GuestPowerAction.Shutdown));
        _c.WaitFor(() => terminal.IsGuestOff, 10000);
        _c.Pump(300);
        Shot(window, "terminal-off");
        _c.Check("컨테이너 [종료]", "꺼졌다고 알리고 [시작]", $"{terminal.Status} · 시작 {terminal.CanStart}", terminal is { IsGuestOff: true, CanStart: true });
        Click(ButtonOf(window, L.T("GuestPower_Start")));
        Answer(window, GuestPowerRules.Label(GuestPowerAction.Start));
        _c.WaitFor(() => terminal.IsConnected, 10000);
        _c.Check("컨테이너 [시작]", "켜지면 저절로 연결", $"{terminal.IsConnected}", terminal.IsConnected);

        var from = terminal.Guest!.Node;
        await MoveAsync("pve1");
        ServerLog("TERM");
        await _c.Wait(terminal.ReconnectAsync());
        _c.WaitFor(() => terminal.IsConnected);
        var asked = string.Join(" ", ServerLog("TERM termproxy"));
        _c.Check("옮겨진 컨테이너", "다시 연결하면 지금 있는 노드에 물음", asked, terminal.IsConnected && asked.Contains("/nodes/pve1/lxc/200/"));
        _c.Fake("console_drop=5");
        _c.WaitFor(() => terminal.CanReconnect);
        await _c.Wait(ConsoleLauncher.OpenGuestAsync(_c.Session, terminal.Guest));
        _c.WaitFor(() => terminal.IsConnected);
        asked = string.Join(" ", ServerLog("TERM termproxy"));
        _c.Check("옮겨진 컨테이너의 [콘솔]", "열린 창에서 지금 있는 노드로 다시 연결", $"창 {ConsoleWindows.All.Count}개 · {asked}",
            ConsoleWindows.All.Count == 1 && terminal.IsConnected && asked.Contains("/nodes/pve1/lxc/200/"));
        await MoveAsync(from);
        window.Close();

        async Task MoveAsync(string node)
        {
            _c.Fake("vmid=200&node=" + node, "main2");
            await _c.Wait(_c.Main!.RefreshCommand.ExecuteAsync(null));
        }
    }

    /// <summary>Ceph 설치를 다시 누르면 — 새로 고른 것은 새 창에서, 같은 것은 열린 창에서.</summary>
    private static async Task CephInstallAsync()
    {
        ServerLog("TERM");
        foreach (var repository in new[] { "enterprise", "no-subscription", "no-subscription" })
        {
            await _c.Wait(ConsoleLauncher.OpenNodeShellAsync(_c.Session.Api, "pve1", "ceph_install", $"--repository\0{repository}"));
            _c.WaitFor(() => ConsoleWindows.All.All(IsConnected));
            _c.Pump(300);
        }

        var ran = ServerLog("TERM termproxy");
        _c.Check("Ceph 설치에서 다른 저장소를 고름", "새 창에서 고른 것으로 실행, 같은 것을 또 고르면 그 창", $"창 {ConsoleWindows.All.Count}개 · {string.Join(" / ", ran)}",
            ConsoleWindows.All.Count == 2 && ran.Count == 2 && ran[0].Contains("enterprise") && ran[1].Contains("no-subscription"));
        var titles = string.Join(" / ", ConsoleWindows.All.Select(w => w.Title));
        _c.Check("Ceph 설치 창의 제목", "고른 저장소로 구별됨", titles, titles.Contains("(enterprise)") && titles.Contains("(no-subscription)"));
        ConsoleWindows.CloseAll();
        _c.Pump(300);
    }

    /// <summary>RDP 의 첫 해상도 — 창 크기에 맞추기를 끄면 첫 연결부터 듣는다.</summary>
    private static async Task RdpSizeAsync()
    {
        foreach (var fit in new[] { true, false })
        {
            await _c.Wait(new ConsoleSettingsStore().UpdateAsync(s => s with { RdpDynamicResolution = fit }));
            await _c.Wait(ConsoleLauncher.OpenAsync(_c.Session, _c.Cluster.Guests.First(g => g.VmId == 100), ConsoleProtocol.Rdp));
            _c.Pump(1500);
            var window = ConsoleWindows.All.Single();
            var screen = window.GetVisualDescendants().OfType<VncSurface>().Single().Bounds.Size;
            var first = ((ProxmoxRdpSession)((ConsoleViewModel)window.Console).Vnc).InitialSize;
            _c.Check($"RDP 해상도 맞춤 {(fit ? "켬" : "끔")}", fit ? "첫 연결부터 화면 크기로" : "첫 연결부터 기본 1280×800", $"화면 {screen} · {first}",
                first == (fit ? ((int)screen.Width, (int)screen.Height) : (1280, 800)));
            window.Close();
        }

        await _c.Wait(new ConsoleSettingsStore().UpdateAsync(s => s with { RdpDynamicResolution = new ConsoleSettings().RdpDynamicResolution }));
    }

    private static async Task WindowsAsync(MainViewModel main)
    {
        main.SelectedGuest = main.Guests.First(g => g.VmId == 100);
        // 메인 창 오른쪽에 자리가 있으면 겹치지 않게 그 옆에
        var width = _c.Window.Width;
        _c.Window.Width = 700;
        _c.Pump(200);
        await _c.Wait(main.OpenConsoleCommand.ExecuteAsync(null));
        var aside = Connected(0);
        _c.Check("창 자리", "메인 창(폭 700) 바로 오른쪽", $"{aside.Position}", aside.Position == new PixelPoint(700, 0));
        aside.Close();
        _c.Window.Width = width;
        _c.Pump(200);

        await _c.Wait(main.OpenConsoleCommand.ExecuteAsync(null));
        var web = Connected(0);
        Shot(web, "window-vnc");
        _c.Check("새 창으로 열기", "메인 화면은 그대로, 창 제목에 번호·이름·종류",
            $"창 {ConsoleWindows.All.Count}개 '{web.Title}' · 메인 {_c.Nav.CurrentPage?.DataContext?.GetType().Name}",
            ConsoleWindows.All.Count == 1 && web.Title == "100 · web-01 · VNC" && _c.Nav.CurrentPage?.DataContext == main);

        await _c.Wait(main.OpenConsoleCommand.ExecuteAsync(null));
        _c.Pump(300);
        _c.Check("이미 열린 콘솔", "새로 열지 않고 그 창을 앞으로", $"창 {ConsoleWindows.All.Count}개 · 활성 {web.IsActive}",
            ConsoleWindows.All.Count == 1 && web.IsActive);

        main.SelectedGuest = main.Guests.First(g => g.VmId == 101);
        await _c.Wait(main.OpenConsoleCommand.ExecuteAsync(null));
        var db = Connected(1);
        await _c.Wait(ConsoleLauncher.OpenNodeShellAsync(_c.Session.Api, "pve1"));
        var shell = Connected(2);
        var terminal = (TerminalViewModel)shell.Console;
        _c.Pump(500);
        Shot(shell, "window-terminal");
        Desktop("windows");
        _c.Check("여러 콘솔을 함께", "VNC 둘과 노드 셸이 모두 연결, 자리는 서로 다름",
            string.Join(" / ", ConsoleWindows.All.Select(w => $"{w.Title} {w.Position}")),
            ConsoleWindows.All.All(IsConnected) && ConsoleWindows.All.Select(w => w.Position).Distinct().Count() == 3);

        // 대화상자는 마지막으로 쓴 창에
        web.Activate();
        _c.Pump(200);
        Click(ButtonOf(web, "Ctrl+Alt+Del"));
        _c.Pump(300);
        Shot(web, "window-dialog");
        _c.Check("대화상자 자리", "누른 콘솔 창에만 보임", $"web {DialogIn(web)} · db {DialogIn(db)} · 메인 {DialogIn(_c.Window)}",
            DialogIn(web) && !DialogIn(db) && !DialogIn(_c.Window));
        db.Activate();
        _c.Pump(200);
        _c.Check("떠 있는 대화상자", "다른 창을 눌러도 그 창에 그대로", $"web {DialogIn(web)} · db {DialogIn(db)}", DialogIn(web) && !DialogIn(db));
        _c.Check("대화상자가 떠 있는 창 닫기", "먼저 답해야 닫힌다", $"닫힘 {UserClose(web)}", ConsoleWindows.All.Contains(web));
        Answer(web, L.T("Console_CadSend"));
        web.Activate();
        _c.Pump(200);
        var view = shell.GetVisualDescendants().OfType<TerminalView>().Single();
        var answer = Screen.Drop(_c, view, await Screen.DraggedAsync(_c, "a.txt", "사진/"));
        _c.WaitFor(() => AppServices.Dialogs.IsSheetOpen);
        _c.Check("다른 창을 쓰다가 터미널에 파일과 폴더를 놓기", "놓은 창에서 묻고, 폴더는 올릴 수 없다고 알린다. 원본에는 복사했다고만",
            $"shell {DialogIn(shell)} · web {DialogIn(web)} · {AppServices.Dialogs.ToastText} · {answer}",
            DialogIn(shell) && !DialogIn(web) && AppServices.Dialogs.ToastText == L.T("Transfer_NoFolders") && answer == DragDropEffects.Copy);
        Answer(shell, L.T("Common_Cancel"));
        web.Activate();
        _c.Pump(200);
        var keys = ServerLog("RFB qkey");
        _c.Check("Ctrl+Alt+Del", "Ctrl·Alt·Del 을 누르고 뗌", string.Join(" ", keys.Select(KeyCode)),
            keys.Count == 6 && KeyCode(keys[2]) == "↓0xd3");

        // 콘솔 창에서 키보드·클립보드
        web.KeyPress(Key.A, RawInputModifiers.None, PhysicalKey.A, "a");
        web.KeyRelease(Key.A, RawInputModifiers.None, PhysicalKey.A, "a");
        keys = ServerLog("RFB qkey");
        _c.Check("키보드", "대화상자를 닫은 뒤 바로 게스트로", string.Join(" ", keys.Select(KeyCode)), keys.Count == 2 && KeyCode(keys[0]) == "↓0x1e");
        await ClipboardExtensions.SetTextAsync(web.Clipboard!, "ab");
        Pick(web, L.T("Con_Clipboard"), L.T("Console_TypeClipboard"), "window-menu-clipboard");
        keys = ServerLog("RFB qkey");
        _c.Check("키 입력으로 넣기", "a b 를 키로", string.Join(" ", keys.Select(KeyCode)), keys.Count == 4 && KeyCode(keys[2]) == "↓0x30");
        Pick(web, L.T("Con_SendKeys"), "Alt+Tab", "window-menu-keys");
        keys = ServerLog("RFB qkey");
        _c.Check("키 보내기 Alt+Tab", "Alt↓ Tab↓ Tab↑ Alt↑", string.Join(" ", keys.Select(KeyCode)),
            string.Join(" ", keys.Select(KeyCode)) == "↓0x38 ↓0xf ↑0xf ↑0x38");

        var screen = (ConsoleViewModel)web.Console;
        CheckScreenFile(screen, () => Pick(web, L.T("Con_SaveScreen"), L.T("Con_SaveToFile")), web);
        Pick(web, L.T("Con_SaveScreen"), L.T("Con_CopyImage"), "window-menu-image");
        var image = await web.Clipboard!.TryGetBitmapAsync();
        _c.Check("이미지 복사", $"클립보드에 {screen.Vnc.Width}×{screen.Vnc.Height} 그림", $"{image?.PixelSize}",
            image?.PixelSize == new PixelSize(screen.Vnc.Width, screen.Vnc.Height));

        // 전체 화면 — 도구 막대는 숨고 버블로 연다. F11 은 게스트로 간다
        ServerLog("RFB qkey");
        web.KeyPress(Key.F11, RawInputModifiers.None, PhysicalKey.F11, null);
        web.KeyRelease(Key.F11, RawInputModifiers.None, PhysicalKey.F11, null);
        keys = ServerLog("RFB qkey");
        var state = web.WindowState;
        web.KeyPress(Key.Enter, RawInputModifiers.Control | RawInputModifiers.Alt, PhysicalKey.Enter, null);
        _c.Pump(500);
        Shot(web, "window-fullscreen");
        var bubble = web.GetVisualDescendants().OfType<FloatingBubble>().Single();
        _c.Check("전체 화면(Ctrl+Alt+Enter)", "F11 은 게스트로 보내고, 막대 대신 버블만", $"F11 {string.Join(" ", keys.Select(KeyCode))}·{state} → {web.WindowState} · 버블 {bubble.IsVisible}",
            keys.Count == 2 && state == WindowState.Normal && web.WindowState == WindowState.FullScreen && bubble.IsEffectivelyVisible);
        Click(bubble);
        Shot(web, "window-fullscreen-menu");
        var button = ButtonOf(web, L.T("Con_LeaveFullScreen"));
        bool Fits() => Math.Abs(button.Bounds.Width + button.Margin.Right - button.DesiredSize.Width) < 1;
        var fits = Fits();
        Click(button);
        _c.Pump(300);
        _c.Check("전체 화면 끝내기", "버블 메뉴의 단추로 원래 크기, 막대도 돌아온다", $"{web.WindowState} · 버블 {bubble.IsVisible} · '{button.Content}' {ToolTip.GetTip(button)}",
            web.WindowState == WindowState.Normal && !bubble.IsVisible && button.IsEffectivelyVisible && ToolTip.GetTip(button) is string tip && tip.Contains(ConsoleWindow.ScreenShortcut));
        for (var i = 0; i < 2; i++) // 메뉴를 열지 않고 키로만 드나들기
        {
            web.KeyPress(Key.Enter, RawInputModifiers.Control | RawInputModifiers.Alt, PhysicalKey.Enter, null);
            _c.Pump(300);
        }

        _c.Check("전체 화면 단추 글자", "들어갈 때도 나올 때도 잘리거나 남지 않는다", $"끝내기 {fits} · 전체 화면 {Fits()}", fits && Fits() && button.Content as string == L.T("Con_FullScreen"));

        // 콘솔 설정은 그 창 안에서 — 메인 화면은 그대로
        Click(ButtonOf(web, L.T("MainWindow_04")));
        _c.Pump(500);
        Shot(web, "window-settings");
        var settings = web.GetVisualDescendants().OfType<ProxmoxClient.UI.Views.Settings.ConsoleSettingsPage>().Any();
        _c.Check("콘솔 설정", "콘솔 창 안에 열리고 메인은 그대로", $"창 {settings} · 메인 {_c.Nav.StackDepth}장",
            settings && _c.Nav.CurrentPage?.DataContext == main);
        await _c.Wait(web.Navigator.PopAsync());
        _c.WaitFor(() => IsConnected(web));

        // 닫기 — VNC 는 바로, 연결된 터미널은 묻는다
        ServerLog("RFB");
        _c.Check("VNC 창 닫기", "묻지 않고 닫히고 연결도 끝남", $"닫힘 {UserClose(db)} · {string.Join(" ", ServerLog("RFB closed"))}",
            !ConsoleWindows.All.Contains(db) && !IsConnected(db));
        _c.Check("터미널 창 닫기", "묻는 동안 닫히지 않음", $"닫힘 {UserClose(shell)} · 대화상자 {DialogIn(shell)}",
            ConsoleWindows.All.Contains(shell) && DialogIn(shell));
        Shot(shell, "window-close-confirm");
        ServerLog("TERM");
        shell.KeyTextInput("a");
        shell.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
        shell.KeyRelease(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
        _c.Pump(200);
        var typed = ServerLog("TERM input");
        _c.Check("확인 창에서 친 키", "Enter 는 취소로 닫고, 뒤의 셸로 가지 않는다", $"{string.Join(" ", typed)} · 떠 있음 {DialogIn(shell)}",
            typed.Count == 0 && !DialogIn(shell));
        shell.KeyTextInput("x");
        typed = ServerLog("TERM input");
        _c.Check("닫기 취소", "셸 연결 유지, 바로 이어서 칠 수 있다", $"{terminal.IsConnected} · {string.Join(" ", typed)}",
            terminal.IsConnected && ConsoleWindows.All.Contains(shell) && typed.Count == 1);

        var closed = UserClose(_c.Window);
        Shot(_c.Window, "main-close-confirm");
        _c.Check("메인 창 닫기", "연결된 터미널이 있으면 메인 창에서 묻는다", $"닫힘 {closed} · 대화상자 {DialogIn(_c.Window)}",
            !closed && DialogIn(_c.Window));
        Answer(_c.Window, L.T("Common_Cancel"));

        UserClose(shell);
        Answer(shell, L.T("MainWindow_02"));
        _c.Check("터미널 창 닫기 확인", "닫히고 셸도 끝남", $"창 {ConsoleWindows.All.Count}개 · {string.Join(" ", ServerLog("TERM closed"))}",
            !ConsoleWindows.All.Contains(shell) && !terminal.IsConnected);

        // 서버를 떠나면 그 서버의 창이 모두 닫힌다
        await _c.Wait(ConsoleLauncher.OpenNodeShellAsync(_c.Session.Api, "pve1"));
        Connected(1);
        // 누른 것이 창 활성화 알림보다 먼저 올 수 있다(X11) — 그래도 누른 창에서 묻는다
        Click(ButtonOf(_c.Window, L.T("MainWindow_01")));
        Shot(_c.Window, "leave-confirm");
        _c.Check("서버를 떠날 때", "연결된 터미널 창이 있다고 누른 창에서 묻는다", $"대화상자 {DialogIn(_c.Window)}", DialogIn(_c.Window));
        Answer(_c.Window, L.T("Con_CloseAllConfirm"));
        _c.WaitFor(() => ConsoleWindows.All.Count == 0);
        _c.Check("서버를 떠난 뒤", "콘솔 창이 모두 닫힘", $"창 {ConsoleWindows.All.Count}개 · 메인 {_c.Nav.StackDepth}장",
            ConsoleWindows.All.Count == 0 && _c.Nav.StackDepth == 1);
    }

    // ------------------------------------------------------------- 도우미

    /// <summary>n 번째 창이 연결될 때까지.</summary>
    private static ConsoleWindow Connected(int index)
    {
        _c.WaitFor(() => ConsoleWindows.All.Count > index && IsConnected(ConsoleWindows.All[index]));
        _c.Pump(300);
        return ConsoleWindows.All[index];
    }

    private static bool IsConnected(ConsoleWindow window) => ((ConsoleViewModelBase)window.Console).IsConnected;

    private static bool DialogIn(Window window)
    {
        return DialogLayer.IsOpenIn(window);
    }

    private static Button ButtonOf(Window window, string content)
    {
        return window.GetVisualDescendants().OfType<Button>().First(b => b.IsEffectivelyVisible && b.Content as string == content);
    }

    /// <summary>그 창에 떠 있는 대화상자의 단추를 누른다.</summary>
    private static void Answer(Window window, string content)
    {
        Click(window.GetVisualDescendants().OfType<DialogLayer>().Single().GetVisualDescendants().OfType<Button>()
            .First(b => b.IsEffectivelyVisible && b.Content as string == content));
    }

    private static void Click(Control control)
    {
        var top = TopLevel.GetTopLevel(control)!;
        var at = control.TranslatePoint(new Point(control.Bounds.Width / 2, control.Bounds.Height / 2), top)!.Value;
        top.MouseMove(at);
        top.MouseDown(at, MouseButton.Left);
        top.MouseUp(at, MouseButton.Left);
        _c.Pump(300);
    }

    /// <summary>화면 키 막대의 키.</summary>
    private static Button KeyOf(ConsolePage page, string label)
    {
        var key = page.GetVisualDescendants().OfType<Button>().First(b => b.IsEffectivelyVisible && b.Content as string == label);
        key.BringIntoView(); // 좁은 화면에서는 막대를 밀어야 보인다
        _c.Pump(100);
        return key;
    }

    private static void Pick(Window window, string button, string item, string? shot = null)
    {
        Pick(ButtonOf(window, button), item, shot);
    }

    /// <summary>메뉴 단추를 열어 항목을 누른다. <paramref name="shot" /> 이 있으면 열린 메뉴를 저장한다.</summary>
    private static void Pick(Button owner, string item, string? shot = null)
    {
        Click(owner);
        var menu = ((MenuFlyout)owner.Flyout!).Items.OfType<MenuItem>().First(i => i.Header as string == item);
        if (shot is not null && TopLevel.GetTopLevel(menu) is { } popup)
            popup.SaveFrame(Path.Combine(_out, $"{shot}.png"));
        Click(menu);
        _c.Pump(500);
    }

    /// <summary>창의 닫기 단추(X)를 누른 것과 같다 — 닫혔으면 true.</summary>
    private static bool UserClose(Window window)
    {
        const BindingFlags all = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
        var impl = typeof(TopLevel).GetProperty("PlatformImpl", all)!.GetValue(window)!;
        var closing = (Func<WindowCloseReason, bool>)impl.GetType().GetProperty("Closing", all)!.GetValue(impl)!;
        var canceled = closing(WindowCloseReason.WindowClosing);
        if (!canceled) ((IDisposable)impl).Dispose();
        _c.Pump(300);
        return !canceled;
    }

    private static long _logRead;

    /// <summary>지난번에 읽은 뒤로 가짜 서버가 남긴 줄.</summary>
    private static List<string> ServerLog(string prefix)
    {
        _c.Pump(300);
        using var file = new FileStream(_log, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        file.Seek(_logRead, SeekOrigin.Begin);
        var text = new StreamReader(file).ReadToEnd();
        _logRead = file.Length;
        return text.Split('\n').Where(l => l.StartsWith(prefix, StringComparison.Ordinal)).ToList();
    }

    private static string KeyCode(string line) => (line.Contains("down=1") ? "↓" : "↑") + line.Split("keycode=").Last().Trim();

    private static void Shot(Window window, string name)
    {
        window.SaveFrame(Path.Combine(_out, $"{name}.png"));
    }

    /// <summary>열린 창을 자리대로 겹쳐 그린 바탕 화면.</summary>
    private static void Desktop(string name)
    {
        using var surface = SKSurface.Create(new SKImageInfo(1920, 1080));
        surface.Canvas.Clear(new SKColor(0x2B, 0x3A, 0x4A));
        foreach (var window in ConsoleWindows.All.Prepend<Window>(_c.Window))
        {
            using var stream = new MemoryStream();
            using var frame = window.CaptureRenderedFrame()!;
            frame.Save(stream, Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default);
            using var image = SKImage.FromEncodedData(stream.ToArray());
            surface.Canvas.DrawRect(window.Position.X - 1, window.Position.Y - 1, image.Width + 2, image.Height + 2, new SKPaint { Color = SKColors.Black });
            surface.Canvas.DrawImage(image, window.Position.X, window.Position.Y);
        }

        using var data = surface.Snapshot().Encode(SKEncodedImageFormat.Png, 90);
        File.WriteAllBytes(Path.Combine(_out, $"{name}.png"), data.ToArray());
    }
}

/// <summary>파일 저장 창 흉내 — 권하는 이름 그대로 검사 폴더에 저장한다(헤드리스에는 파일 고르기가 없다).</summary>
public class SavePicker : DispatchProxy
{
    /// <summary>마지막으로 저장한 파일.</summary>
    public static string? Saved { get; private set; }

    public static void Use(TopLevel top)
    {
        Saved = null;
        typeof(TopLevel).GetField("_storageProvider", BindingFlags.Instance | BindingFlags.NonPublic)!
            .SetValue(top, Create<IStorageProvider, SavePicker>());
    }

    protected override object? Invoke(MethodInfo? method, object?[]? args)
    {
        switch (method!.Name)
        {
            case "get_" + nameof(IStorageProvider.CanSave):
                return true;
            case nameof(IStorageProvider.SaveFilePickerAsync):
                var folder = Environment.GetCommandLineArgs().SkipWhile(a => a != "--out").ElementAt(1);
                Saved = Path.Combine(folder, ((FilePickerSaveOptions)args![0]!).SuggestedFileName!);
                return Task.FromResult<IStorageFile?>(Create<IStorageFile, SavePicker>());
            case nameof(IStorageFile.OpenWriteAsync):
                return Task.FromResult<Stream>(File.Create(Saved!));
            default:
                return null;
        }
    }
}
