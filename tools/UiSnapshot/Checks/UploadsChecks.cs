using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Input.Raw;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Platform.Storage;
using Avalonia.VisualTree;
using ProxmoxClient.Core.Models;
using ProxmoxClient.UI.Localization;
using ProxmoxClient.UI.Services;
using ProxmoxClient.UI.ViewModels;
using ProxmoxClient.UI.Views.Terminal;
using static UiSnapshot.Checks.Screen;

namespace UiSnapshot.Checks;

/// <summary>
///     터미널에 그림·파일 넣기 — 붙여넣기(Ctrl+V·Alt+V)와 끌어다 놓기로 올리고 그곳의 경로가 입력 줄에 들어가는지.
///     가짜 서버가 진짜 bash 를 붙이므로 올린 파일을 이 컴퓨터에서 그대로 확인한다.
/// </summary>
public static class UploadsChecks
{
    private const string ContainerRoot = "/var/lib/lxc/200/rootfs";

    private static CheckContext _c = null!;
    private static TerminalPage _page = null!;
    private static string _log = string.Empty;

    public static async Task RunAsync(CheckContext c)
    {
        _c = c;
        var args = Environment.GetCommandLineArgs();
        _log = args[Array.IndexOf(args, "--serverlog") + 1];
        c.Fake("real_shell=1");
        await NodeAsync();
        await ContainerAsync();
        await VirtualMachineAsync();
        c.Fake("real_shell=0");
    }

    private static async Task NodeAsync()
    {
        await OpenAsync(ConsoleTarget.ForNode("pve1"), "pve1 · 셸");
        var folder = $"/tmp/fakepve-shell/home/올린 것-{_c.Port}";
        if (Directory.Exists(folder)) Directory.Delete(folder, recursive: true);
        Directory.CreateDirectory(folder);
        await RunAsync("cd ~; clear");

        await Clipboard.SetTextAsync("echo 붙여넣기");
        Key(Avalonia.Input.Key.V, RawInputModifiers.Control);
        Until(() => LastLine().EndsWith("# echo 붙여넣기"));
        _c.Check("Ctrl+V 글", "입력 줄에 글이 들어감", LastLine(), LastLine().EndsWith("# echo 붙여넣기"));
        ClearLine();

        // 글을 고른 채 Ctrl+C 는 복사 — 하던 명령을 끊지 않는다
        await RunAsync("echo 고른글");
        var row = Lines().FindIndex(l => l == "고른글");
        SelectAt(row);
        _c.Check("고르기", "고른글", _page.Terminal.GetSelectedText(), _page.Terminal.GetSelectedText() == "고른글");
        Key(Avalonia.Input.Key.C, RawInputModifiers.Control);
        _c.Pump(300);
        var copied = await Clipboard.TryGetTextAsync();
        _c.Check("고른 뒤 Ctrl+C", "복사하고 ^C 는 보내지 않음", $"{copied} · {(Screen().Contains("^C") ? "^C 있음" : "^C 없음")}",
            copied == "고른글" && !Screen().Contains("^C"));

        // 그림 — 무엇을 어디에 올리는지 묻고, 올린 뒤 경로가 들어간다
        await Clipboard.SetBitmapAsync(Picture());
        Key(Avalonia.Input.Key.V, RawInputModifiers.Control);
        Until(() => AppServices.Dialogs.Sheet is not null);
        _c.Pump(400);
        _c.Shot("uploads-node-sheet");
        _c.Check("Ctrl+V 그림", "받는 곳과 폴더를 묻는다", string.Join(" / ", TextBlocks(_c).Select(t => t.Text).Take(4)),
            Shows(_c, L.T("Transfer_To", L.T("Transfer_Node", "pve1"))) && Field(_c, "Transfer_Folder").Text == "/tmp");
        Type(_c, Field(_c, "Transfer_Folder"), folder);
        CheckBoxOf(_c, "Transfer_SkipAsking").IsChecked = true;
        Click(_c, "Transfer_Send");
        Until(() => LastLine().Contains(".png"));
        var file = Directory.GetFiles(folder).SingleOrDefault() ?? "없음";
        _c.Check("올린 그림", $"{folder} 에 PNG 하나", Describe(file), Describe(file) == "240x120");
        _c.Check("경로 넣기", "빈칸이 있는 경로는 따옴표로 감싸고 뒤에 한 칸", LastLine(), LastLine().EndsWith($"# '{file}'"));
        _c.Check("붙여넣기 신호", "경로를 괄호 붙여넣기로 한 번에", "서버 기록", Log().Contains($"\\x1b[200~'{file}' \\x1b[201~"));
        _c.Shot("uploads-node-path");
        ClearLine();

        // 다시 묻지 않기로 했다 — 같은 이름은 덮어쓰지 않는다
        Key(Avalonia.Input.Key.V, RawInputModifiers.Alt);
        Until(() => LastLine().Contains(".png"));
        _c.Check("Alt+V 그림", "묻지 않고 하나 더 올림", $"파일 {Directory.GetFiles(folder).Length}개", Directory.GetFiles(folder).Length == 2);
        ClearLine();

        // 그림이 없으면 Alt+V 는 원격 프로그램의 것
        await Clipboard.SetTextAsync("글");
        var before = Log().Length;
        Key(Avalonia.Input.Key.V, RawInputModifiers.Alt);
        _c.Pump(500);
        _c.Check("그림 없이 Alt+V", "ESC v 그대로", Log()[before..].Trim(), Log()[before..].Contains(@"input '\x1bv'"));

        await DropAsync(folder);
        await LeaveAsync();
    }

