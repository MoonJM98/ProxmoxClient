using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.VisualTree;
using ProxmoxClient.Core.Models;
using ProxmoxClient.UI.Localization;
using ProxmoxClient.UI.Platform;
using ProxmoxClient.UI.Services;
using ProxmoxClient.UI.ViewModels;
using ProxmoxClient.UI.Views.Terminal;
using static UiSnapshot.Checks.Screen;

namespace UiSnapshot.Checks;

/// <summary>터미널 검사의 도우미 — 화면의 글자 자리, 마우스·손가락·키.</summary>
public static partial class TerminalChecks
{
    private static Key LinkKey => PlatformInfo.HasCommandKey ? Avalonia.Input.Key.LWin : Avalonia.Input.Key.LeftCtrl;

    private static RawInputModifiers LinkHeld => PlatformInfo.HasCommandKey ? RawInputModifiers.Meta : RawInputModifiers.Control;

    private static async Task OpenAsync(ConsoleTarget target, string title, PveResource? guest = null)
    {
        var vm = new TerminalViewModel(_c.Session.Api, target, title, guest, _c.Session);
        await _c.Wait(AppServices.Navigator.PushAsync(vm));
        _page = (TerminalPage)_c.Nav.CurrentPage!;
        Until(() => Prompt().EndsWith('#'));
        Terminal.FocusInput();
        _c.Pump(300);
    }

    private static async Task LeaveAsync()
    {
        await _c.Wait(AppServices.Navigator.PopAsync());
        _c.Pump(500);
    }

    /// <summary>고를 글을 찍는다 — 지난 출력 60줄, 단어·표, 화면보다 긴 경로와 접힌 주소.</summary>
    private static void ShowSample()
    {
        var columns = Terminal.Buffer.Columns;
        _path = "/srv/" + string.Concat(Enumerable.Range(1, columns / 8 + 3).Select(i => $"folder{i:00}/")) + "app.log";
        var intro = new string('.', columns - 20);
        var folder = $"/tmp/fakepve-shell/home/term-{_c.Port}";
        Directory.CreateDirectory(folder);
        File.WriteAllText($"{folder}/sample", string.Concat(Enumerable.Range(1, 60).Select(i => $"지난 출력 {i}\n")) +
                                              $"alpha beta gamma delta\none two three\n1234 ABCD 5678\n2345 BCDE 6789\n3456 CDEF 7890\n{_path}\n{intro} {Address}에서 봅니다.\n");
        Run($"clear; printf '\\e[3J'; cat ~/term-{_c.Port}/sample");
    }

    private static void Run(string command)
    {
        Terminal.Send(command + "\r", false);
        _c.Pump(300);
        Until(() => Prompt().EndsWith('#'));
        _c.Pump(200);
    }

    private static int _flowed;
    private static string _flowing = string.Empty;

    /// <summary>글자 하나를 받을 때마다 한 줄(<paramref name="text" /> 와 번호)을 찍는 프로그램 — 출력이 흐르는 때를 검사가 정한다.</summary>
    private static void StartFlow(string text = "흐름")
    {
        ShowSample();
        Terminal.Send($"i=0; while read -rsn1; do echo {text}$((++i)); done\r", false);
        _c.Pump(300);
        (_flowed, _flowing) = (0, text);
        Flow(20);
    }

    /// <summary>몇 줄을 더 찍게 한다 — 터미널에 치면 맨 아래로 돌아가므로 셸로 바로 보낸다.</summary>
    private static void Flow(int lines)
    {
        _flowed += lines;
        ((TerminalViewModel)_page.DataContext!).Send(new string('x', lines));
        Until(() => Terminal.GetAllText().EndsWith($"{_flowing}{_flowed}"));
        _c.Pump(100);
    }

    private static void StopFlow()
    {
        Terminal.Send("\x03", false);
        Until(() => Prompt().EndsWith('#'));
    }

    private static void Until(Func<bool> condition) => _c.WaitFor(condition, 10000);

    private static void Picked(string name, string expected)
    {
        var text = Terminal.GetSelectedText();
        _c.Check(name, expected.Length == 0 ? "고르지 않음" : expected.ReplaceLineEndings(" | "), text.ReplaceLineEndings(" | "), text == expected && Terminal.HasSelection == expected.Length > 0);
    }

