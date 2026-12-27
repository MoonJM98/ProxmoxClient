using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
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
using ProxmoxClient.UI.Views;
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

    private static TerminalViewModel Vm => (TerminalViewModel)_page.DataContext!;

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
            CopyLinksWithFinger();
            TapFlowingLink();
            CloseTopFirst();
            if (c.Window.Width < 600) TypeOnSide();
            await ScrollWithFingerAsync();
            PickFlowingWithFinger();
            TypeWithSoftKeyboard();
        }
        else
        {
            PickWithMouse();
            PickFlowing();
            await PickBlankAsync();
            PickNothing();
            await PasteWithMouseAsync();
            PasteInFullScreen();
            await TypeWhilePastingAsync();
            CopyFromProgram();
            UseKeys();
            await OpenLinksAsync();
            CopyLinksWithMouse();
            ScrollWithMouse();
            await UseMouseProgramAsync();
            await ChangeSettingsAsync();
            OpenAnotherShell();
        }

        CopyWhileRedrawing();
        CopyWrapped();
        CopyLastResult();
        ListLinks();
        TypeEmoji();
        CopyRemotely();
        await ReadLostShellAsync();
        await ConfirmLinesAsync();
        KeepHistory();
        await ReconnectAsync();
        await ReadLostUpgradeAsync();
        await CloseBlinkingAsync();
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

    /// <summary>출력이 흐르는 동안 — 누르고 있으면 그 자리에 머물러 누른 글부터 고를 수 있고, 그냥 떼면 다시 따라간다.</summary>
    private static void PickFlowing()
    {
        StartFlow();
        var at = At("흐름15");
        _c.Window.MouseDown(at, MouseButton.Left);
        Flow(3);
        var held = At("흐름15") == at;
        _c.Window.MouseUp(at, MouseButton.Left);
        Flow(2);
        _c.Check("흐르는 출력을 그냥 누르기", "누르는 동안만 머물고, 떼면 새 출력을 따라간다", $"머묾 {held} · 뗀 뒤 {Terminal.ScrollOffset}",
            held && Terminal.ScrollOffset == 0 && !Shows(_c, L.T("Term_NewOutput")));

        var (from, to) = (At("흐름20"), At("흐름20", 3));
        _c.Pump(600);
        _c.Window.MouseDown(from, MouseButton.Left);
        Flow(3);
        _c.Window.MouseMove(to, RawInputModifiers.LeftMouseButton);
        _c.Window.MouseUp(to, MouseButton.Left);
        Picked("흐르는 출력에서 끌기", "흐름20");
        StopFlow();
    }

    /// <summary>복사할 글이 없는 선택(빈칸뿐·지난 출력에서 버려짐)은 Ctrl+C 와 붙여넣기를 막지 않는다.</summary>
    private static async Task PickBlankAsync()
    {
        ShowSample();
        var blank = OnTerminal(new Point(Terminal.Bounds.Width * 0.7, Terminal.CellSize.Height * 1.5));
        Drag(blank, blank + new Vector(6, 0));
        Interrupt("빈칸만 고르고 Ctrl+C");
        await Clipboard.SetTextAsync("붙인글");
        foreach (var button in new[] { MouseButton.Right, MouseButton.Middle })
        {
            Drag(blank, blank + new Vector(6, 0));
            Press(blank, button);
            Until(() => Prompt().EndsWith("붙인글"));
            _c.Check($"빈칸만 고르고 {button} 단추", "클립보드 붙여넣기", Prompt(), Prompt().EndsWith("# 붙인글"));
            ClearLine();
        }

        ShowSample();
        Terminal.Send("sleep 2; seq 4000\r", false);
        _c.Pump(200);
        Drag(At("beta"), At("beta"), clicks: 2);
        Until(() => Prompt().EndsWith('#'));
        Interrupt("고른 글이 지난 출력에서 버려진 뒤 Ctrl+C");
    }

    private static void Interrupt(string name)
    {
        var before = Log().Length;
        Key(Avalonia.Input.Key.C, RawInputModifiers.Control);
        _c.WaitFor(() => Log()[before..].Contains(@"\x03"), 2000);
        _c.Check(name, "셸로 ^C", Log()[before..].Trim(), Log()[before..].Contains(@"\x03") && !Terminal.HasSelection);
        ClearLine();
    }

    /// <summary>빈 곳을 끈 것은 고른 것이 아니다 — 보이지도 않는데 Ctrl+C 가 복사가 되면 명령을 멈출 수 없다.</summary>
    private static void PickNothing()
    {
        Terminal.Send("clear; sleep 60\r", false);
        _c.Pump(500);
        var cell = Terminal.CellSize;
        Drag(OnTerminal(new Point(cell.Width * 30, cell.Height * 8)), OnTerminal(new Point(cell.Width * 45, cell.Height * 10)));
        Key(Avalonia.Input.Key.C, RawInputModifiers.Control);
        _c.WaitFor(() => Prompt().EndsWith('#'), 3000);
        _c.Check("빈 곳을 끈 뒤 Ctrl+C", "하던 명령이 멈춘다", Prompt(), Prompt().EndsWith('#'));
        Terminal.ClearSelection();
        Key(Avalonia.Input.Key.C, RawInputModifiers.Control);
        Until(() => Prompt().EndsWith('#'));
    }

    private static void UseKeys()
    {
        Run("clear; printf '\\e='"); // nano·less 가 켜는 응용 키패드 모드
        foreach (var digit in "105")
            if (!Handled(Avalonia.Input.Key.NumPad0 + (digit - '0'), RawInputModifiers.None)) _c.Window.KeyTextInput(digit.ToString());
        _c.WaitFor(() => Prompt().EndsWith("# 105"), 2000);
        _c.Check("응용 키패드 모드의 숫자 키패드", "숫자가 들어간다", Prompt(), Prompt().EndsWith("# 105"));
        ClearLine();
        Run("printf '\\e>'; clear");

        var handled = Handled(Avalonia.Input.Key.F4, RawInputModifiers.Alt);
        _c.Pump(300);
        _c.Check("Alt+F4", "창에 넘긴다", $"{(handled ? "앱이 처리" : "넘김")} · {Prompt()}", !handled && Prompt().EndsWith('#'));

        Key(Avalonia.Input.Key.Apps, RawInputModifiers.None);
        _c.Pump(300);
        _c.Shot("terminal-menu-key");
        var menu = string.Join(" / ", MenuItems().Select(i => i.Header));
        _c.Check("메뉴 키", "터미널의 메뉴", menu, menu.Contains(L.T("Term_SelectAll")));
        Key(Avalonia.Input.Key.Escape, RawInputModifiers.None);
        _c.Pump(300);
        TypeOn("메뉴를 닫은 뒤");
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

    /// <summary>클립보드가 늦게 답해도(원격 데스크톱과 나눠 쓰는 PC 등) 이어 친 것은 붙여넣은 글 뒤에 간다.</summary>
    private static async Task TypeWhilePastingAsync()
    {
        Run("clear");
        await Clipboard.SetDataAsync(new LateText("echo 늦은"));
        Key(Avalonia.Input.Key.V, RawInputModifiers.Control);
        _c.Window.KeyTextInput("글");
        Key(Avalonia.Input.Key.V, RawInputModifiers.Control); // 아직 읽는 중 — 두 번 넣지 않는다
        Key(Avalonia.Input.Key.Enter, RawInputModifiers.None);
        Until(() => Lines().Contains("늦은글"));
        _c.Pump(500);
        _c.Check("늦게 답하는 클립보드", "붙여넣은 글, 이어 친 글, Enter 순서로 한 번", string.Join(" / ", Lines().Where(l => l.Length > 0)),
            Lines().Contains("늦은글") && Prompt().EndsWith('#'));
        ClearLine();
    }

    /// <summary>원격 프로그램의 복사(OSC 52) — 다른 프로그램이 클립보드를 잡고 있으면 넣었다고 하지 않는다.</summary>
    private static void CopyFromProgram()
    {
        const string copy = "clear; printf '\\e]52;c;aGVsbG8=\\a'";
        var inner = Clipboard.GetType().GetField("_clipboardImpl", BindingFlags.NonPublic | BindingFlags.Instance)!;
        var real = inner.GetValue(Clipboard);
        inner.SetValue(Clipboard, DispatchProxy.Create(inner.FieldType, typeof(BusyClipboard)));
        Run(copy);
        inner.SetValue(Clipboard, real);
        _c.Check("클립보드가 잡혀 있을 때 원격 복사", L.T("Common_ClipboardBusy"), $"{Dialogs.ToastText}", Dialogs.ToastText == L.T("Common_ClipboardBusy"));
        Run(copy);
        _c.Check("원격 복사", "hello", $"{Copied()} · {Dialogs.ToastText}", Copied() == "hello" && Dialogs.ToastText == L.T("Terminal_RemoteCopied", 5));
    }

    private static async Task OpenLinksAsync()
    {
        ShowSample();
        var surface = (Control)Terminal.Children[0];
        string Pointer() => $"{surface.Cursor}";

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
        _c.Check("링크 가리키기", "Ctrl 을 누르는 동안만 손 모양", $"{plain} → {over} → {held} → {Pointer()}",
            (plain, over, held, Pointer()) == ("Ibeam", "Ibeam", "Hand", "Ibeam"));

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
        Until(() => Dialogs.Current?.Message == L.T("Mb_OpenLinkFailed", address));
        _c.Check(name, address, Dialogs.Current?.Message ?? "없음", Dialogs.Current?.Message == L.T("Mb_OpenLinkFailed", address));
        Dialogs.Current?.CancelCommand.Execute(null);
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
        Press(At("alpha"), MouseButton.Right);
        _c.Pump(200);
        _c.Check("마우스를 받는 프로그램에서 오른쪽 단추", "앱이 고른 글을 복사", Copied(), Copied() == "one two" && !Terminal.HasSelection);
        ClearLine(); // bash 는 마우스 보고를 글자로 받는다

        // 누른 채 다른 창이 마우스를 가져갔다 — 프로그램은 끌기가 끝난 것을 알아야 한다
        before = Log().Length;
        PointerOf(() => _c.Window.MouseDown(At("alpha"), MouseButton.Left)).Capture(null);
        _c.WaitFor(() => Released(Log()[before..]), 2000);
        _c.Window.MouseUp(At("alpha"), MouseButton.Left);
        _c.Check("누른 채 마우스를 빼앗김", "뗐다고 알림", Log()[before..].Trim().ReplaceLineEndings(" "), Released(Log()[before..]));
        ClearLine();
        Run("printf '\\e[?1002l\\e[?1006l'");

        // 누르자마자 끝나는 프로그램 — 뗀 것은 셸에 보내지 않는다
        Terminal.Send("printf '\\e[?1002h\\e[?1006h'; read -rsd M; printf '\\e[?1002l\\e[?1006l'\r", false);
        Until(() => Terminal.Buffer.MouseTracking == MouseTracking.Drag);
        _c.Window.MouseDown(At("alpha"), MouseButton.Left);
        Until(() => Terminal.Buffer.MouseTracking == MouseTracking.None && Prompt().EndsWith('#'));
        _c.Window.MouseUp(At("alpha"), MouseButton.Left);
        _c.Pump(300);
        _c.Check("누르자마자 끝난 프로그램", "셸에 글자가 찍히지 않는다", Prompt(), Prompt().EndsWith('#'));
        ClearLine();

        static bool Released(string log) => Regex.IsMatch(log, @"\[<0;\d+;\d+m");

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
        _c.Check("오른쪽 단추 메뉴", "복사·붙여넣기·모두 선택·마지막 결과·찾기·올리기", string.Join(" / ", plain.Select(i => i.Header)),
            plain.Select(i => i.Header).SequenceEqual(new[] { "TerminalWindow_02", "TerminalWindow_04", "Term_SelectAll", "Term_CopyLast", "Con_Find", "Transfer_Pick" }.Select(k => L.T(k))) &&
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
        _c.Check("막대의 [모두 선택]", "지난 출력부터", $"{all.Split('\n').Length}줄 · 막대 {Bar().Count}", all.Contains("지난 출력 1\n") && all.TrimEnd().EndsWith('#') && Bar().Count == 2);
        Tap(At("alpha"));

        // 기기가 손가락을 가져가면(뒤로 가기 제스처) 뗐다는 신호가 없다 — 그 뒤에도 그대로 쓸 수 있어야 한다
        PointerOf(() => _c.Window.TouchBegin(At("gamma"))).Capture(null);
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

    /// <summary>출력이 흐르는 동안 길게 누르기 — 기다리는 사이 밀려 올라가도 누른 글이 골라진다.</summary>
    private static void PickFlowingWithFinger()
    {
        StartFlow();
        var at = At("흐름15");
        var touch = _c.Window.TouchBegin(at);
        Flow(3);
        _c.Pump(600);
        _c.Window.TouchEnd(touch, at);
        _c.Pump(200);
        Picked("흐르는 출력을 길게 누르기", "흐름15");
        _c.Check("누른 글의 자리", "다시 손가락 아래", $"{Terminal.ScrollOffset}줄 올림", At("흐름15") == at);

        // 고른 글이 화면에서 지워졌다 — 복사할 것이 없으면 고른 것을 푼다
        StopFlow();
        Terminal.Send("sleep 1; clear\r", false);
        _c.Pump(200);
        Hold(At("흐름15"));
        Until(() => !Text().Contains("흐름15"));
        Tap(Bar().First());
        _c.Check("지워진 글 [복사]", "고른 것이 풀리고 막대가 닫힌다", $"고름 {Terminal.HasSelection} · 막대 {Bar().Count}", !Terminal.HasSelection && Bar().Count == 0);
    }

    // ------------------------------------------------------------------ 모든 기기

    /// <summary>Windows 는 이모지를 반쪽씩 보낸다 — 셸에는 온전히 가고, 찾기 칸에서도 찾아진다.</summary>
    private static void TypeEmoji()
    {
        Run("clear");
        TypeHalves();
        _c.WaitFor(() => Prompt().EndsWith("😀"), 2000);
        _c.Check("이모지를 반쪽씩 치기", "😀", Prompt(), Prompt().EndsWith("# 😀"));
        Click(_c, PlatformInfo.IsTouch ? "Con_FindHint" : "Con_Find");
        TypeHalves();
        _c.Check("찾기 칸의 이모지", "1/1", string.Join(' ', TextBlocks(_c).Select(t => t.Text).Where(t => t?.Contains('/') == true)), Shows(_c, "1/1"));
        Key(Avalonia.Input.Key.Escape, RawInputModifiers.None);
        ClearLine();

        static void TypeHalves()
        {
            foreach (var half in "😀")
            {
                _c.Window.KeyTextInput($"{half}");
                _c.Pump(200);
            }
        }
    }

    /// <summary>원격 프로그램의 복사(OSC 52) — 클립보드에 정말 넣었을 때만 그렇다고 알린다.</summary>
    private static void CopyRemotely()
    {
        var copy = $"clear; printf '\\e]52;c;{Convert.ToBase64String(Encoding.UTF8.GetBytes("원격 글"))}\\a'";
        var told = L.T("Terminal_RemoteCopied", 4);
        Run(copy);
        _c.Check("원격 프로그램의 복사", told, $"{Copied()} · {Dialogs.ToastText}", Copied() == "원격 글" && Dialogs.ToastText == told);

        var place = typeof(ClipboardHelper).GetProperty("TopLevel", BindingFlags.Static | BindingFlags.NonPublic)!;
        var window = place.GetValue(null);
        place.SetValue(null, null);
        Dialogs.Toast("-");
        Run(copy);
        _c.Check("클립보드에 넣지 못한 원격 복사", "넣었다고 하지 않는다", $"{Dialogs.ToastText}", Dialogs.ToastText == "-");
        place.SetValue(null, window);
    }

    /// <summary>마우스를 받는 전체 화면 프로그램을 쓰다 끊겼다 — 남은 글은 고를 수 있고, 새 셸은 그 상태를 물려받지 않는다.</summary>
    private static async Task ReadLostShellAsync()
    {
        Run("clear; seq 200");
        Terminal.Send("printf '\\e[?1049h\\e[H\\e[?1;1002;1006h\\e[?25l남은 글 하나'; sleep 60\r", false);
        Until(() => Text().StartsWith("남은 글"));
        var vm = (TerminalViewModel)_page.DataContext!;
        await _c.Wait(vm.DisconnectAsync());
        _c.Pump(300);
        if (PlatformInfo.IsTouch) Hold(At("남은"));
        else Drag(At("남은"), At("글"));
        Picked("끊긴 화면에서 고르기", PlatformInfo.IsTouch ? "남은" : "남은 글");
        _c.Shot("terminal-disconnected");

        await _c.Wait(vm.ConnectAsync());
        Until(() => Prompt().EndsWith('#'));
        _c.Pump(300);
        var before = Log().Length;
        var middle = OnTerminal(new Point(Terminal.Bounds.Width / 2, Terminal.Bounds.Height * 0.3));
        if (PlatformInfo.IsTouch) Swipe(middle, middle + new Vector(0, 200), 8);
        else LeftClick(middle);
        _c.Pump(300);
        var (sent, buffer, scrolled) = (Log()[before..], Terminal.Buffer, Terminal.ScrollOffset);
        _c.Shot("terminal-reconnected");
        _c.Check("다시 연결한 셸", "보통 화면·커서 보임, 지난 출력이 그대로 있고 누르거나 끌어도 셸에 글자가 찍히지 않는다",
            $"대체 {buffer.IsAlternateScreen} · 마우스 {buffer.MouseTracking} · 커서 {buffer.CursorVisible} · 올려 봄 {scrolled} · 보냄 '{sent.Trim()}'",
            buffer is { IsAlternateScreen: false, MouseTracking: MouseTracking.None, CursorVisible: true, ApplicationCursorKeys: false } &&
            Terminal.GetAllText().Contains("\n200\n") && !sent.Contains("TERM input") && (!PlatformInfo.IsTouch || scrolled > 0));
        Terminal.Send("\r", false); // 맨 아래로
        _c.Pump(300);
    }

    /// <summary>닫은 터미널은 지난 출력과 함께 메모리에서 사라진다 — 깜박이는 커서를 켠 채 닫아도.</summary>
    private static async Task CloseBlinkingAsync()
    {
        await OpenAsync(ConsoleTarget.ForNode("pve1"), "pve1 · 셸");
        var closed = Blink();
        await LeaveAsync();
        await OpenAsync(ConsoleTarget.ForNode("pve1"), "pve1 · 셸"); // 검사가 붙잡고 있던 것도 놓는다
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        _c.Check("깜박이는 커서를 켠 채 닫은 터미널", "메모리에서 사라짐", closed.IsAlive ? "남아 있음" : "사라짐", !closed.IsAlive);
        await LeaveAsync();

        static WeakReference Blink()
        {
            Run("printf '\\e[5 q'");
            return new WeakReference(Terminal);
        }
    }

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

        // 엑셀 칸·메모장에서 복사한 한 줄 — 비밀번호일 수 있어 화면에 보이며 묻지 않는다
        await PasteOneLineAsync("끝에 줄바꿈이 붙은 한 줄", "echo 셋\r\n");
        await PasteOneLineAsync("제어 문자가 숨은 한 줄", "echo 셋\u000f"); // ^O 는 셸에서 Enter 와 같다
    }

    private static async Task PasteOneLineAsync(string name, string text)
    {
        Run("clear");
        await Clipboard.SetTextAsync(text);
        Click(_c, "TerminalWindow_04");
        _c.Pump(500);
        _c.Check(name, "묻지 않고 넣기만 한다", $"{Dialogs.Current?.Title ?? "묻지 않음"} · {string.Join(" / ", Lines().Where(l => l.Length > 0))}",
            Dialogs.Current is null && Prompt().EndsWith("# echo 셋") && !Lines().Contains("셋"));
        Dialogs.Current?.CancelCommand.Execute(null);
        _c.Pump(200);
        Terminal.FocusInput();
        ClearLine();
    }

    /// <summary>최근 명령 — 앞에 빈칸을 둔 것은 남기지 않고, 편집기 안에서는 열지 않는다. [기록]이 없는 PC 는 아무것도 남기지 않는다.</summary>
    private static void KeepHistory()
    {
        Run("clear");
        foreach (var command in new[] { "echo 남길 것", " echo 비밀" })
        {
            Terminal.Send(command, false);
            Until(() => Prompt().EndsWith(command));
            Key(Avalonia.Input.Key.Enter, RawInputModifiers.None);
            Until(() => Prompt().EndsWith('#'));
        }

        var profile = Vm.Api.Profile;
        var kept = new TerminalHistory($"{profile.Host}:{profile.Port}|{Vm.Target.BasePath}").Items;
        _c.Check("명령 기록", PlatformInfo.IsTouch ? "앞에 빈칸을 둔 것은 남기지 않는다" : "PC 는 남기지 않는다", string.Join(" / ", kept.Take(3)),
            kept.Contains("echo 남길 것") == PlatformInfo.IsTouch && !kept.Contains("echo 비밀"));
        if (!PlatformInfo.IsTouch) return;

        Terminal.Send("less /etc/passwd\r", false);
        Until(() => Terminal.Buffer.IsAlternateScreen);
        _page.ShowHistory();
        _c.Pump(200);
        _c.Check("편집기 안의 [기록]", L.T("Term_HistoryShellOnly"), $"{Dialogs.ToastText} · 목록 {_page.AssistItems.Count}개",
            Dialogs.ToastText == L.T("Term_HistoryShellOnly") && _page.AssistItems.Count == 0);
        Terminal.Send("q", false);
        Until(() => Prompt().EndsWith('#'));

        _page.ShowHistory();
        _c.Pump(300);
        _c.Shot("terminal-history");
        Tap(Visible<Button>(_c).First(b => ToolTip.GetTip(b) as string == L.T("Term_Forget")));
        _c.Pump(200);
        _c.Check("기록에서 지우기", "맨 위 명령만 지우고 입력 줄은 그대로", $"{string.Join(" / ", _page.AssistItems.Take(2))} · {Prompt()}",
            !_page.AssistItems.Contains("less /etc/passwd") && _page.AssistItems.Contains("echo 남길 것") && Prompt().EndsWith('#'));
        Tap(_page.GetVisualDescendants().OfType<Button>().First(b => b.Content as string == "✕"));
    }

    /// <summary>다시 연결 — 새 셸에는 앞 프로그램이 켜 둔 것이 남지 않고, 게스트의 콘솔은 하던 프로그램으로 이어진다.</summary>
    private static async Task ReconnectAsync()
    {
        const string clean = "대체 화면 False · 마우스 None · 포커스 알림 False · 커서 True";
        Run("clear; echo 지난출력");
        Terminal.Send("치던 줄", false);
        Until(() => Prompt().EndsWith("치던 줄"));
        var rows = Terminal.Buffer.Rows;
        Drop();
        _c.Pump(300);
        _c.Shot("terminal-lost");
        _c.Check("노드 셸이 끊긴 화면", $"{L.T("Term_NewShell")} — 셸의 줄 수는 그대로", $"{Vm.Status} · {rows} → {Terminal.Buffer.Rows}줄",
            Vm.Status?.Contains(L.T("Term_NewShell")) == true && Terminal.Buffer.Rows == rows);
        Reconnect();
        Until(() => Prompt().EndsWith('#'));
        var lines = Lines().Where(l => l.Length > 0).ToList();
        _c.Check("노드 셸을 다시 연결", "지난 출력 아래 새 줄에서", string.Join(" / ", lines), lines is ["지난출력", "root@pve1:~# 치던 줄", "root@pve1:~#"]);

        var left = ReconnectInProgram();
        _c.Check("프로그램을 쓰다 끊긴 노드 셸", clean, left, left == clean);
        _c.Check("끊기기 전에 보던 글", "새 셸 위에 남는다", Text().ReplaceLineEndings(" "), Text().Contains("보던 대화"));
        Terminal.Send("seq 7\r", false);
        _c.Pump(500);
        _c.Check("새 셸의 출력", "지난 출력 아래로 차례로", string.Join(" / ", Lines().Where(l => l.Length > 0)), Text().Contains("지난출력") && Text().Contains("1\n2\n3\n4\n5\n6\n7\n"));
        await LeaveAsync();

        var guest = Guest(_c, 200);
        await OpenAsync(ConsoleTarget.ForGuest(guest.Node, guest.Kind, guest.VmId), "200", guest);
        left = ReconnectInProgram();
        _c.Check("프로그램을 쓰다 끊긴 컨테이너 콘솔", "켜 둔 것이 그대로", left, left == "대체 화면 True · 마우스 Drag · 포커스 알림 True · 커서 False");
        using (WriteConfirmation.Begin("test", confirmed: true))
        {
            await _c.Wait(_c.Session.Api.StopGuestAsync(guest.Node, guest.Kind, guest.VmId));
            Until(() => Vm.IsGuestOff);
            await _c.Wait(_c.Session.Api.StartGuestAsync(guest.Node, guest.Kind, guest.VmId));
        }

        Until(() => Vm.IsConnected);
        _c.Pump(500);
        _c.Check("껐다 켠 컨테이너의 콘솔", clean, Modes(), Modes() == clean);

        // 게스트를 찾는 동안(2초까지) — 눌린 것을 알 수 있고, 화면을 닫으면 그만둔다
        Drop();
        _c.Pump(5500); // 방금 읽은 목록을 다시 쓰지 않게
        _c.Fake("resources_delay_ms=1500");
        Click(_c, "Console_Reconnect");
        _c.Pump(200);
        _c.Check("[다시 연결]을 누른 뒤", L.T("ConsoleWindow_06"), $"{Vm.Status}", Vm.IsConnecting && Vm.Status == L.T("ConsoleWindow_06"));
        var log = Log().Length;
        await LeaveAsync();
        _c.Pump(3000);
        _c.Fake("resources_delay_ms=0");
        _c.Check("게스트를 찾는 사이 화면을 닫음", "셸을 열지 않는다", Log()[log..].Contains("TERM termproxy") ? "열었다" : "열지 않음", !Log()[log..].Contains("TERM termproxy"));
    }

    /// <summary>업그레이드 창이 끊겼다 — 다시 연결하면 새 셸이 아니라 그 명령이 다시 돈다.</summary>
    private static async Task ReadLostUpgradeAsync()
    {
        await OpenAsync(ConsoleTarget.ForNode("pve1", "upgrade"), "pve1 · 업그레이드");
        Drop();
        _c.Check("끊긴 업그레이드 창", "새 셸이 열린다고 하지 않는다", $"{Vm.Status}", Vm.Status?.Length > 0 && !Vm.Status.Contains(L.T("Term_NewShell")));
        await LeaveAsync();
    }

    /// <summary>화면 전체를 쓰는 프로그램을 켜 둔 채 끊겼다가 다시 연결한다.</summary>
    private static string ReconnectInProgram()
    {
        Terminal.Send("printf '\\e[?1049h보던 대화\\e[?1002;1004h\\e[?25l\\e[2;3r\\e[31m'; sleep 100\r", false);
        Until(() => Terminal.Buffer is { IsAlternateScreen: true, CursorVisible: false });
        Drop();
        Reconnect();
        return Modes();
    }

    private static void Drop()
    {
        _c.Fake("console_drop=" + Environment.TickCount64);
        Until(() => Vm.CanReconnect);
    }

    private static void Reconnect()
    {
        Click(_c, "Console_Reconnect");
        Until(() => Vm.IsConnected);
        _c.Pump(500);
    }

    private static string Modes()
    {
        var b = Terminal.Buffer;
        return $"대체 화면 {b.IsAlternateScreen} · 마우스 {b.MouseTracking} · 포커스 알림 {b.FocusReporting} · 커서 {b.CursorVisible}";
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
        window.SaveFrame(Path.Combine(args[Array.IndexOf(args, "--out") + 1], "terminal-files-window.png"));
        var (page, main) = (window.Navigator.CurrentPage, _c.Nav.CurrentPage);
        _c.Check("따로 연 창의 파일 관리자", "그 창 안에서 열리고, 셸은 이어져 있다", $"{page?.Header} · 메인 {main?.GetType().Name} · 연결 {window.HasConnectedTerminal}",
            $"{page?.Header}".Contains(guest.Name) && page is not TerminalPage && window.HasConnectedTerminal && main?.Header != page?.Header);

        var method = window.GetVisualDescendants().OfType<Button>().First(b => ToolTip.GetTip(b) as string == L.T("Guest2_FilesMethod"));
        ((MenuFlyout)method.Flyout!).Items.OfType<MenuItem>().First(i => i.Header as string == "SFTP").RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        Until(() => window.Navigator.CurrentPage != page);
        _c.Pump(500);
        foreach (var key in new[] { "Sftp_Add", "Sftp_ManageAccounts" }) Press(L.T(key));
        var sftp = window.Navigator.CurrentPage?.Header;
        Press(L.T("Sftp_KeySetup"));
        Until(() => window.Navigator.CurrentPage?.Header != sftp);
        _c.Check("그 파일 관리자의 SFTP 설정과 SSH 키 설정", "메인 창이 아니라 그 창에 열린다", $"{sftp} → {window.Navigator.CurrentPage?.Header} · 메인 그대로 {_c.Nav.CurrentPage == main}",
            sftp as string == L.T("Sftp_Connect") && window.Navigator.CurrentPage?.Header as string == L.T("SshSetup_Title") && _c.Nav.CurrentPage == main);
        window.Close();
        ConsoleWindows.IsEnabled = false;

        void Press(string label)
        {
            var button = window.GetVisualDescendants().OfType<Button>().Last(b => b.IsEffectivelyVisible && LabelOf(b) == label);
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            button.Command?.Execute(button.CommandParameter);
            _c.Pump(500);
        }
    }

    /// <summary>처음 글자 크기 — 화면이 크면 크게, 직접 고른 것은 그대로, 창을 옮겨도 다시 접지 않는다.</summary>
    private static async Task CheckFontSizeAsync()
    {
        var store = new ConsoleSettingsStore();
        await _c.Wait(store.UpdateAsync(s => s with { TerminalFontSize = ConsoleSettings.DefaultTerminalFontSize, TerminalFontChosen = false, PhoneTerminalFontSize = null }));
        var plain = PlatformInfo.IsDesktop ? 14 : 12;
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
        var small = TerminalView.DefaultFontSize;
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
