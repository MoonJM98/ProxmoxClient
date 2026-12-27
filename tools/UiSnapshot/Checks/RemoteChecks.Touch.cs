using Avalonia;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.VisualTree;
using ProxmoxClient.Core.Vnc;
using ProxmoxClient.UI.Localization;
using ProxmoxClient.UI.Services;
using ProxmoxClient.UI.Views;
using ProxmoxClient.UI.Views.Console;
using ProxmoxClient.UI.Views.Controls;
using static UiSnapshot.Checks.Screen;

namespace UiSnapshot.Checks;

public static partial class RemoteChecks
{
    /// <summary>휴대폰·태블릿 — 손가락으로 누르고 끈다.</summary>
    private static async Task TouchAsync()
    {
        await SetAsync(s => s with { TouchGuideShown = true });
        _window = _c.Window;
        await _c.Wait(ConsoleLauncher.OpenAsync(_c.Session, Screen.Guest(_c, 100), ConsoleProtocol.Vnc));
        _page = (ConsolePage)_c.Nav.CurrentPage!;
        Until(() => Vm.IsConnected && Vm.Clipboard.IsCompleted);
        _c.Pump(500);
        Click(_page.GetVisualDescendants().OfType<FloatingBubble>().Single());
        Shot("remote-bar");
        CheckBar();
        await MouseModeButtonsAsync();
        TouchModeButtons();
        MultiTouch();
        await TouchClipboardAsync();
        await TouchUploadAsync();
        TypeWithSoftKeyboard();
        KeyboardOverScreen();
        await BubbleAsync();
    }

    private static ToggleButton Toggle(string labelKey) => (ToggleButton)ButtonIn(_page, L.T(labelKey));

    /// <summary>명령 줄은 옆으로 밀지 않고 모두 보인다.</summary>
    private static void CheckBar()
    {
        var row = (Panel)Toggle("Rem_Hold").Parent!;
        var buttons = row.Children.OfType<Button>().Where(b => b.IsVisible).ToList();
        var lines = buttons.Select(b => Math.Round(b.Bounds.Y)).Distinct().Count();
        var right = buttons.Max(b => b.TranslatePoint(new Point(b.Bounds.Width, 0), _window)!.Value.X);
        var smallest = buttons.Min(b => b.Bounds.Height);
        _c.Check("아래 막대", "명령 단추가 모두 화면 안에, 폭 600 이상이면 한 줄(좁으면 두 줄), 손가락 크기", $"{lines}줄 · 오른쪽 끝 {right:F0}/{_window.Width:F0} · 높이 {smallest:F0}",
            lines == (_window.Width >= 600 ? 1 : 2) && right <= _window.Width && smallest >= 40);
        // 설명이 이름을 대신하면 Ctrl·Alt·Shift 가 모두 '한 번 누르면 …'으로 읽힌다
        var spoken = _page.GetVisualDescendants().OfType<ToggleButton>().Where(b => b.IsEffectivelyVisible)
            .Select(b => ControlAutomationPeer.CreatePeerForElement(b).GetName()).ToList();
        _c.Check("아래 막대 낭독", "누르는 단추마다 보이는 글자를 읽는다", string.Join(" · ", spoken),
            new[] { L.T("Rem_Hold"), L.T("Rem_MiddleClick"), L.T("Rem_RightClick"), "Ctrl", "Alt", "Shift" }.All(spoken.Contains) &&
            !AccessChecks.Unnamed(_page).Any());
    }

    private static Point At(double dx, double dy)
    {
        var surface = Surface;
        return surface.TranslatePoint(new Point(surface.Bounds.Width / 2 + dx, surface.Bounds.Height / 2 + dy), _window)!.Value;
    }

    private static void Tap(Point at)
    {
        var touch = _window.TouchBegin(at, RawInputModifiers.None);
        _c.Pump(30);
        _window.TouchEnd(touch, at, RawInputModifiers.None);
        _c.Pump(100);
    }

    private static void Swipe(Point from, Vector by) => Fingers((from, by));

