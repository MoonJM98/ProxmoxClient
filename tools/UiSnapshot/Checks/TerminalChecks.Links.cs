using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using ProxmoxClient.UI.Localization;
using ProxmoxClient.UI.Platform;
using ProxmoxClient.UI.Views.Terminal;
using static UiSnapshot.Checks.Screen;

namespace UiSnapshot.Checks;

/// <summary>주소·명령을 쉽게 복사하기 — 링크 누르기(가리키기), 프로그램이 끊어 쓴 긴 주소, 링크 모아 보기.</summary>
public static partial class TerminalChecks
{
    private const string Notes = "https://example.com/notes";

    private static string _download = string.Empty;

    /// <summary>Claude Code 의 답변처럼 — 두 칸 들여 쓰고, 화면보다 긴 주소는 화면 끝에서 끊어 다음 줄에 이어 쓴다.</summary>
    private static void ShowAnswer()
    {
        var width = Terminal.Buffer.Columns - 2;
        const string curl = "curl -fsSL ", site = "https://github.com/MoonJM98/ProxmoxClient/releases/download/", file = "/SHA256SUMS.txt";
        var rest = (curl + site + file).Length;
        _download = site + new string('v', (rest / width + 1) * width + 20 - rest) + file; // 마지막 줄에는 20자
        var command = string.Join("\n  ", (curl + _download).Chunk(width).Select(line => new string(line)));
        File.WriteAllText($"/tmp/fakepve-shell/home/term-{_c.Port}/answer",
            $"⏺ 이렇게 받으세요.\n\n  {command}\n  -o SHA256SUMS.txt\n  sha256sum -c SHA256SUMS.txt\n\n  \x1b]8;;{Notes}\x1b\\안내문\x1b]8;;\x1b\\ 을 보세요.\n");
        Run($"clear; printf '\\e[3J'; cat ~/term-{_c.Port}/answer");
    }

    private static void CopyLinksWithMouse()
    {
        ShowAnswer();
        Drag(At("github"), At("github"), clicks: 2);
        Picked("끊어 쓴 주소를 두 번 누르기", _download);
        Drag(At("curl"), At("-o SHA", 16));
        Picked("들여 쓴 여러 줄", $"curl -fsSL {_download}\n-o SHA256SUMS.txt");
        LeftClick(At("이렇게"));

        // 지나갈 때는 뜨지 않고, 멈춰 있으면 바로 위에 뜬다
        _c.Window.MouseMove(At("github"));
        _c.Pump(200);
        var passing = Bar().Count;
        _c.Pump(500);
        var bar = Bar();
        _c.Shot("terminal-link-bar");
        _c.Check("링크 위에 두기", "주소 복사·열기", $"지나갈 때 {passing}개 → {string.Join(" / ", bar.Select(b => b.Content))}",
            passing == 0 && bar.Select(b => b.Content).SequenceEqual(new object[] { L.T("Term_CopyLink"), L.T("GuestFiles_Open") }));
        var over = RectOf(bar[0]).Center;
        for (var step = 1; step <= 5; step++) _c.Window.MouseMove(At("github") + (over - At("github")) * (step / 5.0));
        _c.Pump(600);
        var kept = Bar().Count;
        LeftClick(over);
        _c.Check("막대의 [주소 복사]", _download, $"옮겨 가는 동안 {kept}개 · {Copied()}", kept == 2 && Copied() == _download && Bar().Count == 0);

        _c.Window.MouseMove(At("안내문"));
        _c.Pump(700);
        _c.Shot("terminal-link-bar-hidden");
        _c.Check("글과 다른 주소", Notes, $"{Bar().Count}개", Bar().Count == 2 && Shows(_c, Notes));
        _c.Window.MouseMove(At("이렇게"));
        _c.Pump(100);
        var left = Bar().Count;
        _c.Window.MouseMove(At("안내문"));
        _c.Pump(700);
        var shown = Bar().Count;
        _c.Window.KeyTextInput("a");
        _c.Pump(200);
        _c.Check("벗어나거나 치면", "사라진다", $"벗어남 {left} · 다시 {shown} · 침 {Bar().Count}", left == 0 && shown == 2 && Bar().Count == 0);
        ClearLine();
    }

