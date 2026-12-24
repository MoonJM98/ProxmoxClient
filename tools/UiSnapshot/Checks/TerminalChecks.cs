using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Input.Raw;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using Avalonia.VisualTree;
using ProxmoxClient.Core.Models;
using ProxmoxClient.Core.Vnc;
using ProxmoxClient.UI.Localization;
using ProxmoxClient.UI.Platform;
using ProxmoxClient.UI.Services;
using ProxmoxClient.UI.ViewModels;
using ProxmoxClient.UI.Views.Console;
using ProxmoxClient.UI.Views.Terminal;
using static UiSnapshot.Checks.Screen;

namespace UiSnapshot.Checks;

/// <summary>
///     터미널에서 글 고르기·복사·붙여넣기·링크·스크롤 — 실제 마우스·손가락·키 입력으로. 가짜 서버가 진짜 bash 를 붙이므로
///     셸이 받은 것은 화면과 서버 기록으로 본다.
/// </summary>
public static partial class TerminalChecks
{
    private const string Address = "https://example.com/wiki/Proxmox_(VE)/storage?view=full&lang=ko#zfs";

    private static CheckContext _c = null!;
    private static TerminalPage _page = null!;
    private static string _log = string.Empty;
    private static string _path = string.Empty;

    private static TerminalView Terminal => _page.Terminal;

    private static DialogService Dialogs => AppServices.Dialogs;

    private static IClipboard Clipboard => _c.Window.Clipboard!;

    public static async Task RunAsync(CheckContext c)
    {
        _c = c;
        var args = Environment.GetCommandLineArgs();
        _log = args[Array.IndexOf(args, "--serverlog") + 1];
        c.Fake("real_shell=1");
        await OpenAsync(ConsoleTarget.ForNode("pve1"), "pve1 · 셸");
        _c.Check("노드 셸의 [더 보기]", "파일 관리자는 게스트에만", MenuText(), !MenuText().Contains(L.T("Term_Files")));
        if (PlatformInfo.IsTouch)
        {
            await PickWithFingerAsync();
            await ScrollWithFingerAsync();
        }
        else
        {
            PickWithMouse();
            await PasteWithMouseAsync();
            await OpenLinksAsync();
            ScrollWithMouse();
            await UseMouseProgramAsync();
            await ChangeSettingsAsync();
        }

        await ConfirmLinesAsync();
        await LeaveAsync();
        await OpenFilesAsync();
        await CheckFontSizeAsync();
        c.Fake("real_shell=0");
    }

    // ------------------------------------------------------------------ 마우스

