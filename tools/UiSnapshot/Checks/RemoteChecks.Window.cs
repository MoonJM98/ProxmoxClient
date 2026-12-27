using System.ComponentModel;
using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.VisualTree;
using ProxmoxClient.Core.Vnc;
using ProxmoxClient.UI.Localization;
using ProxmoxClient.UI.Platform;
using ProxmoxClient.UI.Services;
using ProxmoxClient.UI.Views;
using ProxmoxClient.UI.Views.Console;
using ProxmoxClient.UI.Views.Settings;
using ProxmoxClient.UI.Views.SpiceSetup;
using static UiSnapshot.Checks.Screen;

namespace UiSnapshot.Checks;

public static partial class RemoteChecks
{
    /// <summary>글자·기호·대문자·빈칸이 섞인 여러 줄 — 옛 방식(한꺼번에)으로는 키가 빠지는 길이.</summary>
    private const string Script = "#!/bin/sh\nset -eu\nfor i in 1 2 3; do\n\techo \"Hi $i\" >> ~/log.txt && test -f /etc/hosts\ndone\n[ \"$?\" = 0 ] || exit 1\n";

    private static async Task WindowAsync()
    {
        ConsoleWindows.IsEnabled = true;
        ConsoleWindows.FollowMain(_c.Window); // 앱에서는 App 이 건다
        await SpiceInstallAsync();
        await OpenAsync(100);
        await NotLinkedAsync();
        await TypingAsync();
        LockKeys();
        await FilesAsync();
        await MouseAsync();
        await SyncAsync();
        await UnknownAsync();
        await RdpAsync();
    }

    private static async Task OpenAsync(int vmid, ConsoleProtocol protocol = ConsoleProtocol.Vnc)
    {
        await _c.Wait(ConsoleLauncher.OpenAsync(_c.Session, Screen.Guest(_c, vmid), protocol));
        _window = ConsoleWindows.All[^1];
        Until(() => _window.GetVisualDescendants().OfType<ConsolePage>().Any());
        _page = _window.GetVisualDescendants().OfType<ConsolePage>().Single();
        _c.WaitFor(() => Vm.IsConnected, 30000);
        _c.Pump(500);
    }

    /// <summary>SPICE 프로그램 설치 — 설치 파일을 열지 못하면 까닭이 남는다(먼저 보낸 진행 글이 덮지 않는다).</summary>
    private static async Task SpiceInstallAsync()
    {
        var home = _c.Nav.CurrentPage;
        await _c.Wait(AppServices.Navigator.PushViewAsync("SPICE", new SpiceSetupPage(new BlockedInstaller())));
        Screen.Click(_c, "VirtViewerSetupWindow_06");
        _c.Pump(500);
        _c.Shot("remote-spice-install");
        var line = TextBlocks(_c).FirstOrDefault(t => t.Text is "설치 파일 실행 중" || t.Text?.Contains("막힘") == true)?.Text;
        _c.Check("SPICE 프로그램을 설치하지 못함", "까닭이 남음", line ?? "", line == L.T("VirtViewerSetupWindow_M09", "막힘"));
        await HomeAsync(_c, home);
    }

    private sealed class BlockedInstaller : ISpiceLauncher, ISpiceViewerInstaller
    {
        public SpiceSetupGuide Guide => SpiceLaunchers.Current.Guide;
        public ISpiceViewerInstaller Installer => this;
        public SpiceViewerStatus Probe() => new(false, null);

        public Task<SpiceOpenResult> OpenAsync(string vvContent, string title, Action<string> report) => throw new NotSupportedException();

        public async Task<int> InstallAsync(Action<string> state, Action<long, long> progress, CancellationToken ct)
        {
            await Task.Delay(50, ct);
            state("설치 파일 실행 중");
            throw new Win32Exception("막힘");
        }
    }