    /// <summary>손가락마다 <c>By</c> 만큼 움직이고 차례로 뗀다 — 뗄 때마다 그 손가락의 캡처 해제가 따라온다.</summary>
    private static void Fingers(params (Point From, Vector By)[] fingers)
    {
        var touches = fingers.Select(f => _window.TouchBegin(f.From, RawInputModifiers.None)).ToList();
        for (var i = 1; i <= 8; i++)
        {
            foreach (var (touch, (from, by)) in touches.Zip(fingers)) _window.TouchMove(touch, from + by * i / 8, RawInputModifiers.None);
            _c.Pump(16);
        }

        foreach (var (touch, (from, by)) in touches.Zip(fingers)) _window.TouchEnd(touch, from + by, RawInputModifiers.None);
        _c.Pump(100);
    }

    /// <summary>두 손가락으로 민다.</summary>
    private static void Pan(Vector by) => Fingers((At(-40, 0), by), (At(40, 0), by));

    /// <summary>두 손가락으로 벌린다.</summary>
    private static void Pinch(double by) => Fingers((At(-30, 0), new Vector(-by, 0)), (At(30, 0), new Vector(by, 0)));

    /// <summary>위·아래 막대에 가려지지 않은 높이(원격 화면 좌표).</summary>
    private static (double Top, double Bottom) BetweenBars()
    {
        double Edge(string label, bool bottom)
        {
            var bar = ButtonIn(_page, label).FindAncestorOfType<Border>()!;
            return bar.TranslatePoint(new Point(0, bottom ? bar.Bounds.Height : 0), Surface)!.Value.Y;
        }

        return (Edge(L.T("Console_Back"), true), Edge("Ctrl+Alt+Del", false));
    }

    private static void SetMode(TouchInputMode mode)
    {
        if (Surface.Gestures.Mode != mode) Click(ButtonIn(_page, L.T(mode == TouchInputMode.Mouse ? "Console_ModeTouch" : "Console_ModeMouse")));
    }

    /// <summary>마우스 모드 — 커서 자리에서 바로 누른다.</summary>
    private static async Task MouseModeButtonsAsync()
    {
        SetMode(TouchInputMode.Mouse);
        var hold = Toggle("Rem_Hold");
        ServerLog("RFB");
        Click(hold);
        var start = Pointers();
        Swipe(At(-60, -40), new Vector(60, 20));
        Swipe(At(-60, -40), new Vector(60, 20)); // 손을 뗐다가 이어서
        var drag = Pointers();
        Shot("remote-hold");
        _c.Check("마우스 모드 [끌기 고정]", "누르는 즉시 커서 자리에서 왼쪽 단추, 손을 떼고 다시 밀어도 이어진다", $"{start} → {drag} · {NoteText}",
            Masks(start) == "1" && Masks(drag) == "1" && drag != "" && hold.IsChecked is null && NoteText == L.T("Rem_HoldStarted"));
        Tap(At(40, 40));
        var end = Pointers();
        _c.Check("탭하면 놓기", "커서 자리에서 놓고 단추 표시도 꺼진다", $"{end} · 단추 {hold.IsChecked}",
            Masks(end) == "0" && end.Split('@')[1] == drag.Split('@')[^1] && hold.IsChecked == false);

        Click(Toggle("Rem_RightClick"));
        var right = Pointers();
        Click(Toggle("Rem_MiddleClick"));
        var middle = Pointers();
        _c.Check("마우스 모드 [오른쪽 클릭]·[가운데 클릭]", "커서 자리에서 바로 클릭", $"{right} / {middle}", Masks(right) == "0 4 0" && Masks(middle) == "0 2 0");

        Click(hold);
        await ReconnectAsync();
        Pointers();
        Swipe(At(-60, -40), new Vector(60, 20));
        end = Pointers();
        _c.Check("누른 채 끊겼다가 다시 연결", "새 연결에서는 누르고 있지 않다", $"{end} · 단추 {hold.IsChecked}", Masks(end) == "0" && hold.IsChecked == false);

        Click(hold);
        Pointers();
        SetMode(TouchInputMode.Touch);
        end = Pointers();
        _c.Check("누른 채 방식을 바꿈", "놓는다", $"{end} · 단추 {hold.IsChecked}", Masks(end) == "0" && hold.IsChecked == false);
    }