    private static void PickWithMouse()
    {
        ShowSample();
        var state = L.T("Con_TerminalState");
        _c.Check("상태 줄", state, "아래 줄", Shows(_c, state));

        Drag(At("beta"), At("gamma"), clicks: 2);
        Picked("두 번 눌러 끌기", "beta gamma");
        _c.Shot("terminal-words");
        Drag(At("gamma"), At("alpha", 3), clicks: 2);
        Picked("두 번 눌러 거꾸로 끌기", "alpha beta gamma");
        Drag(At("beta"), At("two"), clicks: 3);
        Picked("세 번 눌러 끌기", "alpha beta gamma delta\none two three");
        Drag(At("ABCD"), At("CDEF", 3), held: RawInputModifiers.Alt);
        Picked("Alt+끌기", "ABCD\nBCDE\nCDEF");
        _c.Shot("terminal-block");
        Key(Avalonia.Input.Key.C, RawInputModifiers.Control);
        _c.Check("네모 복사", "줄마다 그 열만", Copied(), Copied() == "ABCD\nBCDE\nCDEF");
        // Alt+끌기를 창 옮기기로 쓰는 리눅스 바탕 화면
        Drag(At("ABCD"), At("CDEF", 3), held: RawInputModifiers.Control | RawInputModifiers.Alt);
        Picked("Ctrl+Alt+끌기", "ABCD\nBCDE\nCDEF");

        Drag(At("beta"), At("beta") + new Vector(2, 1));
        Picked("누르며 조금 흔들림", string.Empty);
        Drag(At("beta") - new Vector(2, 0), At("beta") + new Vector(3, 0));
        Picked("한 글자", "b");
        _c.Window.MouseDown(At("delta", 4), MouseButton.Left, RawInputModifiers.Shift);
        _c.Window.MouseUp(At("delta", 4), MouseButton.Left, RawInputModifiers.Shift);
        Picked("Shift+클릭", "beta gamma delta");

        // 접힌 줄 — 두 번 눌러 통째로, 복사한 글에 줄바꿈이 없다
        Drag(At("/srv/"), At("/srv/"), clicks: 2);
        Picked("접힌 경로", _path);
        Key(Avalonia.Input.Key.C, RawInputModifiers.Control);
        _c.Check("접힌 경로 복사", "줄바꿈 없음", $"{Copied().Length}자 · 줄바꿈 {(Copied().Contains('\n') ? "있음" : "없음")}", Copied() == _path);

        Key(Avalonia.Input.Key.A, PlatformInfo.HasCommandKey ? RawInputModifiers.Meta : RawInputModifiers.Control | RawInputModifiers.Shift);
        var all = Terminal.GetSelectedText();
        _c.Check("모두 선택", "지난 출력부터 마지막 줄까지", $"{all.Split('\n').Length}줄", all.Contains("지난 출력 1\n") && all.Contains("alpha beta") && all.TrimEnd().EndsWith('#'));
        _c.Shot("terminal-all");

        // 고르는 동안 새 출력이 와도 고른 것이 달아나지 않는다
        Terminal.Send("sleep 1; seq 200\r", false);
        _c.Pump(400);
        var from = At("alpha");
        _c.Window.MouseDown(from, MouseButton.Left);
        _c.Window.MouseMove(from + new Vector(40, 0), RawInputModifiers.LeftMouseButton);
        Until(() => Terminal.GetAllText().Contains("\n200\n"));
        _c.Pump(200);
        var to = At("beta", 3);
        _c.Window.MouseMove(to, RawInputModifiers.LeftMouseButton);
        _c.Window.MouseUp(to, MouseButton.Left);
        _c.Pump(100);
        Picked("고르는 동안 새 출력", "alpha beta");
        _c.Check("새 출력 단추", L.T("Term_NewOutput"), "위에 머묾", Shows(_c, L.T("Term_NewOutput")));
        _c.Shot("terminal-new-output");
        Click(_c, "Term_NewOutput");
        _c.Check("[새 출력]", "맨 아래로", $"{Terminal.ScrollOffset}", Terminal.ScrollOffset == 0 && !Shows(_c, L.T("Tables_LogToEnd")));
        TypeOn("[새 출력]을 누르고 바로 치기");
    }

    private static async Task PasteWithMouseAsync()
    {
        await Clipboard.SetTextAsync("echo 클립보드");
        ShowSample();
        Drag(At("beta"), At("beta"), clicks: 2);
        Press(At("one"), MouseButton.Middle);
        Until(() => Prompt().EndsWith("beta"));
        Press(At("one"), MouseButton.Middle);
        Until(() => Prompt().EndsWith("betabeta"));
        _c.Check("가운데 단추", "고른 글을 넣고, 이어서 또 누를 수 있다", $"{Prompt()} · 고른 글 '{Terminal.GetSelectedText()}'",
            Prompt().EndsWith("# betabeta") && Terminal.GetSelectedText() == "beta");
        ClearLine();
        Press(At("one"), MouseButton.Middle);
        Until(() => Prompt().EndsWith("클립보드"));
        _c.Check("고른 글 없이 가운데 단추", "클립보드", Prompt(), Prompt().EndsWith("# echo 클립보드"));
        ClearLine();

        var data = new DataTransfer();
        data.Add(DataTransferItem.CreateText("echo 끌어온 글"));
        _c.Window.DragDrop(At("two"), RawDragEventType.DragEnter, data, DragDropEffects.Copy);
        _c.Window.DragDrop(At("two"), RawDragEventType.DragOver, data, DragDropEffects.Copy);
        _c.Pump(100);
        _c.Check("글을 끌어온 동안", L.T("Transfer_DropText"), "안내", Shows(_c, L.T("Transfer_DropText")));
        _c.Window.DragDrop(At("two"), RawDragEventType.Drop, data, DragDropEffects.Copy);
        Until(() => Prompt().EndsWith("끌어온 글"));
        _c.Check("글 끌어다 놓기", "입력 줄에 들어감", Prompt(), Prompt().EndsWith("# echo 끌어온 글"));
        ClearLine();

        Drag(At("gamma"), At("gamma"), clicks: 2);
        Press(At("one"), MouseButton.Right);
        _c.Pump(200);
        _c.Check("오른쪽 단추(고른 글 있음)", "복사", Copied(), Copied() == "gamma");
        Press(At("one"), MouseButton.Right);
        Until(() => Prompt().EndsWith("gamma"));
        _c.Check("오른쪽 단추(없음)", "붙여넣기", Prompt(), Prompt().EndsWith("# gamma"));
        ClearLine();
        await Clipboard.ClearAsync();
        Press(At("one"), MouseButton.Right);
        NothingPasted("빈 클립보드 붙여넣기");
    }