    private static void NothingPasted(string name)
    {
        _c.Check(name, L.T("Term_NothingToPaste"), $"{Dialogs.ToastText} · {Prompt()}", Dialogs.ToastText == L.T("Term_NothingToPaste") && Prompt().EndsWith('#'));
    }

    private static string Copied()
    {
        var text = Clipboard.TryGetTextAsync();
        _c.WaitFor(() => text.IsCompleted);
        return (text.Result ?? string.Empty).ReplaceLineEndings("\n");
    }

    // ------------------------------------------------------------------ 글자 자리

    private static List<string> Lines() => [.. Enumerable.Range(0, Terminal.Buffer.Rows).Select(r => string.Concat(Glyphs(r).Select(g => g.Text)).TrimEnd())];

    private static string Text() => string.Join('\n', Lines());

    /// <summary>마지막 입력 줄 — 접힌 줄은 이어서.</summary>
    private static string Prompt()
    {
        var lines = Lines().Where(l => l.Length > 0).ToList();
        var from = lines.FindLastIndex(l => l.StartsWith("root@pve1"));
        return from < 0 ? string.Empty : string.Concat(lines.Skip(from));
    }

    /// <summary>보이는 줄의 글자와 놓인 칸.</summary>
    private static List<(string Text, int Col)> Glyphs(int row)
    {
        var buffer = Terminal.Buffer;
        lock (buffer.Gate)
        {
            var cells = buffer.GetVisibleLine(row, Terminal.ScrollOffset).Cells;
            return [.. Enumerable.Range(0, cells.Length).Where(c => cells[c].Width != 0).Select(c => (char.ConvertFromUtf32(cells[c].Rune == 0 ? ' ' : cells[c].Rune), c))];
        }
    }

    /// <summary>보이는 글의 한 글자(처음에서 <paramref name="offset" /> 번째) 가운데 — 창 좌표.</summary>
    private static Point At(string text, int offset = 0)
    {
        for (var row = 0; row < Terminal.Buffer.Rows; row++)
        {
            var glyphs = Glyphs(row);
            var index = string.Concat(glyphs.Select(g => g.Text)).IndexOf(text, StringComparison.Ordinal);
            if (index < 0) continue;

            var cell = Terminal.CellSize;
            return OnTerminal(new Point(6 + cell.Width * (glyphs[index + offset].Col + 0.5), 4 + cell.Height * (row + 0.5)));
        }

        throw new InvalidOperationException($"터미널에 '{text}' 이(가) 없습니다:\n{Text()}");
    }

    private static Point OnTerminal(Point p) => Terminal.TranslatePoint(p, _c.Window)!.Value;

    private static Rect RectOf(Control control) => new(control.TranslatePoint(default, _c.Window)!.Value, control.Bounds.Size);

    // ------------------------------------------------------------------ 마우스·키

    private static void Drag(Point from, Point to, int clicks = 1, RawInputModifiers held = RawInputModifiers.None)
    {
        _c.Pump(600); // 앞서 누른 것과 이어져 두 번 누른 것이 되지 않게
        for (var i = 1; i < clicks; i++)
        {
            _c.Window.MouseDown(from, MouseButton.Left, held);
            _c.Window.MouseUp(from, MouseButton.Left, held);
        }

        _c.Window.MouseDown(from, MouseButton.Left, held);
        for (var step = 1; step <= 4; step++) _c.Window.MouseMove(from + (to - from) * (step / 4.0), held | RawInputModifiers.LeftMouseButton);
        _c.Window.MouseUp(to, MouseButton.Left, held);
        _c.Pump(100);
    }

    private static void LeftClick(Point at, RawInputModifiers held = RawInputModifiers.None)
    {
        _c.Pump(600);
        _c.Window.MouseMove(at, held);
        _c.Window.MouseDown(at, MouseButton.Left, held);
        _c.Window.MouseUp(at, MouseButton.Left, held);
        _c.Pump(100);
    }

    private static void Press(Point at, MouseButton button)
    {
        _c.Window.MouseMove(at);
        _c.Window.MouseDown(at, button);
        _c.Window.MouseUp(at, button);
        _c.Pump(100);
    }