    /// <summary>터치 모드 — 다음에 누르는 자리에서.</summary>
    private static void TouchModeButtons()
    {
        SetMode(TouchInputMode.Touch);
        var hold = Toggle("Rem_Hold");
        ServerLog("RFB");
        Click(hold);
        var armed = Pointers();
        Shot("remote-hold-next");
        _c.Check("터치 모드 [끌기 고정]", "아직 누르지 않고, 다음에 누를 자리를 기다린다", $"'{armed}' · 단추 {hold.IsChecked} · {NoteText}",
            armed == "" && hold.IsChecked == true && NoteText == L.T("Rem_HoldNext"));
        Tap(At(-80, -40));
        var start = Pointers();
        Tap(At(80, 40));
        var end = Pointers();
        _c.Check("시작을 탭 → 끝을 탭", "시작에서 누르고 끝까지 끌어 놓는다", $"{start} → {end} · 단추 {hold.IsChecked}",
            Masks(start) == "0 1" && Masks(end) == "1 0" && start.Split('@')[^1] != end.Split('@')[^1] && hold.IsChecked == false);

        Click(hold);
        Swipe(At(-80, -40), new Vector(60, 30));
        Swipe(At(0, 20), new Vector(60, 30));
        var drag = Pointers();
        Click(hold);
        end = Pointers();
        _c.Check("끌기를 이어서 → 단추로 놓기", "손을 떼도 이어지고, 놓을 때 마지막 자리 그대로", $"{drag} → {end}",
            Masks(drag) == "0 1" && Masks(end) == "0" && drag.Split('@')[^1] == end.Split('@')[^1]);

        var right = Toggle("Rem_RightClick");
        Click(right);
        Tap(At(30, 30));
        var click = Pointers();
        _c.Check("터치 모드 [오른쪽 클릭]", "다음에 탭한 자리를 오른쪽 클릭, 한 번만", $"{click} · 단추 {right.IsChecked}", Masks(click) == "0 4 0" && right.IsChecked == false);
        Click(right);
        Click(right);
        _c.Check("다시 누르면 거두기", "단추만 꺼진다", $"'{Pointers()}' · 단추 {right.IsChecked}", right.IsChecked == false && Surface.Gestures.NextButton == 0);

        // 막대를 쓰지 않는 손짓은 그대로
        _c.Pump(500);
        ServerLog("RFB");
        Tap(At(-40, 0));
        Swipe(At(-40, 0), new Vector(80, 30));
        _c.Pump(500);
        var tapDrag = Pointers();
        _c.Check("탭하고 바로 끌기", "왼쪽 단추로 끌고 손을 떼면 놓는다", tapDrag, Masks(tapDrag) == "0 1 0");
    }