    private static async Task DropAsync(string folder)
    {
        var source = Path.Combine(Path.GetTempPath(), $"fakepve-drop-{_c.Port}");
        Directory.CreateDirectory(source);
        string[] names = ["it's.txt", "보고서 1.pdf"];
        var data = new DataTransfer();
        foreach (var name in names)
        {
            File.WriteAllText(Path.Combine(source, name), name);
            var file = _c.Window.StorageProvider.TryGetFileFromPathAsync(Path.Combine(source, name));
            await _c.Wait(file);
            data.Add(DataTransferItem.CreateFile(file.Result!));
        }

        var at = _page.Terminal.TranslatePoint(new Point(120, 80), _c.Window)!.Value;
        _c.Window.DragDrop(at, RawDragEventType.DragEnter, data, DragDropEffects.Copy);
        _c.Window.DragDrop(at, RawDragEventType.DragOver, data, DragDropEffects.Copy);
        _c.Pump(200);
        var hint = L.T("Transfer_Drop", L.T("Transfer_Node", "pve1"));
        _c.Check("끌어온 동안", hint, "안내", Shows(_c, hint));
        _c.Shot("uploads-drop");
        _c.Window.DragDrop(at, RawDragEventType.Drop, data, DragDropEffects.Copy);
        Until(() => LastLine().Contains("pdf"));
        var expected = $"'{folder}/it'\\''s.txt' '{folder}/보고서 1.pdf'";
        _c.Check("끌어다 놓기", expected, Joined(), Joined().EndsWith(expected));
        _c.Check("놓은 파일", "두 파일이 그대로 올라감", string.Join(", ", names.Select(n => File.Exists($"{folder}/{n}"))),
            names.All(n => File.Exists($"{folder}/{n}") && File.ReadAllText($"{folder}/{n}") == n));
        ClearLine();
    }

    /// <summary>CT — 컨테이너 안에서의 경로가 들어간다. 없는 폴더면 까닭을 보이고 고칠 수 있다.</summary>
    private static async Task ContainerAsync()
    {
        var guest = Guest(_c, 200);
        await OpenAsync(ConsoleTarget.ForGuest(guest.Node, guest.Kind, guest.VmId), "200", guest);
        await Clipboard.SetBitmapAsync(Picture());
        Key(Avalonia.Input.Key.V, RawInputModifiers.Control);
        Until(() => AppServices.Dialogs.Sheet is not null);
        Type(_c, Field(_c, "Transfer_Folder"), "/no-such-dir");
        Click(_c, "Transfer_Send");
        Until(() => SheetErrors(_c).Count > 0);
        _c.Check("없는 폴더", "창을 둔 채 까닭을 보임", SheetError(_c), SheetError(_c).Contains("no-such-dir"));
        var folder = $"/srv/www/{_c.Port}"; // 함께 도는 다른 기기의 검사와 같은 초의 이름이 겹치지 않게
        Directory.CreateDirectory(ContainerRoot + folder);
        Type(_c, Field(_c, "Transfer_Folder"), folder);
        Click(_c, "Transfer_Send");
        Until(() => LastLine().Contains($"{folder}/paste-"));
        var path = LastLine().Split("# ")[^1];
        _c.Check("CT 에 그림", "CT 안의 경로와 파일", $"{path} · {Describe(ContainerRoot + path)}", Describe(ContainerRoot + path) == "240x120");
        Directory.Delete(ContainerRoot + folder, true);
        ClearLine();
        await LeaveAsync();
    }