    /// <summary>누르고 그 포인터를 돌려준다 — 시스템이 빼앗아 가는 것을 흉내 낼 때.</summary>
    private static IPointer PointerOf(Action press)
    {
        IPointer? pointer = null;
        void Watch(object? sender, PointerPressedEventArgs e) => pointer = e.Pointer;
        Terminal.AddHandler(InputElement.PointerPressedEvent, Watch, handledEventsToo: true);
        press();
        _c.Pump(50);
        Terminal.RemoveHandler(InputElement.PointerPressedEvent, Watch);
        return pointer!;
    }

    private static void Key(Key key, RawInputModifiers modifiers)
    {
        _c.Window.KeyPress(key, modifiers, PhysicalKey.None, null);
        _c.Window.KeyRelease(key, modifiers, PhysicalKey.None, null);
        _c.Pump(100);
    }

    /// <summary>누른 키를 앱이 처리했는지 — 처리하지 않은 것만 글자가 되거나 창(Alt+F4)으로 간다.</summary>
    private static bool Handled(Key key, RawInputModifiers modifiers)
    {
        var handled = false;
        EventHandler<KeyEventArgs> watch = (_, e) => handled = e.Handled;
        _c.Window.AddHandler(InputElement.KeyDownEvent, watch, Avalonia.Interactivity.RoutingStrategies.Bubble, handledEventsToo: true);
        Key(key, modifiers);
        _c.Window.RemoveHandler(InputElement.KeyDownEvent, watch);
        return handled;
    }

    /// <summary>터미널을 다시 누르지 않아도 치는 글이 셸로 가는지.</summary>
    private static void TypeOn(string name)
    {
        _c.Window.KeyTextInput("abc");
        _c.WaitFor(() => Prompt().EndsWith("abc"), 2000);
        _c.Check(name, "셸에 들어감", Prompt(), Prompt().EndsWith("# abc"));
        ClearLine();
    }

    private static void ClearLine()
    {
        Key(Avalonia.Input.Key.U, RawInputModifiers.Control);
        Until(() => Prompt().EndsWith('#'));
    }

    private static string MenuText()
    {
        var more = Visible<Button>(_c).Last(b => b.Flyout is MenuFlyout && (LabelOf(b) == L.T("Common_More") || ToolTip.GetTip(b) as string == L.T("Common_More")));
        return string.Join(" / ", ((MenuFlyout)more.Flyout!).Items.OfType<MenuItem>().Where(i => i.IsVisible).Select(i => i.Header));
    }

    // ------------------------------------------------------------------ 손가락

    /// <summary>떠 있는 막대의 단추들 — 없으면 빈 목록.</summary>
    private static List<Button> Bar() =>
        [.. Terminal.Children.OfType<Canvas>().Single().GetVisualDescendants().OfType<Button>().Where(b => b.IsEffectivelyVisible)];

    private static void Hold(Point at)
    {
        var touch = _c.Window.TouchBegin(at);
        _c.Pump(700);
        _c.Window.TouchEnd(touch, at);
        _c.Pump(200);
    }

    private static void Tap(Point at)
    {
        var touch = _c.Window.TouchBegin(at);
        _c.Pump(50);
        _c.Window.TouchEnd(touch, at);
        _c.Pump(200);
    }

    private static void Tap(Control control) => Tap(RectOf(control).Center);

    private static void Swipe(Point from, Point to, int steps)
    {
        var touch = _c.Window.TouchBegin(from);
        for (var step = 1; step <= steps; step++)
        {
            _c.Pump(15);
            _c.Window.TouchMove(touch, from + (to - from) * ((double)step / steps));
        }

        _c.Window.TouchEnd(touch, to);
        _c.Pump(20);
    }

    /// <summary>늦게 답하는 클립보드.</summary>
    private sealed class LateText(string text) : IAsyncDataTransfer, IAsyncDataTransferItem
    {
        public IReadOnlyList<DataFormat> Formats { get; } = [DataFormat.Text];

        public IReadOnlyList<IAsyncDataTransferItem> Items => [this];

        public async Task<object?> TryGetRawAsync(DataFormat format)
        {
            await Task.Delay(700);
            return text;
        }

        public void Dispose()
        {
        }
    }

    /// <summary>다른 프로그램이 잡고 있는 클립보드.</summary>
    public class BusyClipboard : DispatchProxy
    {
        protected override object? Invoke(MethodInfo? method, object?[]? args) => throw new TimeoutException();
    }

    private static string Log()
    {
        using var stream = new FileStream(_log, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }
}