    /// <summary>게스트 클립보드가 이어져 있지 않다 — 보냈다고 하지 않고, 까닭과 다른 길을 알린다.</summary>
    private static async Task NotLinkedAsync()
    {
        const string ctrlV = "↓0x1d ↓0x2f ↑0x2f ↑0x1d";
        Clear();
        await Clipboard.SetTextAsync("echo Hi!");
        var keys = PressPaste();
        Shot("remote-hint");
        _c.Check("이어지지 않은 게스트에서 Ctrl+V", "키는 그대로 게스트로, 띠로 다른 길을 알린다", $"{keys} · {NoteText}",
            keys == ctrlV && NoteText.Contains(L.T("Rem_PasteNotLinked")));
        ClickNote("Common_Close");

        await Clipboard.SetBitmapAsync(Picture());
        keys = PressPaste();
        Shot("remote-hint-picture");
        var hint = NoteText;
        ClickNote("Rem_UploadCopied");
        _c.WaitFor(() => DialogLayer.IsOpenIn(_window));
        _c.Check("그림을 복사해 두고 Ctrl+V", "키는 그대로, 올려서 보내라고 알리고 바로 올릴 수 있다", $"{keys} · {hint} · 올리기 창 {DialogLayer.IsOpenIn(_window)}",
            keys == ctrlV && hint.Contains(L.T("Rem_PasteFiles")) && DialogLayer.IsOpenIn(_window));
        Answer("Common_Cancel");
        await Clipboard.SetTextAsync("echo Hi!");

        Pick("Console_PasteToGuest", "remote-menu-off");
        Until(() => DialogLayer.IsOpenIn(_window));
        Shot("remote-off");
        var dialog = DialogText();
        _c.Check("이어지지 않은 게스트에 붙여넣기", "까닭과 [클립보드 켜기] · [키 입력으로 넣기]", dialog,
            dialog.Contains(L.T("Console_ClipNeedsVnc")) && dialog.Contains(L.T("Rem_ClipShare")) && dialog.Contains(L.T("Console_TypeClipboard")));
        Answer("Console_TypeClipboard");
        var guest = Typed();
        _c.Check("키 입력으로 넣기", "echo Hi!", guest.Typed, guest is { Typed: "echo Hi!", Got: "", Dropped: 0, Held: "" });
        Pick("Console_PasteToGuest");
        guest = Typed();
        _c.Check("한 번 고른 뒤 붙여넣기", "다시 묻지 않고 넣는다", $"{guest.Typed} · 묻는 창 {DialogText()}", guest.Typed == "echo Hi!echo Hi!");

        Pick("Console_CopyFromGuest");
        dialog = DialogText();
        _c.Check("이어지지 않은 게스트에서 복사", "켤지 묻는다", dialog, dialog.Contains(L.T("Rem_ClipShareText")));
        Answer("Common_Cancel");
        ClearRequests(_c);
        Pick("Rem_ClipNotLinked");
        Shot("remote-share");
        Answer("Rem_ClipShare");
        Until(() => Note is not null);
        Shot("remote-share-set");
        var sent = string.Join(" / ", Requests(_c).Where(r => r["method"] == "PUT").Select(Text));
        _c.Check("메뉴의 [이어져 있지 않음] → [클립보드 켜기]", "디스플레이의 나머지는 그대로 두고 클립보드만 바꾼 뒤, 재부팅을 권한다", $"{sent} · {NoteText}",
            sent.Contains("/qemu/100/config") && sent.Contains("vga=qxl,clipboard=vnc") && sent.Contains("digest=") && !sent.Contains(" / ") &&
            NoteText.Contains(L.T("Rem_ClipShareSet")) && NoteText.Contains(L.T("GuestPower_Reboot")));
        ClickNote("GuestPower_Reboot");
        dialog = DialogText();
        _c.Check("[재부팅]", "무엇이 적용되는지 보이고 묻는다", dialog, dialog.Contains(L.T("Hw_Display")));
        Answer("Common_Cancel");

        Pick("Rem_ClipNotLinked");
        dialog = DialogText();
        _c.Check("바꿨지만 아직 적용되지 않음", "껐다 켜야 한다고 알린다", dialog, dialog.Contains(L.T("Rem_ClipNeedsRestart")));
        Answer("Common_Ok");
    }

