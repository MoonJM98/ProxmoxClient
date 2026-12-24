using System.Reflection;
using System.Text.RegularExpressions;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.VisualTree;
using ProxmoxClient.UI.Views.Controls;
using static UiSnapshot.Checks.Screen;

namespace UiSnapshot.Checks;

/// <summary>휴대폰·태블릿의 화면 키보드로 셸에 치기 — 기기에서 키보드가 부르는 순서 그대로(<see cref="AndroidKeyboard" />).</summary>
public static partial class TerminalChecks
{
    private static void TypeWithSoftKeyboard()
    {
        Run("clear");
        Terminal.FocusInput();
        _c.Pump(200);
        var keyboard = new AndroidKeyboard(_c, Terminal.GetVisualDescendants().OfType<TextBox>().First());

        var sent = Sent(() =>
        {
            keyboard.Compose("ㅎ", "하", "한", "하", "ㅎ");
            _c.Shot("terminal-composing");
        });
        _c.Check("한글을 조합하는 동안", "셸로 가지 않고 커서 자리에 보인다", $"보냄 '{sent}' · 조합 '{Composing()}'", sent == "" && Composing() == "ㅎ");
        sent = Sent(() => keyboard.Compose(""));
        _c.Check("조합하던 글자를 다 지움", "아무것도 보내지 않는다", $"보냄 '{sent}' · 조합 '{Composing()}'", sent == "" && Composing() == "");

        sent = Sent(() =>
        {
            keyboard.Commit("echo ");
            keyboard.Hangul("ㅎ하한", "ㄱ그글");
            keyboard.Key(Avalonia.Input.Key.Enter);
        });
        _c.Check("한글 명령", "글자마다 한 번, 마지막 글자는 Enter 와 함께", sent, sent == @"echo 한글\r");
        Until(() => Lines().Contains("한글"));
        _c.Pump(300);

        // 받침이 다음 글자의 첫소리로 넘어간다: 한 + ㅏ → 하나
        sent = Sent(() =>
        {
            keyboard.Compose("ㅎ", "하", "한");
            keyboard.Commit("하");
            keyboard.Compose("나");
            keyboard.Commit("나 ");
        });
        _c.Check("받침이 넘어가는 글자", "하나 ", sent, sent == "하나 ");

        sent = Sent(() =>
        {
            keyboard.Delete();
            keyboard.Delete();
            keyboard.Key(Avalonia.Input.Key.Back);
        });
        _c.Check("보낸 글 지우기", @"지우기 세 번 — 앞에 글이 있다고 보여 줘야 키보드가 지운다", $"{sent} · 키보드가 보는 글 '{keyboard.Text}'",
            sent == @"\x7f\x7f\x7f" && keyboard.Text.Length > 0);

        // 커서가 키보드의 짐작과 어긋나면 첫 글자가 풀린다(ㅎㅏㄴ)
        foreach (var count in new[] { 1, 2, 3, 4 })
        {
            sent = Sent(() =>
            {
                for (var i = 0; i < count; i++) keyboard.Key(Avalonia.Input.Key.Back);
                keyboard.Compose("ㅎ", "하", "한");
                keyboard.Commit("한 ");
            });
            _c.Check($"{count}번 지운 뒤 한글", "지운 다음 '한 '", sent, sent == string.Concat(Enumerable.Repeat(@"\x7f", count)) + "한 ");
        }

        ClearLine();
        sent = Sent(() =>
        {
            keyboard.Commit("/");
            keyboard.Compose("ㅎ", "하", "한", "한ㄱ", "한그", "한글"); // 낱말을 통째로 조합하는 키보드(Gboard)
            keyboard.Commit("한들 "); // 추천 낱말
        });
        _c.Check("기호 뒤 낱말째 조합하고 추천 낱말 고르기", "/한들 — 들고 있던 글자만 바뀐다", sent, sent == "/한들 ");
        ClearLine();

        // 영어도 낱말째 조합하는 키보드(삼성 등) — 늘어난 만큼만 보낸다
        sent = Sent(() =>
        {
            keyboard.Compose("l", "ls");
            keyboard.Commit("ls ");
            keyboard.Compose("t", "te", "teh");
            keyboard.Commit("the ");
        });
        _c.Check("낱말째 조합하는 영어", "늘어난 글자만, 고친 낱말은 달라진 곳부터 다시", sent, sent == @"ls teh\x7f\x7fhe ");
        ClearLine();

        // 조합하던 글자가 막대의 키보다 먼저 간다
        sent = Sent(() =>
        {
            keyboard.Compose("ㅎ", "하", "한");
            ClickAt(_c, Visible<Button>(_c).First(b => b.Content as string == "←"));
            keyboard.Commit("글");
        });
        _c.Check("조합하다 막대의 [←]", "한, 왼쪽, 글", sent, Regex.IsMatch(sent, @"^한\\x1b[\[O]D글?$") && Composing() == "글");
        ClickAt(_c, Visible<ToggleButton>(_c).First(b => b.Content as string == "Ctrl"));
        sent = Sent(() => keyboard.Compose("ㅊ"));
        _c.Check("한글 자판인 채로 고정 Ctrl + ㅊ", "^C", sent, sent == @"\x03" && Composing() == "" && keyboard.Text.Trim() == "");
        Until(() => Prompt().EndsWith('#'));
    }

    private static string Composing() => (string?)Terminal.GetType().GetField("_preedit", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(Terminal) ?? "";

    /// <summary>그동안 셸이 받은 것.</summary>
    private static string Sent(Action type)
    {
        var before = Log().Length;
        type();
        _c.Pump(300);
        return string.Concat(Regex.Matches(Log()[before..], "input '(.*)'").Select(m => m.Groups[1].Value));
    }
}