    /// <summary>두·세 손가락 — 끌기를 고정하거나 단추를 골라 두었어도 그대로 두고 스크롤·확대·이동을 한다.</summary>
    private static void MultiTouch()
    {
        var hold = Toggle("Rem_Hold");
        var vp = Surface.Viewport;
        foreach (var mode in new[] { TouchInputMode.Mouse, TouchInputMode.Touch })
        {
            SetMode(mode);
            var name = mode == TouchInputMode.Mouse ? "마우스 모드" : "터치 모드";
            ServerLog("RFB");
            Fingers((At(-40, 0), default), (At(40, 0), default));
            var two = Pointers();
            Fingers((At(-60, 0), default), (At(0, 0), default), (At(60, 0), default));
            var three = Pointers();
            _c.Check($"{name} 두 손가락 탭 · 세 손가락 탭", "오른쪽 클릭 · 가운데 클릭", $"{two} / {three}", Masks(two) == "0 4 0" && Masks(three) == "0 2 0");

            Click(hold);
            Swipe(At(-60, -40), new Vector(60, 20));
            Pointers();
            Pan(new Vector(0, -80)); // 스크롤
            Pinch(60);
            Pan(new Vector(-60, 0)); // 확대한 화면 옮기기
            var held = Pointers();
            var zoom = vp.Zoom;
            Tap(At(30, 20));
            var end = Pointers();
            _c.Check($"{name} 끌기를 고정한 채 두 손가락으로 스크롤·확대·이동", "누른 채 이어지고, 탭하면 놓는다", $"{held} → {end} · 배율 {zoom:F1} · 단추 {hold.IsChecked}",
                Masks(held).Contains("17") && !Masks(held).Split(' ').Contains("0") && zoom > 1.5 && Masks(end).EndsWith('0') && hold.IsChecked == false);
            vp.SetMode(ViewMode.Fit);
        }

        var right = Toggle("Rem_RightClick");
        Click(right);
        Pinch(60);
        Pointers();
        Tap(At(10, 10));
        var click = Pointers();
        _c.Check("[오른쪽 클릭]을 고르고 벌려서 확대", "고른 것이 남아, 탭한 자리를 오른쪽 클릭", $"{click} · 배율 {vp.Zoom:F1}", Masks(click) == "0 4 0" && right.IsChecked == false);
        vp.SetMode(ViewMode.Fit);

        SetMode(TouchInputMode.Mouse);
        Surface.Gestures.ResetCursor(new Point(20, 20));
        Pinch(100);
        var cursor = vp.ToView(Surface.Gestures.Cursor);
        var (top, bottom) = BetweenBars();
        _c.Check("마우스 모드에서 벌려서 확대", "화면 밖으로 밀려난 커서를 보이는 곳으로", $"커서 {cursor} · 폭 {vp.View.Width:F0} · 막대 사이 {top:F0}~{bottom:F0}",
            cursor.X >= 0 && cursor.X <= vp.View.Width && cursor.Y >= top && cursor.Y <= bottom);
        vp.SetMode(ViewMode.Fit);
    }

    /// <summary>화면 키보드를 연 채 — 막대와 키보드 사이로 원격 화면이 보인다.</summary>
    /// <summary>화면 키보드의 한글 — 조합하는 동안은 화면 아래에만 보이고, 다 된 글자가 두벌식 키로 간다.</summary>
    private static void TypeWithSoftKeyboard()
    {
        Click(_page.GetVisualDescendants().OfType<Button>().First(b => ToolTip.GetTip(b) as string == L.T("Console_Keyboard")));
        var keyboard = new AndroidKeyboard(_c, _page.GetVisualDescendants().OfType<TextBox>().First());
        Clear();
        keyboard.Compose("ㅎ", "하", "한");
        Shot("remote-composing");
        var (during, shown) = (Ask().Typed, Shows(_c, "한"));
        keyboard.Commit("한");
        keyboard.Compose("ㄱ", "그", "글");
        keyboard.Key(Key.Enter);
        var typed = Typed().Typed;
        _c.Check("화면 키보드로 한글 치기", "조합하는 동안은 보이기만, 다 되면 두벌식 키로 한 번씩, Enter 는 마지막 글자 뒤에", $"조합 중 '{during}'·보임 {shown} → '{typed.ReplaceLineEndings("⏎")}'",
            during == "" && shown && typed == "gksrmf\n" && !Shows(_c, "글"));

        Clear();
        keyboard.Commit("ab");
        keyboard.Delete();
        keyboard.Delete();
        ServerLog("RFB");
        Click(Toggle("Ctrl"));
        keyboard.Compose("ㅊ");
        var keys = Keys();
        _c.Check("한글 자판인 채로 고정 Ctrl + ㅊ", "Ctrl+C", keys, keys == "↓0x1d ↓0x2e ↑0x2e ↑0x1d" && !Shows(_c, "ㅊ"));
    }