    private static async Task TypingAsync()
    {
        void TypeScript()
        {
            Clear();
            Pick("Console_TypeClipboard");
            Answer("Console_TypeClipboard");
        }

        Clear();
        await Clipboard.SetTextAsync(Script);
        ServerLog("RFB");
        Pick("Console_TypeClipboard");
        Shot("remote-lines");
        var dialog = DialogText();
        _c.Check("여러 줄을 키 입력으로 넣기", "줄마다 Enter 를 누르고 탭은 자동 완성이 된다고 알리고 묻는다", dialog,
            dialog.Contains(L.T("Rem_TypeLines", Script.Count(c => c == '\n'))) && dialog.Contains(L.T("Rem_TypeTabs")));
        Answer("Console_TypeClipboard");
        _c.WaitFor(() => Note is not null, 1000);
        _c.Pump(1200);
        Shot("remote-typing");
        var note = NoteText;
        _window.KeyPress(Key.Q, RawInputModifiers.None, PhysicalKey.Q, "q"); // 넣는 동안 친 키
        _window.KeyRelease(Key.Q, RawInputModifiers.None, PhysicalKey.Q, "q");
        var guest = Typed();
        _c.Check("넣는 동안", "진행과 [그만], Esc 로도 멈춘다는 안내", note,
            note.Contains($" {Script.Length}") && note.Contains(L.T("Con_StopRetry")) && note.Contains("Esc"));
        _c.Check($"여러 줄 {Script.Length}자", "빠짐없이 그대로, 그동안 친 q 는 섞이지 않고 뒤에, 눌린 채 남는 키 없음, 띠는 닫힘",
            $"빠진 키 {guest.Dropped} · 눌린 키 '{guest.Held}' · {guest.Typed.Length}자 · 끝 {guest.Typed[^3..]} · 띠 {NoteText}",
            guest.Typed == Script + "q" && guest is { Dropped: 0, Held: "" } && Note is null);

        TypeScript();
        _c.Pump(800);
        ClickNote("Con_StopRetry");
        guest = Typed();
        _c.Check("[그만]", "넣던 데서 멈추고 몇 자까지 넣었는지 알림", $"{guest.Typed.Length}자 · 눌린 키 '{guest.Held}' · {Toast}",
            guest.Typed.Length is > 5 and < 80 && Script.StartsWith(guest.Typed) && guest.Held == "" && Toast == L.T("Rem_TypeStopped", guest.Typed.Length, Script.Length));

        TypeScript();
        _c.Pump(800);
        _window.KeyPress(Key.Q, RawInputModifiers.None, PhysicalKey.Q, "q"); // 누른 채로 그만둔다
        _window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
        _window.KeyRelease(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
        _window.KeyRelease(Key.Q, RawInputModifiers.None, PhysicalKey.Q, "q");
        guest = Typed();
        _c.Check("Esc", "그만둔다(게스트에 Esc 를 누르지 않는다)", $"{guest.Typed.Length}자 · 눌린 키 '{guest.Held}'",
            guest.Typed.Length is > 5 and < 80 && Script.StartsWith(guest.Typed) && guest.Held == "" && !Keys().Contains("↓0x1 "));

        TypeScript();
        _c.Pump(800);
        _c.Fake("console_drop=1");
        Until(() => !_page.IsTyping);
        guest = Ask();
        _c.Check("넣다가 끊김", "멈추고 알린다", $"{guest.Typed.Length}자 · {Toast}", guest.Typed.Length < 80 && Toast.Contains($"{Script.Length}"));
        _c.Fake("console_drop=0");
        Until(() => Vm.IsConnected);
        _c.Pump(500);

        // 1초가 안 걸리는 글은 띠 없이 들어간다 — 그동안 누른 Esc 는 게스트의 것이다(vim)
        const string command = "iset number relativenumber hlsearch";
        Clear();
        await Clipboard.SetTextAsync(command);
        ServerLog("RFB");
        Click(OpenMenu("Con_Clipboard").First(i => i.Header as string == L.T("Console_TypeClipboard")));
        _window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
        _window.KeyRelease(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
        guest = Typed();
        var keys = Keys();
        _c.Check("짧은 글을 넣는 중에 누른 Esc", "글이 잘리지 않고, Esc 는 그 뒤에 게스트로", $"{guest.Typed} · 마지막 키 {keys[^11..]}",
            guest.Typed == command && keys.EndsWith("↓0x1 ↑0x1"));

        // 물어야 할 것은 창 하나에서 한 번에
        Clear();
        await Clipboard.SetTextAsync(string.Concat(Enumerable.Repeat("0123456789", 401)) + "é");
        Pick("Console_TypeClipboard");
        Shot("remote-long");
        dialog = DialogText();
        _c.Check("4,010자", "글자 수와 걸리는 시간, 빼고 넣을 글자를 알리고 묻는다", dialog,
            dialog.Contains("4,010") && dialog.Contains(L.T("Rem_TypeSkips", "é")));
        Answer("Common_Cancel");
        guest = Typed();
        _c.Check("묻는 창에서 취소", "아무것도 넣지 않는다", $"{guest.Typed.Length}자", guest.Typed.Length == 0);

        await Clipboard.SetTextAsync("ls 한글.txt");
        Pick("Console_TypeClipboard");
        Shot("remote-hangul");
        dialog = DialogText();
        Answer("Console_TypeClipboard");
        guest = Typed();
        _c.Check("한글", "두벌식 키와 한/영 전환을 알리고, 한글 자리만 한/영 사이에", $"{guest.Typed} · {dialog}",
            guest.Typed == "ls [한/영]gksrmf.[한/영]txt" && dialog.Contains(L.T("Rem_TypeHangul")));
        Clear();
        Pick("Console_TypeClipboard");
        dialog = DialogText();
        guest = Typed();
        _c.Check("한글 다시", "한 번 알렸으면 바로 넣는다", $"{guest.Typed} · {dialog}", guest.Typed == "ls [한/영]gksrmf.[한/영]txt" && dialog == "(없음)");

        Clear();
        await Clipboard.SetTextAsync(string.Concat(Enumerable.Repeat("가나다라 ", 30)));
        Pick("Console_TypeClipboard");
        _c.Pump(800);
        ClickNote("Con_StopRetry");
        guest = Typed();
        _c.Check("한글을 넣다가 [그만]", "게스트 입력기를 영문으로 되돌린다", guest.Typed, guest.Typed.Split("[한/영]").Length == 3 && guest.Typed.EndsWith("[한/영]"));

        await Clipboard.SetTextAsync("漢字");
        Pick("Console_TypeClipboard");
        dialog = DialogText();
        _c.Check("칠 수 없는 글자뿐", "넣지 못한다고 알린다", dialog, dialog.Contains(L.T("Rem_TypeNothing", "漢 字")));
        Answer("Common_Ok");
    }

    /// <summary>게스트의 CapsLock·NumLock 이 PC 와 다르다 — 다른 창에서 바꾸고 왔거나 게스트가 바꿨다.</summary>
    private static void LockKeys()
    {
        void Press(Key key, PhysicalKey at, string? symbol, RawInputModifiers held = RawInputModifiers.None)
        {
            var (modifier, side) = held == RawInputModifiers.Shift ? (Key.LeftShift, PhysicalKey.ShiftLeft) : (Key.LeftCtrl, PhysicalKey.ControlLeft);
            if (held != RawInputModifiers.None) _window.KeyPress(modifier, held, side, null);
            _window.KeyPress(key, held, at, symbol);
            _window.KeyRelease(key, held, at, symbol);
            if (held != RawInputModifiers.None) _window.KeyRelease(modifier, RawInputModifiers.None, side, null);
        }

        string With(string leds, Action press)
        {
            Ask($"&clear=1&leds={leds}");
            _c.Pump(100);
            ServerLog("RFB");
            press();
            _c.Pump(100);
            return $"{Ask().Typed} · 누른 CapsLock {Keys().Split("↓0x3a").Length - 1}번";
        }

        const string capsLock = "4", numLock = "2";
        var typed = With(capsLock, () =>
        {
            Press(Key.R, PhysicalKey.R, "r");
            Press(Key.O, PhysicalKey.O, "O", RawInputModifiers.Shift);
            _c.Pump(100); // 여기까지는 게스트의 답이 오기 전에 친 것이다
            Press(Key.NumPad1, PhysicalKey.NumPad1, "1");
        });
        _c.Check("게스트만 CapsLock 이 켜지고 NumLock 이 꺼짐", "게스트의 것을 먼저 눌러 맞춘다", typed, typed == "rO1 · 누른 CapsLock 1번");
        typed = With(numLock, () =>
        {
            Press(Key.CapsLock, PhysicalKey.CapsLock, null);
            Press(Key.A, PhysicalKey.A, "A");
            _c.Pump(100);
            Press(Key.B, PhysicalKey.B, "b", RawInputModifiers.Shift);
            Press(Key.C, PhysicalKey.C, "c", RawInputModifiers.Control);
            Press(Key.NumPad7, PhysicalKey.NumPad7, "7");
        });
        _c.Check("PC 에서 CapsLock 을 누름", "누른 것만 가고, 같을 때는 건드리지 않는다", typed, typed == "Ab7 · 누른 CapsLock 1번");
        typed = With(numLock, () => Press(Key.End, PhysicalKey.NumPad1, null));
        _c.Check("PC 의 NumLock 만 꺼짐", "키패드가 PC 처럼 End 로", typed, typed.StartsWith("[End]"));
        Ask("&leds=0");
        _c.Pump(200);
    }

    private static async Task FilesAsync()
    {
        Clear();
        ClearRequests(_c);
        Drop(await DraggedAsync(_c, "사진/"));
        _c.Check("폴더를 끌어다 놓기", "올릴 수 없다고 알린다", $"{Toast} · 묻는 창 {DialogText()}", Toast == L.T("Transfer_NoFolders"));

        // 다른 창을 쓰다가 놓는다. 맥에서 온 파일은 이름의 한글이 자모로 풀려 있다
        Switch(_window, _c.Window);
        var answer = Drop(await DraggedAsync(_c, "보고서 1.txt".Normalize(NormalizationForm.FormD)), "remote-drop");
        _c.WaitFor(() => AppServices.Dialogs.IsSheetOpen);
        _c.Check("다른 창을 쓰다가 파일을 놓기", "놓은 창에서 묻고, 원본에는 복사했다고만 알린다", $"이 창 {DialogLayer.IsOpenIn(_window)} · 주 창 {DialogLayer.IsOpenIn(_c.Window)} · {answer}",
            DialogLayer.IsOpenIn(_window) && answer == DragDropEffects.Copy);
        Switch(_c.Window, _window);
        Shot("remote-upload");
        var sheet = DialogText();
        _c.Check("파일을 끌어다 놓기", "어디에 올릴지 묻고, 콘솔에 맞는 안내를 보인다", sheet,
            sheet.Contains(L.T("Rem_UploadHint")) && !sheet.Contains(L.T("Transfer_Hint")));
        Answer("Transfer_Send");
        Until(() => Note is not null);
        _c.Pump(300);
        Shot("remote-uploaded");
        var path = "'/tmp/보고서 1.txt'";
        var sent = Requests(_c).Any(r => Text(r).Contains(Convert.ToBase64String("내용"u8)));
        var note = NoteText;
        _c.Check("올린 뒤", "게스트의 경로(한글은 합친 글자)와 [경로 복사]·[경로 입력]", $"{note} · 보냄 {sent}",
            sent && note.Contains("/tmp/보고서 1.txt") && note.Contains(L.T("GuestFiles_CopyPath")) && note.Contains(L.T("Rem_TypePath")));
        ClickNote("GuestFiles_CopyPath");
        _c.Check("[경로 복사]", $"{path}, 띠는 남는다", $"{DeviceText()} · {NoteText}", DeviceText() == path && NoteText.Contains(L.T("Rem_TypePath")));

        await Clipboard.SetTextAsync(new string('x', 60));
        Pick("Console_TypeClipboard");
        var covered = NoteText;
        Typed();
        _c.Check("경로가 떠 있을 때 긴 글 넣기", "진행이 잠시 덮고, 끝나면 경로가 다시 보인다", $"{covered} → {NoteText}",
            covered.Contains(" 60") && NoteText.Contains(L.T("Rem_TypePath")));

        _c.Fake("console_drop=2");
        Until(() => !Vm.IsConnected);
        ClickNote("Rem_TypePath");
        note = NoteText;
        _c.Fake("console_drop=0");
        Until(() => Vm.IsConnected);
        _c.Pump(500);
        Clear();
        ClickNote("Rem_TypePath");
        var guest = Typed();
        _c.Check("[경로 입력]", "끊긴 동안 누르면 띠가 남고, 다시 연결한 뒤 누르면 넣고 닫힌다", $"{note} → {guest.Typed} · 띠 {NoteText}",
            note.Contains(L.T("Rem_TypePath")) && guest.Typed == "'/tmp/[한/영]qhrhtj 1.[한/영]txt'" && Note is null);

        Clear();
        await Clipboard.SetBitmapAsync(Picture());
        Pick("Rem_UploadCopied");
        Answer("Transfer_Send");
        Until(() => Note is not null);
        _c.Pump(200);
        ClickNote("Rem_TypePath");
        guest = Typed();
        _c.Check("클립보드의 그림 올리기 → [경로 입력]", "/tmp/paste-….png 를 키로", guest.Typed, guest.Typed.StartsWith("/tmp/paste-") && guest.Typed.EndsWith(".png"));

        await Clipboard.SetTextAsync("글");
        Pick("Rem_UploadCopied");
        _c.Check("그림이 없을 때", L.T("Rem_NothingToUpload"), Toast, Toast == L.T("Rem_NothingToUpload"));

        Clear();
        Drop(TextData("uname -a"), "remote-drop-text");
        guest = Typed();
        _c.Check("글을 끌어다 놓기", "붙여넣기와 같다(키 입력으로 넣기로 해 둔 콘솔)", guest.Typed, guest.Typed == "uname -a");

        Clear();
        Drop(TextData("systemctl stop nginx\nreboot\n"));
        var dialog = DialogText();
        if (dialog != "(없음)") Answer("Common_Cancel");
        guest = Typed();
        _c.Check("여러 줄을 끌어다 놓기", "키 입력으로 넣기로 해 둔 콘솔도 먼저 묻는다", $"{dialog} · 들어간 것 '{guest.Typed}'", dialog.Contains(L.T("Rem_TypeLines", 2)) && guest.Typed == "");
    }

    private static async Task MouseAsync()
    {
        var surface = Surface;
        Point At(double x, double y) => surface.TranslatePoint(new Point(x, y), _window)!.Value;
        var (width, height) = (surface.Bounds.Width, surface.Bounds.Height);
        ServerLog("RFB");

        void DragTo(double x, double y) => _window.MouseMove(At(x, y), RawInputModifiers.LeftMouseButton); // 누른 채 옮긴다

        _window.MouseMove(At(width / 2, height / 2));
        _window.MouseDown(At(width / 2, height / 2), MouseButton.Left);
        DragTo(width - 40, height / 2);
        DragTo(width + 200, height / 2);
        DragTo(width + 200, height / 2 + 30);
        var outside = Pointers();
        _window.MouseUp(At(width + 200, height / 2 + 30), MouseButton.Left);
        var end = Pointers();
        _c.Check("창 밖으로 끌기", "누른 채 이어지고, 밖에서 놓아도 뗀다", $"{outside} → {end}",
            Masks(outside) == "0 1" && outside.Contains(" 1@799,") && end.StartsWith("0@799,"));

        // 끌던 중에 다른 것이 마우스를 가져갔다
        IPointer? pointer = null;
        surface.AddHandler(InputElement.PointerPressedEvent, (_, e) => pointer = e.Pointer, Avalonia.Interactivity.RoutingStrategies.Bubble, true);
        _window.MouseDown(At(100, 100), MouseButton.Left);
        DragTo(150, 140);
        Pointers();
        pointer!.Capture(null);
        var lost = Pointers();
        DragTo(200, 160);
        var after = Pointers();
        _window.MouseUp(At(200, 160), MouseButton.Left);
        _c.Check("끌던 중 캡처를 잃음", "단추를 떼고, 이어서 움직여도 다시 눌리지 않는다", $"{lost} → {after}", Masks(lost) == "0" && Masks(after) == "0");

        // 확대한 화면 — 가장자리로 끌면 화면이 따라간다
        surface.Viewport.SetMode(ViewMode.Actual);
        surface.Viewport.ZoomAt(2, new Point(0, 0));
        _c.Pump(200);
        ServerLog("RFB");
        _window.MouseMove(At(300, 300));
        _window.MouseDown(At(300, 300), MouseButton.Left);
        DragTo(width + 60, 300);
        var before = surface.Viewport.Offset.X;
        var now = Environment.TickCount64;
        for (var i = 1; i <= 5; i++) surface.TickMouseEdge(now + i * 16);
        var moved = before - surface.Viewport.Offset.X;
        var dragged = Pointers();
        _window.MouseUp(At(width + 60, 300), MouseButton.Left);
        var stopped = !surface.TickMouseEdge(now + 200);
        _c.Check("확대한 채 창 밖으로 끌기", "화면이 그쪽으로 옮겨 가고, 놓으면 멈춘다", $"{moved:F0}px · {dragged} · 멈춤 {stopped}",
            moved > 20 && Masks(dragged) == "0 1" && stopped);
        surface.Viewport.SetMode(ViewMode.Fit);

        ServerLog("RFB");
        _window.MouseWheel(At(300, 300), new Vector(1, 0)); // +X 가 왼쪽이다(ScrollViewer 와 같게)
        var left = Pointers();
        _window.MouseWheel(At(300, 300), new Vector(-1, 0));
        var right = Pointers();
        _c.Check("가로 휠", "기울인 쪽으로 — 왼쪽(32) · 오른쪽(64)", $"{left} / {right}", Masks(left) == "32 0" && Masks(right) == "64 0");

        var tip = (string)ToolTip.GetTip(ButtonIn(_page, L.T("Con_View", L.T("Console_ViewFit"))))!;
        _window.MouseWheel(At(300, 300), new Vector(0, 2), RawInputModifiers.Control);
        _c.Pump(200);
        _c.Check("[화면] 단추의 설명", "PC 에서 되는 것만 — Ctrl+휠로 확대하고 가장자리로 옮긴다", $"{tip} · Ctrl+휠 두 칸 {surface.Viewport.Zoom:F2}배",
            tip.Contains("Ctrl") && surface.Viewport.Zoom > 1.5);
        surface.Viewport.SetMode(ViewMode.Fit);
        await Task.CompletedTask;
    }

    /// <summary>자동 맞춤 — 콘솔 창과 PC 의 다른 창을 오가며.</summary>
    private static async Task SyncAsync()
    {
        FakeConfig(_c, 100, "vga=qxl,clipboard=vnc");
        Clear();
        await Clipboard.SetTextAsync("첫 줄\r\n둘째 줄");
        await ReconnectAsync();
        var guest = Ask();
        _c.Check("연결 직후", "PC 의 글이 게스트로(Linux 줄바꿈)", guest.Got.Replace("\r", "\\r").Replace("\n", "\\n"), guest.Got == "첫 줄\n둘째 줄");
        OpenMenu("Con_Clipboard", "remote-menu-on");
        CloseMenu("Con_Clipboard");

        CopyInGuest("게스트에서 복사 ✓\nB");
        _c.Check("게스트에서 복사", "바로 PC 클립보드로, 처음에는 띠로 알린다", $"{DeviceText()} · {NoteText}",
            DeviceText() == "게스트에서 복사 ✓\nB" && NoteText == L.T("Console_ClipFromGuest"));
        Shot("remote-synced");
        Switch(_window, _c.Window);
        Switch(_c.Window, _window);
        guest = Ask();
        _c.Check("되돌려 보내지 않기", "게스트에서 온 글을 다시 보내지 않는다", $"보낸 횟수 {guest.Count}", guest.Count == 1);

        Switch(_window, _c.Window);
        _c.Pump(800);
        CopyInGuest("보지 않는 동안");
        var away = DeviceText();
        Switch(_c.Window, _window);
        Switch(_window, _c.Window);
        _c.Check("창을 떠날 때", "게스트의 글을 PC 로", DeviceText(), DeviceText() == "보지 않는 동안");
        await Clipboard.SetTextAsync("PC 에서 복사");
        Switch(_c.Window, _window);
        guest = Ask();
        _c.Check("다른 창을 보는 동안", "게스트가 복사해도 PC 클립보드를 바꾸지 않고, 돌아오면 PC 의 글이 게스트로", $"{away} · 마지막으로 보낸 것 {guest.Got.Split('|')[^1]}",
            away == "게스트에서 복사 ✓\nB" && guest.Got.EndsWith("|PC 에서 복사"));

        Clear();
        Pick("Console_PasteToGuest");
        guest = Ask();
        _c.Check("이어진 게스트에 붙여넣기", "묻지 않고 보낸다", $"{guest.Got} · {Toast}", guest.Got == "PC 에서 복사" && Toast == L.T("Console_PastedToGuest"));

        // 끌어다 놓은 글은 PC 클립보드에 없다
        Switch(_window, _c.Window);
        await Clipboard.SetTextAsync("방금 복사한 비밀번호");
        Clear();
        Drop(TextData("끌어온 글"));
        Switch(_c.Window, _window);
        guest = Ask();
        CopyInGuest("끌어온 글"); // 게스트의 클립보드 관리 프로그램이 되돌려 보낸다
        _c.Check("글을 끌어다 놓고 창을 누름", "PC 에 있던 글이 놓은 글을 덮지 않고, 되돌아온 글도 PC 를 바꾸지 않는다", $"게스트 {guest.Got} · PC {DeviceText()}",
            guest.Got == "끌어온 글" && DeviceText() == "방금 복사한 비밀번호");

        // 비밀번호 관리 프로그램은 복사한 것에 표시를 붙인다 — 앱이 비밀 값을 복사할 때 붙이는 것과 같다
        Switch(_window, _c.Window);
        Clear();
        await ClipboardHelper.SetSecretAsync("비밀번호");
        Switch(_c.Window, _window);
        var kept = Ask();
        Pick("Console_PasteToGuest");
        guest = Ask();
        _c.Check("비밀번호 관리 프로그램에서 복사", "저절로는 보내지 않고, 직접 붙여넣으면 보낸다", $"저절로 '{kept.Got}' · 붙여넣기 '{guest.Got}'",
            kept.Got == "" && guest.Got == "비밀번호");

        await GuestCopyAsync();

        // 설정에서 끄면 저절로는 맞추지 않는다
        Click(ButtonIn(_page, L.T("MainWindow_04")));
        _c.Pump(500);
        var settings = _window.GetVisualDescendants().OfType<ConsoleSettingsPage>().Single();
        var box = settings.GetVisualDescendants().OfType<CheckBox>().First(b => b.Content as string == L.T("Rem_AutoClipboard"));
        box.BringIntoView();
        _c.Pump(200);
        Shot("remote-settings");
        Click(box);
        Click(ButtonIn(settings, L.T("Common_Save")));
        Until(() => _window.GetVisualDescendants().OfType<ConsolePage>().Any() && Vm.IsConnected && Vm.Clipboard.IsCompleted);
        _c.Pump(500);
        Clear();
        CopyInGuest("저절로는 안 옴");
        await Clipboard.SetTextAsync("저절로는 안 감");
        Switch(_window, _c.Window);
        Switch(_c.Window, _window);
        guest = Ask();
        _c.Check("자동 맞춤을 끔", "어느 쪽으로도 저절로 가지 않는다", $"PC {DeviceText()} · 보낸 것 '{guest.Got}'", DeviceText() == "저절로는 안 감" && guest.Got == "");
        Pick("Console_CopyFromGuest");
        _c.Check("끈 채 [복사(게스트에서)]", "지금 게스트의 글", DeviceText(), DeviceText() == "저절로는 안 옴");

        // 콘솔 창을 열어 둔 채 주 창의 설정에서 바꾼다
        async Task<Guest> ReturnAfterAsync(bool sync, string text)
        {
            Switch(_window, _c.Window);
            Clear();
            await SetAsync(s => s with { AutoClipboardSync = sync });
            await Clipboard.SetTextAsync(text);
            Switch(_c.Window, _window);
            return Ask();
        }

        var on = await ReturnAfterAsync(true, "켰을 때");
        var off = await ReturnAfterAsync(false, "껐을 때");
        _c.Check("주 창의 설정에서 켜고 끄기", "다시 연결하지 않아도 돌아오면 바로 따른다", $"켬 '{on.Got}' · 끔 '{off.Got}'", on.Got == "켰을 때" && off.Got == "");
        await SetAsync(s => s with { AutoClipboardSync = true });

        FakeConfig(_c, 100, "ostype=win11");
        Clear();
        await Clipboard.SetTextAsync("a\nb");
        await ReconnectAsync();
        guest = Ask();
        _c.Check("Windows 게스트", "줄바꿈은 CRLF", guest.Got.Replace("\r", "\\r").Replace("\n", "\\n"), guest.Got == "a\r\nb");

        // 콘솔 창이 여럿이면 앞에 있는 창만
        var behind = _window;
        _c.Fake("vnc_linked=1");
        await OpenAsync(101);
        Switch(behind, _window);
        _c.Pump(800);
        CopyInGuest("뒤에 있는 창의 것");
        _c.Check("뒤에 있는 콘솔 창", "PC 클립보드를 건드리지 않는다", DeviceText(), DeviceText() == "a\nb");
        Switch(_window, behind);
        Clear(101);
        Switch(behind, _window, 0);
        CopyInGuest("막 떠난 창에서 복사");
        guest = Ask(vmid: 101);
        _c.Check("복사하고 바로 다른 콘솔로", "늦게 온 글도 PC 를 거쳐 지금 보는 게스트로", $"PC {DeviceText()} · 게스트 {guest.Got}",
            DeviceText() == "막 떠난 창에서 복사" && guest.Got.EndsWith("막 떠난 창에서 복사"));
        await Clipboard.SetBitmapAsync(Picture());
        PressPaste();
        _c.Check("이어진 게스트에서 그림을 두고 Ctrl+V", "올려서 보내라고 알린다", NoteText, NoteText.Contains(L.T("Rem_PasteFiles")));
        _window.Close();
        _c.Pump(300);
    }

    /// <summary>게스트에서 복사한 것이 지금 무엇인가 — 옛 글을 새 것처럼 주지 않고, 같은 글이라도 새로 복사했으면 가져온다.</summary>
    private static async Task GuestCopyAsync()
    {
        void CopyFromGuest()
        {
            Pick("Console_CopyFromGuest");
            _c.Pump(900);
        }

        var none = L.T("Console_GuestClipboardEmpty");
        CopyInGuest("예전에 게스트에서 복사한 글");
        await Clipboard.SetTextAsync("PC 에서 새로 복사한 글");
        Switch(_window, _c.Window);
        Switch(_c.Window, _window);
        CopyFromGuest();
        _c.Check("PC 가 준 글뿐인 게스트에서 복사", "옛 글을 주지 않고 없다고 알린다", $"{DeviceText()} · {Toast}", DeviceText() == "PC 에서 새로 복사한 글" && Toast == none);

        CopyInGuest("그림보다 먼저 복사한 글");
        await Clipboard.SetTextAsync("PC 의 글");
        Ask("&picture=1");
        CopyFromGuest();
        _c.Check("게스트가 그림을 복사한 뒤 복사", "먼저 받은 글을 주지 않는다", $"{DeviceText()} · {Toast}", DeviceText() == "PC 의 글" && Toast == none);

        CopyInGuest("/srv/app/config.yml");
        await Clipboard.SetBitmapAsync(Picture()); // 화면 캡처
        Switch(_window, _c.Window);
        Switch(_c.Window, _window);
        var left = DeviceText();
        CopyInGuest("/srv/app/config.yml");
        _c.Check("같은 글을 다시 복사", "창을 오갈 때는 PC 의 그림을 덮지 않고, 새로 복사하면 가져온다", $"{left} → {DeviceText()}",
            left == "(없음)" && DeviceText() == "/srv/app/config.yml");
    }

    /// <summary>VM 설정을 볼 권한이 없다 — 보내 보고, 붙지 않을 때의 길을 함께 준다.</summary>
    private static async Task UnknownAsync()
    {
        _c.Fake("config_denied=101");
        await OpenAsync(101);
        Until(() => Vm.Clipboard.IsCompleted);
        await Clipboard.SetTextAsync("id");
        Pick("Console_PasteToGuest");
        Shot("remote-unknown");
        _c.Check("이어졌는지 알 수 없는 게스트", "확인하지 못했다고 알리고 [키 입력으로 넣기]", NoteText,
            NoteText.Contains(L.T("Rem_SentUnknown")) && NoteText.Contains(L.T("Console_TypeClipboard")));
        ClickNote("Console_TypeClipboard");
        _c.Pump(300);
        var guest = Ask(vmid: 101);
        _c.Check("[키 입력으로 넣기]", "id", guest.Typed, guest.Typed == "id");
        _c.Fake("config_denied=0");
        _window.Close();
        _c.Pump(300);
    }

    /// <summary>RDP — 이 컴퓨터(Linux)에서는 클립보드가 이어지지 않는다. 실제 RDP 서버(xrdp)가 없으면 건너뛴다.</summary>
    private static async Task RdpAsync()
    {
        const string server = "127.0.0.1:33890";
        try
        {
            using var probe = new System.Net.Sockets.TcpClient();
            if (!probe.ConnectAsync("127.0.0.1", 33890).Wait(3000)) throw new TimeoutException();
        }
        catch (Exception ex) when (ex is AggregateException or TimeoutException)
        {
            Console.WriteLine($"SKIP RDP: {server} 에 붙을 수 없음");
            return;
        }

        using (var http = new HttpClient(new HttpClientHandler { ServerCertificateCustomValidationCallback = (_, _, _, _) => true }))
        {
            var form = new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["target"] = server, ["user"] = "rdptest", ["password"] = "RdpTest!234", ["vmid"] = "101"
            });
            http.Send(new HttpRequestMessage(HttpMethod.Post, $"https://127.0.0.1:{_c.Port}/__fake/rdp") { Content = form }).EnsureSuccessStatusCode();
        }

        await OpenAsync(101, ConsoleProtocol.Rdp);
        _c.Pump(6000); // 게스트의 셸이 뜰 때까지
        var items = OpenMenu("Con_Clipboard", "remote-menu-rdp");
        var shown = string.Join(" / ", items.Where(i => i.IsVisible).Select(i => i.Header));
        Click(items.First(i => i.Header as string == L.T("Rem_ClipNotLinked")));
        var dialog = DialogText();
        _c.Check("RDP(Windows 가 아닌 PC)", "이어지지 않는다고 밝히고 붙여넣기·복사는 없다", $"{shown} · {dialog}",
            !shown.Contains(L.T("Console_PasteToGuest")) && !shown.Contains(L.T("Console_CopyFromGuest")) && dialog.Contains(L.T("Rem_ClipRdpWindows")));
        Answer("Common_Ok");

        var path = $"/tmp/rdp-remote-{Environment.ProcessId}.txt";
        var shell = Surface.TranslatePoint(Surface.Viewport.ToView(new Point(120, 120)), _window)!.Value; // xterm
        _window.MouseDown(shell, MouseButton.Left);
        _window.MouseUp(shell, MouseButton.Left);
        await Clipboard.SetTextAsync($"echo 'Ab1 {{typed}} ~!' > {path}\n");
        Pick("Console_TypeClipboard");
        Answer("Console_TypeClipboard");
        _c.WaitFor(() => File.Exists(path) && new FileInfo(path).Length > 0, 8000);
        var typed = File.Exists(path) ? File.ReadAllText(path).Trim() : "(파일 없음)";
        Shot("remote-rdp");
        _c.Check("RDP 키 입력으로 넣기", "게스트 셸이 그대로 받는다", typed, typed == "Ab1 {typed} ~!");
        await Clipboard.SetTextAsync($"rm -f {path}; clear\n");
        Pick("Console_TypeClipboard");
        Answer("Console_TypeClipboard");
        _c.Pump(500);

        void View(string mode) => Click(ButtonIn(_page, L.T("Con_View", L.T(mode))));
        View("Console_ViewFit"); // → 채우기
        (_window.Width, _window.Height) = (_window.Width - 120, _window.Height - 60);
        _c.Pump(1000);
        View("Console_ViewFill"); // → 1:1
        View("Console_ViewActual"); // → 맞춤
        var wanted = Surface.Bounds.Size;
        Until(() => Surface.Viewport.Remote == wanted);
        _c.Pump(500);
        Shot("remote-rdp-fit");
        _c.Check("RDP: 채우기인 채 창 크기를 바꾼 뒤 맞춤으로", "게스트 해상도가 창에 맞는다", $"화면 {wanted} · 부탁 {_page.LastRdpResize} · 원격 {Surface.Viewport.Remote}",
            Surface.Viewport.Remote == wanted);
        _window.Close();
        _c.Pump(300);
    }
}