    private static async Task OpenLinksAsync()
    {
        ShowSample();
        var surface = (Control)Terminal.Children[0];
        string Pointer() => $"{surface.Cursor} · {ToolTip.GetTip(surface)}";

        _c.Window.MouseMove(At("alpha"));
        _c.Pump(50);
        var plain = Pointer();
        _c.Window.MouseMove(At("example"));
        _c.Pump(50);
        var over = Pointer();
        _c.Window.KeyPress(LinkKey, LinkHeld, PhysicalKey.None, null);
        _c.Pump(50);
        var held = Pointer();
        _c.Shot("terminal-link");
        _c.Window.KeyRelease(LinkKey, RawInputModifiers.None, PhysicalKey.None, null);
        _c.Pump(50);
        _c.Check("링크 가리키기", "Ctrl 을 누르는 동안만 손 모양, 툴팁으로 여는 법", $"{plain} → {over} → {held} → {Pointer()}",
            plain.StartsWith("Ibeam") && over == $"Ibeam · {L.T("Term_LinkTip")}" && held.StartsWith("Hand") && Pointer() == over);

        LeftClick(At("example"));
        _c.Pump(300);
        _c.Check("그냥 누르기", "열지 않는다", Dialogs.Current?.Message ?? "없음", Dialogs.Current is null);

        // 헤드리스에는 브라우저가 없어 열지 못했다는 안내가 뜬다 — 거기 적힌 주소가 열려던 주소다
        LeftClick(At("example"), LinkHeld);
        await CloseOpenedAsync("접힌 주소", Address);

        Terminal.Send("printf '\\e]8;;https://example.com/real\\e\\\\보이는글\\e]8;;\\e\\\\ \\e]8;;file:///etc/passwd\\e\\\\위험한글\\e]8;;\\e\\\\\\n'\r", false);
        Until(() => Lines().Any(l => l.StartsWith("보이는글")));
        _c.Pump(300);
        LeftClick(At("보이는글 "), LinkHeld);
        Until(() => Dialogs.Current is not null);
        _c.Pump(300);
        _c.Shot("terminal-link-ask");
        _c.Check("글과 주소가 다른 링크", "주소를 보이고 묻는다", $"{Dialogs.Current?.Title}: {Dialogs.Current?.Message}",
            Dialogs.Current is { HasCancel: true, Message: "https://example.com/real" });
        Dialogs.Current!.CancelCommand.Execute(null);
        _c.Pump(300);
        var refused = Dialogs.Current is null;
        LeftClick(At("보이는글 "), LinkHeld);
        Until(() => Dialogs.Current is not null);
        Dialogs.Current!.ConfirmCommand.Execute(null);
        await CloseOpenedAsync("묻고 연 주소", "https://example.com/real");
        LeftClick(At("위험한글"), LinkHeld);
        _c.Pump(300);
        _c.Check("취소·file 링크", "열지 않는다", $"{refused} · {Dialogs.Current?.Message ?? "없음"}", refused && Dialogs.Current is null);
    }

    private static async Task CloseOpenedAsync(string name, string address)
    {
        Until(() => Dialogs.Current is { HasCancel: false });
        _c.Check(name, address, Dialogs.Current?.Message ?? "없음", Dialogs.Current?.Message == L.T("Mb_OpenLinkFailed", address));
        Dialogs.Current?.ConfirmCommand.Execute(null);
        _c.Pump(300);
        await Task.CompletedTask;
    }

    private static void ScrollWithMouse()
    {
        Run("clear; seq 500");
        var past = Terminal.Buffer.ScrollbackCount;
        var thumb = Terminal.ScrollThumb!.Value;
        var grab = OnTerminal(thumb.Center);
        _c.Window.MouseMove(grab);
        _c.Window.MouseDown(grab, MouseButton.Left);
        _c.Window.MouseMove(grab - new Vector(0, 200), RawInputModifiers.LeftMouseButton);
        _c.Pump(100);
        var middle = Terminal.ScrollOffset;
        _c.Shot("terminal-scrollbar");
        _c.Window.MouseMove(grab - new Vector(0, 2000), RawInputModifiers.LeftMouseButton);
        _c.Window.MouseUp(grab - new Vector(0, 2000), MouseButton.Left);
        _c.Pump(100);
        _c.Check("스크롤 막대 끌기", $"맨 위({past})까지, 글은 골라지지 않음", $"{middle} → {Terminal.ScrollOffset}", middle > 0 && middle < past && Terminal.ScrollOffset == past && !Terminal.HasSelection);

        var track = OnTerminal(new Point(thumb.Center.X, Terminal.Bounds.Height / 2));
        LeftClick(track);
        _c.Check("막대 가운데 누르기", "그 자리로", $"{Terminal.ScrollOffset}/{past}", Math.Abs(Terminal.ScrollOffset - past / 2) < 5);
        _c.Window.MouseMove(default);
        _c.Pump(100);
        Click(_c, "Tables_LogToEnd");
        _c.Check("[맨 아래로]", "0", $"{Terminal.ScrollOffset}", Terminal.ScrollOffset == 0);
    }

