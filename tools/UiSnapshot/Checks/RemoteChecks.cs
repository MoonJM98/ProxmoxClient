using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Media.Imaging;
using Avalonia.VisualTree;
using ProxmoxClient.Core.Vnc;
using ProxmoxClient.UI.Localization;
using ProxmoxClient.UI.Platform;
using ProxmoxClient.UI.Services;
using ProxmoxClient.UI.ViewModels;
using ProxmoxClient.UI.Views;
using ProxmoxClient.UI.Views.Console;

namespace UiSnapshot.Checks;

/// <summary>
///     원격 콘솔의 클립보드·키 입력으로 넣기·파일 올리기·끌기 — PC 는 콘솔 창, 휴대폰·태블릿은 페이지에서.
///     가짜 게스트(FakePve/vnc.py)가 받은 글과 키를 들려준다. 키보드 큐가 진짜처럼 좁아 한꺼번에 보내면 빠진다.
/// </summary>
public static partial class RemoteChecks
{
    private static CheckContext _c = null!;
    private static string _out = string.Empty, _log = string.Empty;

    /// <summary>지금 보는 콘솔 — PC 는 콘솔 창, 휴대폰·태블릿은 앱 창.</summary>
    private static Window _window = null!;

    private static ConsolePage _page = null!;

    public static async Task RunAsync(CheckContext c)
    {
        _c = c;
        var args = Environment.GetCommandLineArgs();
        _out = args[Array.IndexOf(args, "--out") + 1];
        _log = args[Array.IndexOf(args, "--serverlog") + 1];
        if (PlatformInfo.IsTouch) await TouchAsync();
        else await WindowAsync();
    }

    // ------------------------------------------------------------- 콘솔

    private static ConsoleViewModel Vm => (ConsoleViewModel)_page.DataContext!;

    private static VncSurface Surface => _page.GetVisualDescendants().OfType<VncSurface>().Single();

    private static async Task ReconnectAsync()
    {
        await _c.Wait(Vm.ReconnectAsync());
        Until(() => Vm.IsConnected && Vm.Clipboard.IsCompleted);
        _c.Pump(500);
    }

    private static Task SetAsync(Func<ConsoleSettings, ConsoleSettings> change) => _c.Wait(new ConsoleSettingsStore().UpdateAsync(change));

    // ------------------------------------------------------------- 가짜 게스트

    private sealed record Guest(string Got, int Count, string Typed, int Dropped, string Held);

    private static Guest Ask(string action = "", int vmid = 100)
    {
        var read = _c.Session.Api.GetTableAsync($"__fake/vnc-guest?vmid={vmid}{action}");
        _c.WaitFor(() => read.IsCompleted);
        var row = read.Result.Single();
        return new Guest(row["got"], int.Parse(row["count"]), row["typed"], int.Parse(row["dropped"]), row["held"]);
    }

    private static Guest Clear(int vmid = 100) => Ask("&clear=1", vmid);

    /// <summary>게스트에서 글을 복사했다.</summary>
    private static void CopyInGuest(string text, int vmid = 100)
    {
        Ask($"&copy={Uri.EscapeDataString(text)}", vmid);
        _c.Pump(600);
    }

    /// <summary>키 입력으로 넣기가 끝날 때까지 — 게스트가 받은 것.</summary>
    private static Guest Typed()
    {
        _c.Pump(100);
        _c.WaitFor(() => !_page.IsTyping, 60000);
        _c.Pump(200);
        return Ask();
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
        return [.. text.Split('\n').Where(l => l.StartsWith(prefix, StringComparison.Ordinal))];
    }

    private static string Keys() => string.Join(" ", ServerLog("RFB qkey")
        .Select(l => (l.Contains("down=1") ? "↓" : "↑") + l.Split("keycode=")[^1].Trim()));

    /// <summary>받은 포인터 이벤트 — "단추@x,y" 로, 같은 단추로 옮긴 것은 처음과 끝만.</summary>
    private static string Pointers()
    {
        var events = ServerLog("RFB pointer").Select(l => l.Split(' ')).Select(p => (Mask: p[2][5..], At: $"{p[3][2..]},{p[4][2..]}")).ToList();
        return string.Join(" ", events.Where((e, i) => i == 0 || i == events.Count - 1 || events[i - 1].Mask != e.Mask || events[i + 1].Mask != e.Mask)
            .Select(e => $"{e.Mask}@{e.At}"));
    }

    /// <summary>단추가 바뀐 차례만.</summary>
    private static string Masks(string pointers) => string.Join(" ", pointers.Split(' ').Select(p => p.Split('@')[0])
        .Aggregate(new List<string>(), (all, mask) =>
        {
            if (all.LastOrDefault() != mask) all.Add(mask);
            return all;
        }));

    // ------------------------------------------------------------- 이 기기

    private static IClipboard Clipboard => _window.Clipboard!;

    private static string DeviceText()
    {
        var read = Clipboard.TryGetTextAsync();
        _c.WaitFor(() => read.IsCompleted);
        return read.Result ?? "(없음)";
    }

    private static Bitmap Picture()
    {
        var picture = new RenderTargetBitmap(new PixelSize(240, 120));
        using var context = picture.CreateDrawingContext();
        context.FillRectangle(Avalonia.Media.Brushes.SteelBlue, new Rect(0, 0, 240, 120));
        return picture;
    }

