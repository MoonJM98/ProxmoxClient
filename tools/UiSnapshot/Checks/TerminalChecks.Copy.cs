using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using ProxmoxClient.Core.Models;
using ProxmoxClient.UI.Localization;
using ProxmoxClient.UI.Platform;
using ProxmoxClient.UI.ViewModels;
using ProxmoxClient.UI.Views;
using ProxmoxClient.UI.Views.Console;
using ProxmoxClient.UI.Views.Terminal;
using static UiSnapshot.Checks.Screen;

namespace UiSnapshot.Checks;

/// <summary>고른 그대로 복사하기 — 계속 다시 그리는 프로그램에서 고르기, 마지막 결과만 복사. 셸 화면의 뒤로 가기·낮은 화면·새 셸 창.</summary>
public static partial class TerminalChecks
{
    /// <summary>Claude Code·top 처럼 화면 전체를 쓰며 0.1초마다 다시 그리는 프로그램.</summary>
    private static void CopyWhileRedrawing()
    {
        File.WriteAllText($"/tmp/fakepve-shell/home/term-{_c.Port}/redraw",
            "trap 'printf \"\\e[?1049l\"; exit' INT\nprintf '\\e[?1049h'\nfor i in {1000..1999}; do printf '\\e[H답변%d 끝\\n다음%d' $i $i; sleep 0.1; done\n");
        Terminal.Send($"clear; bash ~/term-{_c.Port}/redraw\r", false);
        Until(() => Terminal.Buffer.IsAlternateScreen && Text().Contains("답변1"));
        if (PlatformInfo.IsTouch)
        {
            var at = At("답변1");
            var finger = _c.Window.TouchBegin(at);
            _c.Pump(300);
            var told = Shows(_c, L.T("Term_NewOutput"));
            _c.Window.TouchEnd(finger, at);
            _c.Pump(600);
            _c.Check("다시 그리는 프로그램에 손가락만 대기", "고른 것이 없으니 새 출력을 알리지 않는다", $"{told}", !told);

            // 앱이 바빠 시계가 늦은 것처럼 — 뗄 때에야 오래 누른 것을 안다
            finger = _c.Window.TouchBegin(at);
            var touched = Lines()[0];
            ((DispatcherTimer)typeof(TerminalView).GetField("_longPress", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(Terminal)!).Stop();
            _c.Pump(600);
            _c.Window.TouchEnd(finger, at);
            _c.Check("바쁠 때 길게 누르기", $"손가락을 댄 때의 {touched}", Terminal.GetSelectedText(), touched == $"{Terminal.GetSelectedText()} 끝");
            Terminal.ClearSelection();
            _c.Pump(300);
        }

        if (PlatformInfo.IsTouch) Hold(At("답변1"));
        else Drag(At("답변1"), At("답변1"), clicks: 2);
        var picked = Terminal.GetSelectedText();
        _c.Pump(1000);
        _c.Shot("terminal-pick-redrawing");
        _c.Check("다시 그리는 프로그램에서 고르기", "고르는 동안 화면이 멎는다", $"{picked} → {Terminal.GetSelectedText()} · {Lines()[0]}",
            picked.StartsWith("답변1") && Terminal.GetSelectedText() == picked && Lines()[0].StartsWith(picked) && Shows(_c, L.T("Term_NewOutput")));
        if (PlatformInfo.IsTouch) Tap(Bar()[0]);
        else Key(Avalonia.Input.Key.C, RawInputModifiers.Control);
        _c.Pump(500);
        _c.Check("그 글 복사", $"{picked}, 그 뒤 새 출력으로", $"{Copied()} · {Lines()[0]}",
            Copied() == picked && !Text().Contains(picked) && !Shows(_c, L.T("Term_NewOutput")));

        ClickMenu(_c, "Common_More", "Con_CopyAll");
        _c.Pump(200);
        _c.Check("전체 화면 프로그램에서 [전체 복사]", L.T("Term_CopiedScreen"), $"{Dialogs.ToastText}", Dialogs.ToastText == L.T("Term_CopiedScreen") && Copied().Contains("답변1"));
        Terminal.Send("\x03", false);
        Until(() => !Terminal.Buffer.IsAlternateScreen && Prompt().EndsWith('#'));
    }

    /// <summary>프로그램이 화면 폭에 맞춰 나눈 줄 — [줄 이어서 복사]는 진짜 엔터(↵)에서만 줄을 바꾸고, Claude Code 에서는 [복사]가 원문을 받아 온다.</summary>
    private static void CopyWrapped()
    {
        const string first = "The container is slow because its root disk lives on the same spinning pool that the nightly backup is writing to, and it has been so since the storage was moved last week.";
        const string text = first + "\nStop the backup.";
        var width = Terminal.Buffer.Columns - 2;
        var shown = new List<string> { "" };
        foreach (var word in first.Split(' '))
            if (shown[^1].Length + 1 + word.Length > width) shown.Add(word);
            else shown[^1] = $"{shown[^1]} {word}".TrimStart();
        shown.Add("Stop the backup.");
        // 마우스로 끌면 원문을 복사해 주는 프로그램 — 인자는 제목과 복사해 줄 글
        File.WriteAllText($"/tmp/fakepve-shell/home/term-{_c.Port}/wrapped",
            $"stty -echo -icanon; printf '\\e]0;%s\\a\\e[?1049h\\e[?1003h\\e[?1006h\\e[H' \"$1\"\nprintf '  %s\\n' {string.Join(' ', shown.Select(line => $"'{line}'"))}\n" +
            "while IFS= read -rsn1 c; do case $c in m) [ \"$2\" ] && { sleep $3; printf '\\e]52;c;%s\\a' \"$(printf %b \"$2\" | base64 -w0)\"; };; q) break;; esac; done\n" +
            "printf '\\e[?1003l\\e[?1006l\\e[?1049l'; stty sane\n");

        CopyAll("다른 프로그램", "", "", 0, string.Join('\n', shown));
        CopyAll("다른 프로그램에서 줄 이어서", "", "", 1, text);
        CopyAll("Claude Code", "✳ Claude Code", text.Replace("\n", "\\n\\n"), 0, text.Replace("\n", "\n\n")); // 화면으로는 알 수 없는 빈 줄까지
        CopyAll("Claude Code 가 다른 글을 줄 때", "✳ Claude Code", "other", 0, text);
        CopyAll("Claude Code 가 답하지 않을 때", "✳ Claude Code", "", 0, text);
        CopyAll("Claude Code 가 늦게 답할 때", "✳ Claude Code", text.Replace("\n", "\\n\\n"), 0, text, 2);

        void CopyAll(string name, string title, string answer, int button, string expected, int late = 0)
        {
            Terminal.Send($"clear; bash ~/term-{_c.Port}/wrapped '{title}' '{answer}' {late}\r", false);
            Until(() => Text().Contains("Stop the backup.") && Terminal.Buffer.MouseTracking != MouseTracking.None && Terminal.Buffer.IsClaudeCode == title.Length > 0);
            var from = At("The container");
            if (PlatformInfo.IsTouch)
            {
                Hold(from);
                var cell = Terminal.CellSize;
                Swipe(At("The", 2) + new Vector(cell.Width / 2 + 9, cell.Height / 2 + 9), At("backup.", 6), 8);
                _c.Pump(200);
            }
            else Drag(from, At("backup.", 6), held: RawInputModifiers.Shift);

            var choices = PlatformInfo.IsTouch ? Bar().Select(b => b.Content as string).ToList() : [];
            if (button == 0) _c.Shot(title.Length > 0 ? "terminal-wrapped-claude" : "terminal-wrapped");
            if (PlatformInfo.IsTouch) Tap(Bar()[button]);
            else if (button == 0) Key(Avalonia.Input.Key.C, RawInputModifiers.Control);
            else
            {
                Key(Avalonia.Input.Key.Apps, RawInputModifiers.None);
                Until(() => MenuItems().Count > 0);
                Choose(MenuItems(), "Term_CopyJoined");
            }

            _c.Pump(answer.Length > 0 && late == 0 ? 400 : 1300);
            _c.Check(name, expected.ReplaceLineEndings("↵"), $"{Copied().ReplaceLineEndings("↵")} · {string.Join(" / ", choices)} · {Dialogs.ToastText}",
                Copied() == expected && (!PlatformInfo.IsTouch || choices.Contains(L.T("Term_CopyJoined")) == (title.Length == 0)));
            if (late > 0)
            {
                _ = Clipboard.SetTextAsync("그사이 복사한 글");
                _c.Pump(1500);
                _c.Check("늦게 온 원문", "그사이 복사한 글을 덮지 않는다", Copied(), Copied() == "그사이 복사한 글");
            }

            Terminal.Send("q", false);
            Until(() => !Terminal.Buffer.IsAlternateScreen && Prompt().EndsWith('#'));
        }
    }

    /// <summary>전체 화면 프로그램(nano)에서 고른 글을 가운데 단추로 붙이기 — 고른 동안은 화면이 멈추므로, 붙이면 풀어야 보인다.</summary>
    private static void PasteInFullScreen()
    {
        Terminal.Send("clear; printf '\\e[?1049h\\e[H고른글\\n'; cat; printf '\\e[?1049l'\r", false);
        Until(() => Terminal.Buffer.IsAlternateScreen && Lines()[0] == "고른글");
        Drag(At("고른글"), At("고른글"), clicks: 2);
        Press(At("고른글"), MouseButton.Middle);
        _c.WaitFor(() => Lines()[1] == "고른글", 2000);
        _c.Check("전체 화면 프로그램에 가운데 단추로 붙이기", "붙은 글이 바로 보인다", string.Join(" / ", Lines().Take(2)), Lines()[1] == "고른글" && !Terminal.HasSelection);
        Terminal.Send("\r\x04", false);
        Until(() => !Terminal.Buffer.IsAlternateScreen && Prompt().EndsWith('#'));
    }

    /// <summary>[더 보기] → 마지막 결과 복사.</summary>
    private static void CopyLastResult()
    {
        Run("clear");
        foreach (var command in new[] { "seq 3; echo 끝", "cd /tmp" })
        {
            Terminal.Send(command, false);
            Until(() => Prompt().EndsWith(command));
            Key(Avalonia.Input.Key.Enter, RawInputModifiers.None);
            Until(() => Prompt().EndsWith('#'));
        }

        ClickMenu(_c, "Common_More", "Term_CopyLast");
        _c.Pump(200);
        _c.Check("마지막 결과 복사", "1 2 3 끝 — 결과가 없는 cd 는 건너뛴다", $"{Copied().ReplaceLineEndings(" ")} · {Dialogs.ToastText}",
            Copied() == "1\n2\n3\n끝" && Dialogs.ToastText == L.T("Term_CopiedLast", "seq 3; echo 끝", 4));
        Run("cd; clear; printf '\\e[3J'");
        ClickMenu(_c, "Common_More", "Term_CopyLast");
        _c.Pump(200);
        _c.Check("지운 뒤의 마지막 결과 복사", L.T("Term_NoLast"), $"{Dialogs.ToastText}", Dialogs.ToastText == L.T("Term_NoLast"));
    }

    /// <summary>기기의 뒤로 가기는 위에 뜬 것부터 닫는다 — 더 닫을 것이 없을 때만 셸을 끊을지 묻는다.</summary>
    private static void CloseTopFirst()
    {
        ShowSample();
        Hold(At("beta"));
        Closes("고른 글", () => !Terminal.HasSelection);
        _page.ShowHistory();
        _c.Pump(200);
        Closes("기록", () => _page.AssistItems.Count == 0);
        Click(_c, "Con_FindHint");
        _c.Pump(200);
        Closes("찾기 막대", () => Terminal.IsInputFocused);
        Back();
        _c.Check("아무것도 없을 때 뒤로 가기", L.T("Con_LeaveTitle"), $"{Dialogs.Current?.Title}", Dialogs.Current?.Title == L.T("Con_LeaveTitle"));
        Dialogs.Current?.CancelCommand.Execute(null);
        _c.Pump(200);

        void Closes(string name, Func<bool> closed)
        {
            var open = !closed();
            Back();
            _c.Check($"{name}이(가) 있을 때 뒤로 가기", "그것만 닫는다", $"열림 {open} → 닫힘 {closed()} · {Dialogs.Current?.Title ?? "묻지 않음"}", open && closed() && Dialogs.Current is null);
            Dialogs.Current?.CancelCommand.Execute(null);
        }

        void Back()
        {
            _c.Window.RaiseEvent(new RoutedEventArgs(TopLevel.BackRequestedEvent));
            _c.Pump(300);
        }
    }

    /// <summary>휴대폰을 눕히고 키보드를 연 화면 — Claude Code 의 입력 칸은 여섯 줄부터 보인다. 방향키는 세웠을 때도 밀지 않고 보인다.</summary>
    private static void TypeOnSide()
    {
        var (width, height) = (_c.Window.Width, _c.Window.Height);
        var arrow = Visible<Button>(_c).First(b => b.Content as string == "→");
        _c.Check("세운 화면의 방향키", $"폭 {width} 안", $"{RectOf(arrow).Right}", RectOf(arrow).Right <= width);

        var shell = _c.Window.GetVisualDescendants().OfType<AppShell>().First();
        (_c.Window.Width, _c.Window.Height) = (800, 360);
        shell.ApplyKeyboardInset(200);
        _c.Pump(500);
        _c.Shot("terminal-on-side");
        _c.Check("눕힌 화면에서 치기", "여섯 줄 이상, 도구 막대는 감춘다", $"{Terminal.Buffer.Rows}줄 · 도구 막대 {HasPaste()}", Terminal.Buffer.Rows >= 6 && !HasPaste());
        shell.ApplyKeyboardInset(0);
        (_c.Window.Width, _c.Window.Height) = (width, height);
        _c.Pump(500);
        _c.Check("다시 세우면", "도구 막대가 돌아온다", $"{HasPaste()}", HasPaste());

        static bool HasPaste() => Visible<Button>(_c).Any(b => ToolTip.GetTip(b) as string == L.T("TerminalWindow_04"));
    }

    /// <summary>PC 의 셸 창 → [더 보기] → 새 셸 창 열기.</summary>
    private static void OpenAnotherShell()
    {
        ConsoleWindows.IsEnabled = true;
        ConsoleWindows.TryShow(new TerminalViewModel(_c.Session.Api, ConsoleTarget.ForNode("pve1"), "pve1 · 셸"));
        for (var i = 0; i < 2; i++)
        {
            Until(() => ConsoleWindows.All.All(w => w.HasConnectedTerminal));
            var more = ConsoleWindows.All[0].GetVisualDescendants().OfType<Button>().Last(b => b.Flyout is MenuFlyout && LabelOf(b) == L.T("Common_More"));
            ((MenuFlyout)more.Flyout!).Items.OfType<MenuItem>().First(m => m.Header as string == L.T("Term_OpenAnother")).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            _c.Pump(300);
        }

        Until(() => ConsoleWindows.All.All(w => w.HasConnectedTerminal));
        var titles = string.Join(" / ", ConsoleWindows.All.Select(w => w.Title));
        _c.Check("새 셸 창 열기", "창마다 제 셸, 제목에 번호", titles, titles == "pve1 · 셸 / pve1 · 셸 (2) / pve1 · 셸 (3)");
        ConsoleWindows.CloseAll();
        ConsoleWindows.IsEnabled = false;
    }
}