    private static void KeyboardOverScreen()
    {
        var shell = _window.GetVisualDescendants().OfType<AppShell>().Single();
        var vp = Surface.Viewport;
        var field = new Point(vp.Remote.Width / 2, vp.Remote.Height - 40); // 게스트 아래쪽의 입력 칸
        SetMode(TouchInputMode.Touch);
        foreach (var zoomed in new[] { false, true })
        {
            if (zoomed) Pinch(45);
            vp.EnsureVisible(field);
            _page.SetMenuOpen(false);
            _c.Pump(200);
            Tap(Surface.TranslatePoint(vp.ToView(field), _window)!.Value);
            _page.SetMenuOpen(true);
            _c.Pump(200);
            Click(_page.GetVisualDescendants().OfType<Button>().First(b => ToolTip.GetTip(b) as string == L.T("Console_Keyboard")));
            shell.ApplyKeyboardInset(_window.Height * 0.4);
            _c.Pump(300);
            Shot(zoomed ? "remote-keyboard-zoomed" : "remote-keyboard");
            var (top, bottom) = BetweenBars();
            var (first, last, at) = (vp.ToView(default).Y, vp.ToView(new Point(0, vp.Remote.Height)).Y, vp.ToView(field).Y);
            _c.Check(zoomed ? "확대한 채 아래쪽 칸을 누르고 키보드를 엶" : "아래쪽 칸을 누르고 키보드를 엶", "누른 칸이 막대 사이에 보인다. 화면이 다 들어가면 모두",
                $"막대 사이 {top:F0}~{bottom:F0} · 원격 {first:F0}~{last:F0} · 누른 칸 {at:F0}",
                at > top && at < bottom && (last - first > bottom - top || first >= top && last <= bottom));
            if (zoomed)
            {
                for (var i = 0; i < 6; i++) Pan(new Vector(0, -150));
                last = vp.ToView(new Point(0, vp.Remote.Height)).Y;
                _c.Check("키보드를 연 채 두 손가락으로 끝까지 밀기", "게스트의 맨 아래가 막대 위까지 올라온다", $"막대 위 {bottom:F0} · 원격 끝 {last:F0}", last <= bottom + 1);
            }

            shell.ApplyKeyboardInset(0);
            _c.Pump(200);
        }

        vp.SetMode(ViewMode.Fit);
    }

    /// <summary>떠 있는 단추를 오른쪽 아래에 두고 쓴다.</summary>
    private static async Task BubbleAsync()
    {
        var shell = _window.GetVisualDescendants().OfType<AppShell>().Single();
        var bubble = _page.GetVisualDescendants().OfType<FloatingBubble>().Single();
        Point Center() => bubble.TranslatePoint(new Point(FloatingBubble.Size / 2, FloatingBubble.Size / 2), _window)!.Value;

        Swipe(Center(), new Vector(0, _window.Height));
        var low = Center();
        shell.ApplyKeyboardInset(300);
        _c.Pump(200);
        var above = Center();
        shell.ApplyKeyboardInset(0);
        _c.Pump(200);
        _c.Check("떠 있는 단추를 아래에 두고 키보드를 열었다 닫음", "키보드 위로 비켰다가 두었던 자리로", $"{low} → {above} → {Center()}", above.Y < low.Y - 100 && Center() == low);

        Swipe(Center(), new Vector(0, _window.Height));
        await Clipboard.SetTextAsync(string.Concat(Enumerable.Repeat(Script, 3)));
        Pick("Console_TypeClipboard");
        Answer("Console_TypeClipboard");
        Click(bubble); // 메뉴를 닫는다
        Shot("remote-typing-bubble");
        Click(ButtonIn(Note!, L.T("Con_StopRetry")));
        _c.Check("떠 있는 단추가 아래에 있을 때 [그만]", "덮이지 않고 눌려 멈춘다", $"넣는 중 {_page.IsTyping} · 메뉴 {_page.IsMenuOpen}", !_page.IsTyping && !_page.IsMenuOpen);
    }