    /// <summary>VM 시리얼 터미널 — 게스트 에이전트로 올린다.</summary>
    private static async Task VirtualMachineAsync()
    {
        var guest = Guest(_c, 100);
        await OpenAsync(ConsoleTarget.ForGuest(guest.Node, guest.Kind, guest.VmId), "100", guest);
        await Clipboard.SetBitmapAsync(Picture());
        ClearRequests(_c);
        Key(Avalonia.Input.Key.V, RawInputModifiers.Control);
        Until(() => AppServices.Dialogs.Sheet is not null);
        Click(_c, "Transfer_Send");
        Until(() => LastLine().Contains("/tmp/paste-"));
        var sent = Requests(_c).Any(r => Text(r).Contains("iVBORw0KGgo")); // PNG 머리의 base64
        _c.Check("VM 에 그림", "에이전트로 그림을 보내고 경로를 넣음", $"{LastLine()} · 보냄 {sent}", LastLine().Contains("/tmp/paste-") && sent);
        ClearLine();
        await LeaveAsync();
    }

    // ------------------------------------------------------------------ 도우미

    private static IClipboard Clipboard => _c.Window.Clipboard!;

    private static async Task OpenAsync(ConsoleTarget target, string title, PveResource? guest = null)
    {
        var vm = new TerminalViewModel(_c.Session.Api, target, title, guest, _c.Session);
        await _c.Wait(AppServices.Navigator.PushAsync(vm));
        _page = (TerminalPage)_c.Nav.CurrentPage!;
        Until(() => LastLine().EndsWith('#'));
        _page.Terminal.FocusInput();
        _c.Pump(200);
    }

    private static async Task LeaveAsync()
    {
        await _c.Wait(AppServices.Navigator.PopAsync());
        _c.Pump(500);
    }

    private static async Task RunAsync(string command)
    {
        _page.Terminal.Send(command + "\r", false);
        _c.Pump(200);
        Until(() => LastLine().EndsWith('#'));
        await Task.CompletedTask;
    }

    private static void Key(Key key, RawInputModifiers modifiers)
    {
        _c.Window.KeyPress(key, modifiers, PhysicalKey.None, null);
        _c.Window.KeyRelease(key, modifiers, PhysicalKey.None, null);
        _c.Pump(100);
    }

    private static void ClearLine()
    {
        Key(Avalonia.Input.Key.U, RawInputModifiers.Control);
        Until(() => LastLine().EndsWith('#'));
    }

    /// <summary>그 줄의 첫 단어를 두 번 눌러 고른다.</summary>
    private static void SelectAt(int row)
    {
        var cell = _page.Terminal.CellSize;
        var at = _page.Terminal.TranslatePoint(new Point(6 + cell.Width * 1.5, 4 + cell.Height * (row + 0.5)), _c.Window)!.Value;
        for (var i = 0; i < 2; i++)
        {
            _c.Window.MouseDown(at, MouseButton.Left);
            _c.Window.MouseUp(at, MouseButton.Left);
        }

        _c.Pump(100);
    }

    private static void Until(Func<bool> condition) => _c.WaitFor(condition, 10000);

    private static List<string> Lines()
    {
        var buffer = _page.Terminal.Buffer;
        lock (buffer.Gate)
            return Enumerable.Range(0, buffer.Rows).Select(r => string.Concat(buffer.GetVisibleLine(r, 0).Cells.Where(c => c.Width != 0)
                .Select(c => char.ConvertFromUtf32(c.Rune == 0 ? ' ' : c.Rune))).TrimEnd()).ToList();
    }

    private static string Screen() => string.Join('\n', Lines());

    private static string LastLine() => Joined();

    /// <summary>마지막 입력 줄 — 화면 폭을 넘어 접힌 줄은 이어 붙인다.</summary>
    private static string Joined()
    {
        var lines = Lines().Where(l => l.Length > 0).ToList();
        var from = lines.FindLastIndex(l => l.StartsWith("root@pve1"));
        return from < 0 ? string.Empty : string.Concat(lines.Skip(from));
    }

    private static string Log()
    {
        using var stream = new FileStream(_log, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

    private static Bitmap Picture()
    {
        var picture = new RenderTargetBitmap(new PixelSize(240, 120));
        using var context = picture.CreateDrawingContext();
        context.FillRectangle(Avalonia.Media.Brushes.SteelBlue, new Rect(0, 0, 240, 120));
        context.FillRectangle(Avalonia.Media.Brushes.Gold, new Rect(20, 20, 80, 80));
        return picture;
    }

    private static string Describe(string file)
    {
        if (!File.Exists(file)) return $"{file} 없음";

        using var picture = new Bitmap(file);
        return $"{picture.PixelSize.Width}x{picture.PixelSize.Height}";
    }
}