    /// <summary>마우스를 받는 프로그램(tmux·htop) — 끌기는 그 프로그램의 것이고, Shift 를 누르면 여기서 고른다.</summary>
    private static async Task UseMouseProgramAsync()
    {
        ShowSample();
        Run("printf '\\e[?1002h\\e[?1006h'");
        Dialogs.Toast("-");
        var before = Log().Length;
        Drag(At("alpha"), At("delta"));
        Until(() => Dialogs.ToastText != "-");
        _c.Check("마우스를 받는 프로그램에서 끌기", L.T("Term_DragTold"), $"{Dialogs.ToastText} · 보고 {Log()[before..].Contains("[<32;")}",
            Dialogs.ToastText == L.T("Term_DragTold") && Log()[before..].Contains("[<32;") && !Terminal.HasSelection);
        _c.Shot("terminal-shift-drag");
        Drag(At("alpha"), At("beta", 3), held: RawInputModifiers.Shift);
        Picked("Shift+끌기", "alpha beta");
        Drag(At("one"), At("two", 2), held: RawInputModifiers.Shift);
        Picked("다시 Shift+끌기", "one two");
        ClearLine(); // bash 는 마우스 보고를 글자로 받는다
        Run("printf '\\e[?1002l\\e[?1006l'");

        var saved = new ConsoleSettingsStore().LoadAsync();
        await _c.Wait(saved);
        _c.Check("안내는 한 번만", "본 것을 기억", $"{saved.Result.TerminalDragGuideShown}", saved.Result.TerminalDragGuideShown);
    }

    /// <summary>[더 보기] → 콘솔 설정에서 오른쪽 단추 메뉴와 'Ctrl+V 는 셸로'를 켠다.</summary>
    private static async Task ChangeSettingsAsync()
    {
        ClickMenu(_c, "Common_More", "ConsoleSettingsWindow_01");
        _c.WaitFor(() => _c.Nav.CurrentPage is not TerminalPage);
        _c.Pump(500);
        ClickAt(_c, CheckBoxOf(_c, "Term_RightClickMenu"));
        ClickAt(_c, CheckBoxOf(_c, "Term_PasteKeys"));
        _c.Shot("terminal-settings");
        Click(_c, "AppSettingsWindow_12");
        _c.WaitFor(() => _c.Nav.CurrentPage is TerminalPage);
        _c.Pump(500);
        _c.Check("상태 줄(Ctrl+V 는 셸로)", L.T("Term_StateShellKeys"), "아래 줄", Shows(_c, L.T("Term_StateShellKeys")));

        ShowSample();
        await Clipboard.SetTextAsync("붙인글");
        var before = Log().Length;
        Key(Avalonia.Input.Key.V, RawInputModifiers.Control);
        Key(Avalonia.Input.Key.V, RawInputModifiers.Alt);
        Until(() => Log()[before..].Contains(@"\x1bv"));
        var sent = Log()[before..];
        _c.Check("Ctrl+V·Alt+V 를 셸로", "그 키 그대로", sent.Trim().ReplaceLineEndings(" "), sent.Contains(@"\x16") && sent.Contains(@"\x1bv") && !sent.Contains("붙인글"));
        ClearLine();
        Key(Avalonia.Input.Key.V, RawInputModifiers.Control | RawInputModifiers.Shift);
        Until(() => Prompt().EndsWith("붙인글"));
        _c.Check("Ctrl+Shift+V 는 그대로 붙여넣기", "붙인글", Prompt(), Prompt().EndsWith("붙인글"));
        ClearLine();
        await Clipboard.SetBitmapAsync(new RenderTargetBitmap(new PixelSize(40, 20)));
        Key(Avalonia.Input.Key.Insert, RawInputModifiers.Shift);
        Until(() => Dialogs.Sheet is not null);
        _c.Check("Shift+Insert 로 그림", "올릴 곳을 묻는다", $"{Dialogs.Sheet?.GetType().Name}", Dialogs.Sheet is not null);
        Dialogs.CloseSheet();
        _c.Pump(300);

        // 오른쪽 단추 메뉴 — 링크 위에서는 링크 항목도
        await Clipboard.SetTextAsync("붙인글");
        Drag(At("beta"), At("beta"), clicks: 2);
        var plain = OpenMenu(At("one"));
        _c.Shot("terminal-menu");
        _c.Check("오른쪽 단추 메뉴", "복사·붙여넣기·모두 선택·찾기·올리기", string.Join(" / ", plain.Select(i => i.Header)),
            plain.Select(i => i.Header).SequenceEqual(new[] { "TerminalWindow_02", "TerminalWindow_04", "Term_SelectAll", "Con_Find", "Transfer_Pick" }.Select(k => L.T(k))) &&
            plain.All(i => i.IsEnabled) && Terminal.GetSelectedText() == "beta");
        Choose(plain, "TerminalWindow_02");
        _c.Check("메뉴의 복사", "beta", Copied(), Copied() == "beta");
        TypeOn("메뉴를 쓰고 바로 치기");

        var onLink = OpenMenu(At("example"));
        _c.Shot("terminal-menu-link");
        Choose(onLink, "Term_CopyLink");
        _c.Check("메뉴의 링크 주소 복사", Address, Copied(), Copied() == Address);
        Choose(OpenMenu(At("example")), "Mb_OpenLinkTitle");
        await CloseOpenedAsync("메뉴의 링크 열기", Address);
        Choose(OpenMenu(At("one")), "Term_SelectAll");
        var all = Terminal.GetSelectedText();
        _c.Check("메뉴의 모두 선택", "지난 출력부터", $"{all.Split('\n').Length}줄", all.Contains("지난 출력 1\n") && all.TrimEnd().EndsWith('#'));
        await Clipboard.SetTextAsync("붙인글");
        Choose(OpenMenu(At("one")), "TerminalWindow_04");
        Until(() => Prompt().EndsWith("붙인글"));
        _c.Check("메뉴의 붙여넣기", "붙인글", Prompt(), Prompt().EndsWith("# 붙인글"));
        ClearLine();
        Choose(OpenMenu(At("one")), "Con_Find");
        var find = Visible<TextBox>(_c).FirstOrDefault(t => t.IsFocused);
        _c.Check("메뉴의 찾기", "찾기 칸에 바로 쓴다", find?.PlaceholderText ?? "포커스 없음", find?.PlaceholderText == L.T("Con_FindHint"));
        Key(Avalonia.Input.Key.Escape, RawInputModifiers.None);
        await _c.Wait(new ConsoleSettingsStore().UpdateAsync(s => s with { TerminalPasteKeysToShell = false, TerminalRightClickMenu = false }));

        ClickMenu(_c, "Common_More", "Term_Guide");
        Until(() => Dialogs.Sheet is not null);
        _c.Pump(400);
        _c.Shot("terminal-guide");
        Dialogs.CloseSheet();
        _c.Pump(300);
    }

    private static List<MenuItem> OpenMenu(Point at)
    {
        Press(at, MouseButton.Right);
        Until(() => MenuItems().Count > 0);
        _c.Pump(200);
        return MenuItems();
    }

    private static List<MenuItem> MenuItems() => [.. _c.Window.GetVisualDescendants().OfType<MenuItem>().Where(i => i.IsEffectivelyVisible)];

    private static void Choose(List<MenuItem> menu, string textKey)
    {
        ClickAt(_c, menu.First(i => i.Header as string == L.T(textKey)));
        Until(() => MenuItems().Count == 0);
        _c.Pump(200);
    }

    // ------------------------------------------------------------------ 손가락

    private static async Task PickWithFingerAsync()
    {
        ShowSample();
        Hold(At("beta"));
        Picked("길게 누르기", "beta");
        var bar = Bar();
        _c.Shot("terminal-touch-bar");
        _c.Check("고른 곳의 막대", "복사·붙여넣기·모두 선택", string.Join(" / ", bar.Select(b => b.Content)),
            bar.Select(b => b.Content).SequenceEqual(new object[] { L.T("TerminalWindow_02"), L.T("TerminalWindow_04"), L.T("Term_SelectAll") }));
        var word = new Rect(At("beta"), At("beta", 3)).Inflate(new Thickness(20, 9, 20, 27)); // 고른 글과 아래 손잡이
        var place = RectOf((Control)bar[0].Parent!);
        _c.Check("막대 자리", "고른 글과 손잡이를 가리지 않는다", $"막대 {place} · 글 {word}", !place.Intersects(word));

        // 끝 손잡이를 옆으로 끌면 그 줄에서만 늘어난다
        var cell = Terminal.CellSize;
        var knob = At("beta", 3) + new Vector(cell.Width / 2 + 9, cell.Height / 2 + 9);
        Swipe(knob, knob + new Vector(cell.Width * 5, 3), 6);
        _c.Check("손잡이를 옆으로", "같은 줄에서 늘어남", Terminal.GetSelectedText(), Terminal.GetSelectedText().StartsWith("beta gam") && !Terminal.GetSelectedText().Contains('\n'));
        Tap(At("alpha"));
        Picked("탭", string.Empty);

        Hold(At("beta"));
        Tap(Bar().First());
        _c.Pump(300);
        _c.Check("막대의 [복사]", "beta", $"{Copied()} · {Dialogs.ToastText}", Copied() == "beta" && Dialogs.ToastText == L.T("TerminalWindow_M03") && Bar().Count == 0);

        // 빈 곳 — 붙여넣기
        var empty = OnTerminal(new Point(Terminal.Bounds.Width * 0.7, cell.Height * 1.5));
        Hold(empty);
        bar = Bar();
        _c.Shot("terminal-touch-paste");
        _c.Check("빈 곳을 길게 누르기", "붙여넣기·모두 선택", string.Join(" / ", bar.Select(b => b.Content)),
            bar.Select(b => b.Content).SequenceEqual(new object[] { L.T("TerminalWindow_04"), L.T("Term_SelectAll") }));
        Tap(bar[0]);
        Until(() => Prompt().EndsWith("beta"));
        _c.Check("막대의 [붙여넣기]", "입력 줄에 들어가고 키보드가 열린다", $"{Prompt()} · 입력 칸 {Terminal.IsInputFocused}", Prompt().EndsWith("# beta") && Terminal.IsInputFocused && Bar().Count == 0);
        ClearLine();
        await Clipboard.ClearAsync();
        Hold(empty);
        Tap(Bar()[0]);
        NothingPasted("빈 클립보드 붙여넣기");

        Hold(empty);
        Tap(Bar()[1]);
        var all = Terminal.GetSelectedText();
        _c.Shot("terminal-touch-all");
        _c.Check("막대의 [모두 선택]", "지난 출력부터", $"{all.Split('\n').Length}줄 · 막대 {Bar().Count}", all.Contains("지난 출력 1\n") && all.TrimEnd().EndsWith('#') && Bar().Count == 3);
        Tap(At("alpha"));

        // 기기가 손가락을 가져가면(뒤로 가기 제스처) 뗐다는 신호가 없다 — 그 뒤에도 그대로 쓸 수 있어야 한다
        IPointer? stolen = null;
        void Watch(object? sender, PointerPressedEventArgs e) => stolen = e.Pointer;
        Terminal.AddHandler(InputElement.PointerPressedEvent, Watch, handledEventsToo: true);
        _c.Window.TouchBegin(At("gamma"));
        _c.Pump(50);
        Terminal.RemoveHandler(InputElement.PointerPressedEvent, Watch);
        stolen!.Capture(null);
        _c.Pump(100);
        Hold(At("gamma"));
        Picked("손가락을 빼앗긴 뒤", "gamma");
        Tap(At("alpha"));

        Hold(At("example"));
        Picked("주소를 길게 누르기", Address);
        _c.Shot("terminal-touch-link");
        Tap(Bar()[^1]);
        await CloseOpenedAsync("막대의 [열기]", Address);
        Tap(At("alpha"));
    }

    private static async Task ScrollWithFingerAsync()
    {
        Run("clear; seq 1000");
        var middle = OnTerminal(new Point(Terminal.Bounds.Width / 2, Terminal.Bounds.Height * 0.3));
        Swipe(middle, middle + new Vector(0, 200), 8);
        var released = Terminal.ScrollOffset;
        _c.Pump(400);
        var rolling = Terminal.ScrollOffset;
        var touch = _c.Window.TouchBegin(middle);
        _c.Pump(50);
        var stopped = Terminal.ScrollOffset;
        _c.Pump(400);
        _c.Window.TouchEnd(touch, middle);
        _c.Pump(200);
        _c.Check("손가락 스크롤 관성", "놓은 뒤에도 굴러가다, 대면 멈춘다", $"놓음 {released} → {rolling} → 댐 {stopped} → {Terminal.ScrollOffset}",
            released > 0 && rolling > released && Terminal.ScrollOffset == stopped && !Terminal.HasSelection);
        _c.Shot("terminal-touch-scroll");

        var past = Terminal.Buffer.ScrollbackCount;
        var thumb = OnTerminal(Terminal.ScrollThumb!.Value.Center);
        Swipe(thumb, thumb - new Vector(0, 3000), 6);
        _c.Pump(300);
        _c.Check("스크롤 막대를 손가락으로", $"맨 위({past})", $"{Terminal.ScrollOffset}", Terminal.ScrollOffset == past);
        Tap(Visible<Button>(_c).First(b => b.Content as string == L.T("Tables_LogToEnd")));
        _c.Check("[맨 아래로]", "0", $"{Terminal.ScrollOffset}", Terminal.ScrollOffset == 0);

        // 새 출력
        Terminal.Send("sleep 1; echo 새것\r", false);
        _c.Pump(200);
        Swipe(middle, middle + new Vector(0, 200), 20);
        _c.Pump(300);
        Until(() => Terminal.GetAllText().Contains("\n새것\n"));
        _c.Pump(200);
        _c.Shot("terminal-touch-new-output");
        _c.Check("올려 보는 동안 새 출력", L.T("Term_NewOutput"), $"{Terminal.ScrollOffset}", Terminal.ScrollOffset > 0 && Shows(_c, L.T("Term_NewOutput")));
        Tap(Visible<Button>(_c).First(b => b.Content as string == L.T("Term_NewOutput")));

        ClickMenu(_c, "Common_More", "Con_Guide");
        Until(() => Dialogs.Sheet is not null);
        _c.Pump(400);
        _c.Shot("terminal-guide");
        Dialogs.CloseSheet();
        _c.Pump(300);
        await Task.CompletedTask;
    }

    // ------------------------------------------------------------------ 모든 기기

    /// <summary>괄호 붙여넣기가 꺼진 셸에 여러 줄 — 먼저 묻는다.</summary>
    private static async Task ConfirmLinesAsync()
    {
        Run("clear; bind 'set enable-bracketed-paste off'");
        await Clipboard.SetTextAsync("echo 하나\necho 둘\n");
        Click(_c, "TerminalWindow_04");
        Until(() => Dialogs.Current is not null);
        _c.Pump(300);
        _c.Shot("terminal-paste-lines");
        var asked = Dialogs.Current?.Message ?? string.Empty;
        _c.Check("여러 줄 붙여넣기", "몇 줄인지와 내용을 보이고 묻는다", asked.ReplaceLineEndings(" | "), asked == L.T("Terminal_PasteConfirm", 2, "echo 하나\necho 둘") && !Text().Contains("하나"));
        Dialogs.Current!.CancelCommand.Execute(null);
        _c.Pump(500);
        _c.Check("취소", "아무것도 보내지 않음", Prompt(), !Text().Contains("하나"));
        Click(_c, "TerminalWindow_04");
        Until(() => Dialogs.Current is not null);
        Dialogs.Current!.ConfirmCommand.Execute(null);
        Until(() => Lines().Contains("둘"));
        _c.Check("붙여넣기", "두 줄이 차례로 실행됨", string.Join(" / ", Lines().Where(l => l is "하나" or "둘")), Lines().Contains("하나") && Lines().Contains("둘"));
    }

    private static async Task OpenFilesAsync()
    {
        var guest = Guest(_c, 200);
        await OpenAsync(ConsoleTarget.ForGuest(guest.Node, guest.Kind, guest.VmId), "200", guest);
        ClickMenu(_c, "Common_More", "Term_Files");
        _c.WaitFor(() => _c.Nav.CurrentPage is not TerminalPage);
        _c.Pump(600);
        Dialogs.Current?.ConfirmCommand.Execute(null); // 컨테이너를 읽어도 되는지
        _c.Pump(1500);
        _c.Shot("terminal-files");
        var opened = _c.Nav.CurrentPage?.Header;
        await BackAsync(_c);
        Run("echo 이어짐");
        _c.Check("파일 관리자", "위에 열리고, 돌아오면 셸이 이어짐", $"{opened} · {_c.Nav.CurrentPage?.GetType().Name}",
            $"{opened}".Contains(guest.Name) && _c.Nav.CurrentPage == _page && Lines().Contains("이어짐"));
        await LeaveAsync();
        if (!PlatformInfo.IsTouch) OpenFilesInWindow(guest);
    }

    /// <summary>PC 에서 따로 연 창 — 파일 관리자도 그 창 안에서 열린다.</summary>
    private static void OpenFilesInWindow(PveResource guest)
    {
        ConsoleWindows.IsEnabled = true;
        ConsoleWindows.TryShow(new TerminalViewModel(_c.Session.Api, ConsoleTarget.ForGuest(guest.Node, guest.Kind, guest.VmId), "200", guest, _c.Session));
        var window = ConsoleWindows.All.Single();
        Until(() => window.HasConnectedTerminal);
        _c.Pump(500);
        var more = window.GetVisualDescendants().OfType<Button>().Last(b => b.Flyout is MenuFlyout && LabelOf(b) == L.T("Common_More"));
        ((MenuFlyout)more.Flyout!).Items.OfType<MenuItem>().First(i => i.Header as string == L.T("Term_Files")).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        _c.Pump(600);
        Dialogs.Current?.ConfirmCommand.Execute(null);
        _c.Pump(1500);
        var args = Environment.GetCommandLineArgs();
        window.CaptureRenderedFrame()!.Save(Path.Combine(args[Array.IndexOf(args, "--out") + 1], "terminal-files-window.png"), PngBitmapEncoderOptions.Default);
        var page = window.GetVisualDescendants().OfType<NavigationPage>().Single().CurrentPage;
        _c.Check("따로 연 창의 파일 관리자", "그 창 안에서 열리고, 셸은 이어져 있다", $"{page?.Header} · 메인 {_c.Nav.CurrentPage?.GetType().Name} · 연결 {window.HasConnectedTerminal}",
            $"{page?.Header}".Contains(guest.Name) && page is not TerminalPage && window.HasConnectedTerminal && _c.Nav.CurrentPage?.Header != page?.Header);
        window.Close();
        ConsoleWindows.IsEnabled = false;
    }

    /// <summary>처음 글자 크기 — 화면이 크면 크게, 직접 고른 것은 그대로, 창을 옮겨도 다시 접지 않는다.</summary>
    private static async Task CheckFontSizeAsync()
    {
        var store = new ConsoleSettingsStore();
        await _c.Wait(store.UpdateAsync(s => s with { TerminalFontSize = ConsoleSettings.DefaultTerminalFontSize, TerminalFontChosen = false, PhoneTerminalFontSize = null }));
        var (small, plain) = (TerminalView.DefaultFontSize, PlatformInfo.IsDesktop ? 14 : 12);
        TextScale.Follow(PlatformInfo.IsTouch ? new Size(1000, 1400) : new Size(3840, 2160));
        await OpenAsync(ConsoleTarget.ForNode("pve1"), "pve1 · 셸");
        var expected = Math.Round(plain * TextScale.Current);
        var big = Terminal.TerminalFontSize;
        _c.Shot("terminal-big-screen");

        // 작은 모니터로 옮겨도(배율이 달라져도) 글자와 칸 수는 그대로 — 셸이 다시 그리지 않는다
        var (columns, before) = (Terminal.Buffer.Columns, Log().Length);
        TextScale.Follow(_c.Window.ClientSize);
        _c.Pump(300);
        _c.Window.SetRenderScaling(1.5);
        _c.Pump(500);
        _c.Window.SetRenderScaling(1);
        _c.Pump(500);
        var resized = Log()[before..].Split('\n').Where(l => l.Contains("TERM resize")).ToList();
        _c.Check("큰 화면의 글자", $"{expected}px, 창을 옮겨도 다시 접지 않음", $"{big}px → {Terminal.TerminalFontSize}px · {columns} → {Terminal.Buffer.Columns}칸 · {string.Join(", ", resized)}",
            big == expected && big > plain && Terminal.TerminalFontSize == big && Terminal.Buffer.Columns == columns && resized.All(l => l.Contains($" {columns} ")));

        // 직접 고른 크기는 기억하고, Ctrl+0 이면 다시 화면에 맞춘다
        Key(Avalonia.Input.Key.D0, RawInputModifiers.Control);
        Key(Avalonia.Input.Key.OemPlus, RawInputModifiers.Control);
        _c.Pump(900);
        await LeaveAsync();
        await OpenAsync(ConsoleTarget.ForNode("pve1"), "pve1 · 셸");
        _c.Pump(500);
        var chosen = Terminal.TerminalFontSize;
        Key(Avalonia.Input.Key.D0, RawInputModifiers.Control);
        _c.Pump(900);
        var saved = store.LoadAsync();
        await _c.Wait(saved);
        _c.Check("고른 크기", $"{small + 1}px 를 기억, Ctrl+0 이면 고르지 않은 것으로", $"{chosen}px · 저장 {saved.Result.TerminalFontSize}/{saved.Result.TerminalFontChosen}/{saved.Result.PhoneTerminalFontSize?.ToString() ?? "없음"}",
            chosen == small + 1 && saved.Result is { TerminalFontSize: ConsoleSettings.DefaultTerminalFontSize, TerminalFontChosen: false, PhoneTerminalFontSize: null });
        await LeaveAsync();
    }
}