    private static async Task TouchClipboardAsync()
    {
        Clear();
        await Clipboard.SetTextAsync(Script);
        OpenMenu("Con_Clipboard");
        Shot("remote-menu");
        CloseMenu("Con_Clipboard");
        Pick("Console_PasteToGuest");
        Shot("remote-off");
        Answer("Console_TypeClipboard");
        _c.Pump(1000);
        Shot("remote-typing");
        var guest = Typed();
        _c.Check("이어지지 않은 게스트에 붙여넣기 → [키 입력으로 넣기]", "여러 줄이 빠짐없이", $"빠진 키 {guest.Dropped} · {guest.Typed.Length}/{Script.Length}자",
            guest.Typed == Script && guest is { Dropped: 0, Held: "" });

        // 키보드 앱의 붙여넣기 — 한꺼번에 들어온 긴 글, 다 들어가기 전에 이어서 친 키와 글
        Clear();
        var input = _page.GetVisualDescendants().OfType<TextBox>().First();
        input.Text = Script[..60];
        _c.Pump(50);
        _page.Tap(KeySyms.Return);
        input.Text = Script[60..];
        _c.Pump(50);
        input.Text = "z";
        guest = Typed();
        _c.Check("화면 키보드로 한꺼번에 들어온 글", "이어서 친 것까지 차례대로 빠짐없이", $"빠진 키 {guest.Dropped} · {guest.Typed.Length}자",
            guest.Typed == Script[..60] + "\n" + Script[60..] + "z" && guest is { Dropped: 0, Held: "" });

        FakeConfig(_c, 100, "vga=qxl,clipboard=vnc");
        await ReconnectAsync();
        Clear();
        await Clipboard.SetTextAsync("이어짐");
        Pick("Console_PasteToGuest");
        Shot("remote-pasted");
        ServerLog("RFB");
        ClickNote("Rem_PressPaste");
        var keys = Keys();
        guest = Ask();
        _c.Check("이어진 게스트에 붙여넣기", "보내고, [Ctrl+V 누르기]로 바로 붙일 수 있다", $"{guest.Got} · {keys}", guest.Got == "이어짐" && keys == "↓0x1d ↓0x2f ↑0x2f ↑0x1d");

        CopyInGuest("게스트의 글");
        Shot("remote-guest-copied");
        var before = DeviceText();
        var note = NoteText;
        ClickNote("Rem_CopyHere");
        _c.Check("게스트에서 복사", "저절로 바꾸지 않고, 누르면 가져온다", $"{before} → {DeviceText()} · {note}", before == "이어짐" && DeviceText() == "게스트의 글");
    }

    private static async Task TouchUploadAsync()
    {
        await Clipboard.SetBitmapAsync(Picture());
        Pick("Console_PasteToGuest");
        Until(() => AppServices.Dialogs.Sheet is not null);
        _c.Pump(400);
        Shot("remote-upload");
        Answer("Transfer_Send");
        Until(() => Note is not null);
        _c.Pump(300);
        Shot("remote-uploaded");
        var note = NoteText;
        Clear();
        ClickNote("GuestFiles_CopyPath");
        _c.Pump(300);
        var guest = Ask();
        _c.Check("그림을 붙여넣기", "올리고 경로를 알린다. [경로 복사]는 이어진 게스트의 클립보드에도", $"{note} · 기기 {DeviceText()} · 게스트 {guest.Got}",
            note.Contains("/tmp/paste-") && DeviceText().StartsWith("/tmp/paste-") && guest.Got == DeviceText());

        CopyInGuest("올린 뒤에 복사한 글");
        var covered = NoteText;
        ClickNote("Rem_CopyHere");
        var back = NoteText;
        ClickNote("Common_Close");
        _c.Check("올린 경로 위에 뜬 다른 알림", "닫히면 경로가 다시 보이고, [닫기]를 눌러야 사라진다", $"{covered} → {back} → {NoteText}",
            covered.Contains(L.T("Rem_GuestCopied")) && back == note && Note is null);
    }
}