    private static void CopyLinksWithFinger()
    {
        ShowAnswer();
        Tap(At("github"));
        Picked("끊어 쓴 주소를 누르기", _download);
        var bar = Bar();
        _c.Shot("terminal-touch-tap-link");
        _c.Check("누른 링크의 막대", "복사·열기", string.Join(" / ", bar.Select(b => b.Content)),
            bar.Select(b => b.Content).SequenceEqual(new object[] { L.T("TerminalWindow_02"), L.T("GuestFiles_Open") }));
        Tap(bar[0]);
        _c.Pump(200);
        _c.Check("막대의 [복사]", _download, Copied(), Copied() == _download && Bar().Count == 0);

        Tap(At("안내문"));
        bar = Bar();
        _c.Shot("terminal-touch-tap-hidden");
        Tap(bar[1]);
        _c.Pump(200);
        _c.Check("글에 건 주소", $"{L.T("Term_CopyLink")} → {Notes}", $"{bar[1].Content} → {Copied()}", bar[1].Content as string == L.T("Term_CopyLink") && Copied() == Notes);
        Tap(At("이렇게"));

        // 첫 낱말을 길게 누르고 끝 손잡이를 다음 줄까지
        Hold(At("curl"));
        var cell = Terminal.CellSize;
        var knob = At("curl", 3) + new Vector(cell.Width / 2 + 9, cell.Height / 2 + 9);
        Swipe(knob, At("-o SHA", 16), 8);
        _c.Pump(200);
        Picked("들여 쓴 여러 줄", $"curl -fsSL {_download}\n-o SHA256SUMS.txt");
        bar = Bar();
        _c.Shot("terminal-touch-lines");
        _c.Check("여러 줄의 막대", "복사·모두 선택", string.Join(" / ", bar.Select(b => b.Content)),
            bar.Select(b => b.Content).SequenceEqual(new object[] { L.T("TerminalWindow_02"), L.T("Term_SelectAll") }));
        Tap(bar[0]);
        _c.Pump(200);

        // 마우스를 받는 프로그램(Claude Code)에서도 — 누른 것은 프로그램에도 알린다
        Terminal.Send("printf '\\e[?1000h\\e[?1006h'; cat > /dev/null\r", false);
        Until(() => Terminal.Buffer.MouseTracking != MouseTracking.None);
        var before = Log().Length;
        Tap(At("github"));
        _c.Check("마우스를 받는 프로그램의 링크", "막대와 클릭 보고", $"막대 {Bar().Count} · 보고 {Log()[before..].Contains("[<0;")}", Bar().Count == 2 && Log()[before..].Contains("[<0;"));
        Terminal.Send("\x03", false);
        Until(() => Prompt().EndsWith('#')); // ^C 에 이어 친 글은 버려질 수 있다
        Run("printf '\\e[?1000l\\e[?1006l'");
        ClearLine();
    }

    /// <summary>출력이 흐르는 동안 링크 누르기 — 대고 떼는 사이 밀려 올라가도 처음 댄 링크다.</summary>
    private static void TapFlowingLink()
    {
        StartFlow("https://a.b/");
        var at = At("https://a.b/15");
        var touch = _c.Window.TouchBegin(at);
        Flow(3);
        _c.Window.TouchEnd(touch, at);
        _c.Pump(200);
        Picked("흐르는 출력의 링크를 누르기", "https://a.b/15");
        _c.Check("누른 링크의 자리", "손가락 아래, 막대가 뜬다", $"{Terminal.ScrollOffset}줄 올림 · 막대 {Bar().Count}", At("https://a.b/15") == at && Bar().Count == 2);
        StopFlow();
    }

    /// <summary>[더 보기] → 링크 모아 보기.</summary>
    private static void ListLinks()
    {
        ShowSample();
        ShowAnswer();
        ClickMenu(_c, "Common_More", "Term_Links");
        Until(() => Dialogs.Sheet is not null);
        _c.Pump(400);
        _c.Shot("terminal-links");
        var rows = Visible<Button>(_c).Where(b => ToolTip.GetTip(b) as string == L.T("Term_CopyLink")).ToList();
        _c.Check("링크 모아 보기", $"{Notes}, 끊어 쓴 주소", string.Join(" / ", rows.Select(LabelOf)), rows.Count == 2 && Shows(_c, Notes) && Shows(_c, _download));
        ClickAt(_c, rows[1]);
        Until(() => Dialogs.Sheet is null);
        _c.Pump(300);
        _c.Check("모아 본 링크 복사", _download, Copied(), Copied() == _download);

        if (!PlatformInfo.IsTouch) WalkLinks();
        Run("clear; printf '\\e[3J'");
        ClickMenu(_c, "Common_More", "Term_Links");
        _c.Check("링크가 없을 때", L.T("Term_NoLinks"), $"{Dialogs.ToastText}", Dialogs.ToastText == L.T("Term_NoLinks") && Dialogs.Sheet is null);
    }

    /// <summary>한 화면에 다 들어가지 않는 목록도 키보드로 끝까지 간다.</summary>
    private static void WalkLinks()
    {
        const int count = 60;
        Run($"clear; printf '\\e[3J'; for i in $(seq {count}); do echo https://a.b/link-$i; done");
        ClickMenu(_c, "Common_More", "Term_Links");
        Until(() => Dialogs.Sheet is not null);
        _c.Pump(400);
        var seen = new List<string>();
        for (var i = 0; i < count * 2 + 4; i++)
        {
            _c.Window.KeyPressQwerty(PhysicalKey.Tab, RawInputModifiers.None);
            _c.Pump(20);
            if (_c.Window.FocusManager!.GetFocusedElement() is Button row && ToolTip.GetTip(row) as string == L.T("Term_CopyLink")) seen.Add(LabelOf(row)!);
        }

        var clock = System.Diagnostics.Stopwatch.StartNew();
        _c.Window.KeyPressQwerty(PhysicalKey.End, RawInputModifiers.None);
        _c.Pump(50);
        _c.Check("링크 목록에서 Tab 과 End", $"{count}개를 모두 지나고, End 에 멈추지 않음", $"{seen.Distinct().Count()}개 · {clock.ElapsedMilliseconds}ms", seen.Distinct().Count() == count && clock.ElapsedMilliseconds < 500);
        Dialogs.HandleBack();
        _c.Pump(300);
    }
}
