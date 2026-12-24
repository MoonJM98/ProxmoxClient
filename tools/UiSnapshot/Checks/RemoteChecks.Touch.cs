using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.VisualTree;
using ProxmoxClient.Core.Vnc;
using ProxmoxClient.UI.Localization;
using ProxmoxClient.UI.Services;
using ProxmoxClient.UI.ViewModels;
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
        await TouchClipboardAsync();
        await TouchUploadAsync();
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

    private static void Swipe(Point from, Vector by)
    {
        var touch = _window.TouchBegin(from, RawInputModifiers.None);
        for (var i = 1; i <= 8; i++)
        {
            _window.TouchMove(touch, from + by * i / 8, RawInputModifiers.None);
            _c.Pump(16);
        }

        _window.TouchEnd(touch, from + by, RawInputModifiers.None);
        _c.Pump(100);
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
    }
}