    private static string Toast => AppServices.Dialogs.ToastText ?? "(없음)";

    // ------------------------------------------------------------- 화면

    private static void Until(Func<bool> condition) => _c.WaitFor(condition, 10000);

    private static void Shot(string name) =>
        _window.CaptureRenderedFrame()!.Save(Path.Combine(_out, $"{name}.png"), PngBitmapEncoderOptions.Default);

    /// <summary>원격 화면 아래의 띠 — 없으면 null.</summary>
    private static Control? Note => _page.GetVisualDescendants().OfType<Border>().FirstOrDefault(b => b.GetType().Name == "ConsoleNote" && b.IsVisible);

    private static string NoteText => Note is { } note ? TextOf(note) : "(없음)";

    private static string TextOf(Control control) => string.Join(" | ", control.GetVisualDescendants().OfType<TextBlock>()
        .Where(t => t.IsEffectivelyVisible && !string.IsNullOrEmpty(t.Text)).Select(t => t.Text));

    private static string DialogText() => DialogLayer.IsOpenIn(_window) ? TextOf(_window.GetVisualDescendants().OfType<DialogLayer>().Single()) : "(없음)";

    private static Button ButtonIn(Control root, string label) =>
        root.GetVisualDescendants().OfType<Button>().First(b => b.IsEffectivelyVisible && b.Content as string == label);

    private static void Answer(string labelKey)
    {
        _c.WaitFor(() => DialogLayer.IsOpenIn(_window));
        _c.Pump(200);
        Click(ButtonIn(_window.GetVisualDescendants().OfType<DialogLayer>().Single(), L.T(labelKey)));
    }

    private static void ClickNote(string labelKey) => Click(ButtonIn(Note!, L.T(labelKey)));

    /// <summary>PC 는 마우스, 휴대폰·태블릿은 손가락으로 누른다.</summary>
    private static void Click(Control control)
    {
        var top = TopLevel.GetTopLevel(control)!;
        var at = control.TranslatePoint(new Point(control.Bounds.Width / 2, control.Bounds.Height / 2), top)!.Value;
        if (PlatformInfo.IsTouch)
        {
            var touch = top.TouchBegin(at, RawInputModifiers.None);
            _c.Pump(30);
            top.TouchEnd(touch, at, RawInputModifiers.None);
        }
        else
        {
            top.MouseMove(at);
            top.MouseDown(at, MouseButton.Left);
            top.MouseUp(at, MouseButton.Left);
        }

        _c.Pump(300);
    }

    private static List<MenuItem> OpenMenu(string buttonKey, string? shot = null)
    {
        var owner = ButtonIn(_page, L.T(buttonKey));
        Click(owner);
        var items = ((MenuFlyout)owner.Flyout!).Items.OfType<MenuItem>().ToList();
        if (shot is not null)
            TopLevel.GetTopLevel(items.First(i => i.IsVisible))!.CaptureRenderedFrame()!.Save(Path.Combine(_out, $"{shot}.png"), PngBitmapEncoderOptions.Default);
        return items;
    }

    private static void CloseMenu(string buttonKey)
    {
        ButtonIn(_page, L.T(buttonKey)).Flyout!.Hide();
        _c.Pump(200);
    }

    private static void Pick(string buttonKey, string itemKey, string? shot = null)
    {
        Click(OpenMenu(buttonKey, shot).First(i => i.Header as string == L.T(itemKey)));
        _c.Pump(300);
    }

    private static void Pick(string itemKey, string? shot = null) => Pick("Con_Clipboard", itemKey, shot);

    /// <summary>끌어다 놓기 — 놓기 직전 화면을 저장한다. 돌려주는 것은 원본이 받는 답.</summary>
    private static DragDropEffects Drop(IDataTransfer data, string? shot = null) => Screen.Drop(_c, Surface, data, () =>
    {
        if (shot is not null) Shot(shot);
    });

    /// <summary>게스트에서 Ctrl+V — 보낸 키.</summary>
    private static string PressPaste()
    {
        ServerLog("RFB");
        _window.KeyPress(Key.LeftCtrl, RawInputModifiers.Control, PhysicalKey.ControlLeft, null);
        _window.KeyPress(Key.V, RawInputModifiers.Control, PhysicalKey.V, null);
        _window.KeyRelease(Key.V, RawInputModifiers.Control, PhysicalKey.V, null);
        _window.KeyRelease(Key.LeftCtrl, RawInputModifiers.None, PhysicalKey.ControlLeft, null);
        return Keys();
    }

    private static DataTransfer TextData(string text)
    {
        var data = new DataTransfer();
        data.Add(DataTransferItem.CreateText(text));
        return data;
    }

    private static object Impl(Window window) => typeof(TopLevel)
        .GetProperty("PlatformImpl", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)!.GetValue(window)!;

    /// <summary>창을 오간다 — 헤드리스 창은 다른 창이 앞으로 와도 저절로 물러나지 않는다.</summary>
    private static void Switch(Window from, Window to, int wait = 600)
    {
        var impl = Impl(from);
        ((Action?)impl.GetType().GetProperty("Deactivated")!.GetValue(impl))?.Invoke();
        to.Activate();
        _c.Pump(wait);
    }
}
