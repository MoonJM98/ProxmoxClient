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
using ProxmoxClient.Core.Files;
using ProxmoxClient.Core.Models;
using ProxmoxClient.Core.Vnc;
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
        await OfflineAsync();
        await ContainerAsync();
        await VirtualMachineAsync();
        await SharedFolderAsync();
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
        Type(_c, Field(_c, "Transfer_Folder"), "~/그림");
        Click(_c, "Transfer_Send");
        Until(() => SheetErrors(_c).Count > 0);
        _c.Shot("uploads-node-folder");
        _c.Check("셸에서 하듯 적은 폴더", "전체 경로를 적으라고 알린다", SheetError(_c), SheetError(_c) == L.T("Transfer_FullPath", "/tmp"));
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

        // 그림이 있다고 하면서 내주지 않는다 — 복사한 앱이 읽을 권한을 주지 않은 Android
        var locked = new DataTransfer();
        locked.Add(DataTransferItem.Create<Bitmap>(DataFormat.Bitmap, () => null));
        await Clipboard.SetDataAsync(locked);
        before = Log().Length;
        Key(Avalonia.Input.Key.V, RawInputModifiers.Alt);
        Until(() => AppServices.Dialogs.ToastText is not null);
        _c.Check("읽지 못하는 그림", "까닭을 알리고 아무것도 보내지 않음", $"{AppServices.Dialogs.ToastText} · 보냄 '{Log()[before..].Trim()}'",
            AppServices.Dialogs.ToastText == L.T("Common_PictureUnreadable") && !Log()[before..].Contains("input"));

        await DropAsync(folder);
        await CancelAsync(folder);
        BrokenFiles();
        await LeaveAsync();
    }

    private static async Task DropAsync(string folder)
    {
        var source = Path.Combine(Path.GetTempPath(), $"fakepve-drop-{_c.Port}");
        var inner = Directory.CreateDirectory(Path.Combine(source, "dist")).FullName;
        string[] names = ["it's.txt", "보고서 1.pdf"];
        foreach (var name in names) File.WriteAllText(Path.Combine(source, name), name);

        var hint = L.T("Transfer_Drop", L.T("Transfer_Node", "pve1"));
        Drop(await DraggedAsync([.. names.Select(n => Path.Combine(source, n))]), () =>
        {
            _c.Check("끌어온 동안", hint, "안내", Shows(_c, hint));
            _c.Shot("uploads-drop");
        });
        Until(() => LastLine().Contains("pdf"));
        var expected = $"'{folder}/it'\\''s.txt' '{folder}/보고서 1.pdf'";
        _c.Check("끌어다 놓기", expected, Joined(), Joined().EndsWith(expected));
        _c.Check("놓은 파일", "두 파일이 그대로 올라감", string.Join(", ", names.Select(n => File.Exists($"{folder}/{n}"))),
            names.All(n => File.Exists($"{folder}/{n}") && File.ReadAllText($"{folder}/{n}") == n));
        ClearLine();

        // 폴더는 올리지 못한다 — 말없이 빼지 않고 알린다
        Dialogs.Toast("-");
        Drop(await DraggedAsync(inner));
        _c.Pump(500);
        _c.Check("폴더 놓기", L.T("Transfer_NoFolders"), $"{Dialogs.ToastText} · {Joined()}", Dialogs.ToastText == L.T("Transfer_NoFolders") && Joined().EndsWith('#'));
        Dialogs.Toast("-");
        Drop(await DraggedAsync(inner, Path.Combine(source, names[1])));
        Until(() => LastLine().Contains("pdf"));
        _c.Check("폴더와 파일 놓기", "파일은 올리고, 폴더는 못 올린다고 알린다", $"{Dialogs.ToastText} · {Joined()}",
            Dialogs.ToastText == L.T("Transfer_NoFolders") && Joined().EndsWith("-2.pdf'"));
        ClearLine();

        // 놓기 직전에 지워진 파일
        var gone = Path.Combine(source, "지운 것.txt");
        File.WriteAllText(gone, "1");
        var data = await DraggedAsync(gone);
        File.Delete(gone);
        Dialogs.Toast("-");
        Drop(data);
        _c.Pump(500);
        _c.Check("없어진 파일 놓기", "읽지 못했다고 알린다", $"{Dialogs.ToastText}", Dialogs.ToastText?.Contains("지운 것.txt") == true);
    }

    /// <summary>올리다 취소하면 서버에 받다 만 파일이 남지 않는다.</summary>
    private static async Task CancelAsync(string folder)
    {
        var big = Path.Combine(Path.GetTempPath(), $"fakepve-drop-{_c.Port}", "big.bin");
        File.WriteAllBytes(big, new byte[60_000_000]);
        var before = Directory.GetFiles(folder).Length;
        Drop(await DraggedAsync(big));
        Until(() => Directory.GetFiles(folder).Any(f => f.Contains(".pvc-up.") && new FileInfo(f).Length > 1_000_000));
        var receiving = Directory.GetFiles(folder).Length - before;
        _c.Shot("uploads-cancel");
        Dialogs.TryCancelBusy();
        Until(() => Directory.GetFiles(folder).Length == before);
        _c.Check("올리다 취소", "받다 만 파일이 남지 않음", $"받는 중 {receiving}개 → {Directory.GetFiles(folder).Length - before}개 · {Joined()}",
            receiving == 1 && Directory.GetFiles(folder).Length == before && Joined().EndsWith('#'));
        File.Delete(big);
    }

    /// <summary>고른 파일을 열거나 쓰지 못하면 까닭을 알린다 — 새면 앱이 꺼진다.</summary>
    private static void BrokenFiles()
    {
        BrokenPicker.Use(_c.Window);
        ClickMenu(_c, "Common_More", "Transfer_Pick");
        _c.Check("열지 못하는 파일", "까닭을 알린다", $"{Dialogs.ToastText}", Dialogs.ToastText == L.T("FormDialog_FileReadFailed", BrokenPicker.Reason));

        ClickMenu(_c, "Common_More", "Con_SaveOutput");
        _c.Check("쓰지 못하는 파일", "까닭을 알린다", $"{Dialogs.ToastText}", Dialogs.ToastText == L.T("Con_SaveFailed", BrokenPicker.Reason));

        // 다음부터 묻지 않기로 한 뒤, 크기까지 본 파일이 열리지 않게 됐다
        BrokenPicker.Use(_c.Window, opens: 2);
        ClickMenu(_c, "Common_More", "Transfer_Pick");
        Until(() => Dialogs.Sheet is not null);
        CheckBoxOf(_c, "Transfer_SkipAsking").IsChecked = true;
        Click(_c, "Transfer_Send");
        Until(() => LastLine().Contains("report"));
        ClearLine();
        BrokenPicker.Use(_c.Window, opens: 1);
        ClickMenu(_c, "Common_More", "Transfer_Pick");
        Until(() => Dialogs.Current is not null);
        _c.Check("올리다 열지 못함", "올리지 못한 까닭을 알린다", $"{Dialogs.Current?.Message}", Dialogs.Current?.Message.Contains(BrokenPicker.Reason) == true);
        Dialogs.HandleBack();
        _c.Pump(300);
    }

    /// <summary>묻는 창이 뜬 사이 터미널이 끊겼다 — 올린 곳을 알리고, 끊긴 화면에 붙여넣으면 끊겼다고 알린다.</summary>
    private static async Task OfflineAsync()
    {
        await OpenAsync(ConsoleTarget.ForNode("pve1"), "pve1 · 셸");
        var vm = (TerminalViewModel)_page.DataContext!;
        await Clipboard.SetBitmapAsync(Picture());
        Key(Avalonia.Input.Key.V, RawInputModifiers.Control);
        Until(() => Dialogs.Sheet is not null);
        _c.Fake("console_drop=" + Environment.TickCount64);
        Until(() => vm.CanReconnect);
        Click(_c, "Transfer_Send");
        Until(() => Dialogs.Sheet is null);
        _c.Pump(500);
        _c.Shot("uploads-offline");
        var told = Dialogs.Current?.Message ?? "없음";
        Dialogs.Current?.ConfirmCommand.Execute(null);
        _c.Pump(300);
        var copied = await Clipboard.TryGetTextAsync() ?? string.Empty;
        _c.Check("끊긴 뒤 올리기", "올린 곳을 보이고 경로를 복사할 수 있다", $"{told.ReplaceLineEndings(" ")} · 복사 '{copied}'",
            copied.StartsWith("/tmp/paste-") && told.Contains(copied) && Describe(copied) == "240x120");
        if (File.Exists(copied)) File.Delete(copied);

        await Clipboard.SetTextAsync("글");
        Dialogs.Toast("-");
        Key(Avalonia.Input.Key.V, RawInputModifiers.Control);
        _c.Pump(300);
        _c.Check("끊긴 화면에 붙여넣기", L.T("Term_NotConnected"), $"{Dialogs.ToastText}", Dialogs.ToastText == L.T("Term_NotConnected"));
        await LeaveAsync();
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

    /// <summary>
    ///     파일 화면에서 SMB 로 정해 둔 VM — 그 공유에 올리고, 공유 밖의 경로(이 컴퓨터의 폴더)는 받지 않는다. 리눅스에서는
    ///     UNC 경로가 지금 폴더 안의 이름이라, 그 이름의 폴더를 만들어 공유로 쓴다.
    /// </summary>
    private static async Task SharedFolderAsync()
    {
        const string share = @"\\127.0.0.1\share";
        const string local = @"C:\Users\Public\Downloads";
        var guest = Guest(_c, 100);
        Task UseShareAsync(string user) => _c.Wait(new ConsoleSettingsStore().UpdateAsync(s => s with
        {
            GuestFileConnections = new Dictionary<string, GuestFileConnection>(s.GuestFileConnections)
            {
                [GuestFileConnection.GuestKey(_c.Session.Api.Profile.Id, guest.Kind.ToString(), guest.VmId)] =
                    new GuestFileConnection().WithTransport(GuestFileTransport.Smb).WithRemote(GuestFileTransport.Smb,
                        new RemoteFileSettings { Host = "127.0.0.1", Share = "share", UserName = user })
            }
        }));
        var pc = Path.Combine(Path.GetTempPath(), $"fakepve-pc-{_c.Port}");
        if (Directory.Exists(pc)) Directory.Delete(pc, recursive: true);
        var old = Environment.CurrentDirectory;
        Environment.CurrentDirectory = Directory.CreateDirectory(pc).FullName;
        Directory.CreateDirectory(share);
        Directory.CreateDirectory(local);
        try
        {
            await OpenAsync(ConsoleTarget.ForGuest(guest.Node, guest.Kind, guest.VmId), "100", guest);
            await Clipboard.SetBitmapAsync(Picture());

            // 비밀번호부터 물어야 하는 곳
            await UseShareAsync("admin");
            Key(Avalonia.Input.Key.V, RawInputModifiers.Control);
            Until(() => Dialogs.Sheet is not null);
            _c.Pump(300);
            var password = Field(_c, "Remote_Password");
            var at = password.TranslatePoint(new Point(20, 10), _c.Window)!.Value;
            _c.Window.MouseDown(at, MouseButton.Left);
            _c.Window.MouseUp(at, MouseButton.Left);
            _c.Window.KeyTextInput("secret");
            _c.Shot("uploads-password");
            var typed = password.Text;
            Key(Avalonia.Input.Key.Escape, RawInputModifiers.None);
            Until(() => Dialogs.Sheet is null && !Dialogs.IsBusyVisible);
            _c.Pump(500);
            _c.Check("비밀번호를 묻는 곳", "연결 중 표시 위에서 받고, 취소하면 그만둔다", $"'{typed}' · 창 {Dialogs.Sheet is not null} · 터미널로 {_page.Terminal.IsInputFocused}",
                typed == "secret" && Dialogs.Sheet is null && _page.Terminal.IsInputFocused);

            await UseShareAsync("");
            Key(Avalonia.Input.Key.V, RawInputModifiers.Control);
            Until(() => Dialogs.Sheet is not null);
            _c.Pump(300);
            _c.Shot("uploads-share");
            _c.Check("SMB 로 정한 VM", $"올릴 폴더가 {share}", $"{Field(_c, "Transfer_Folder").Text}", Field(_c, "Transfer_Folder").Text == share);
            Type(_c, Field(_c, "Transfer_Folder"), local);
            Click(_c, "Transfer_Send");
            Until(() => Dialogs.Sheet is null || SheetErrors(_c).Count > 0);
            var refused = Dialogs.Sheet is null ? "올려 버림" : SheetError(_c);
            _c.Check("공유 밖의 폴더", "거절하고 이 컴퓨터에 쓰지 않는다", $"{refused} · {string.Join(", ", Directory.GetFiles(pc).Select(Path.GetFileName))}",
                refused.Contains(share) && Directory.GetFiles(pc).Length == 0);
            if (Dialogs.Sheet is not null)
            {
                Type(_c, Field(_c, "Transfer_Folder"), share);
                Click(_c, "Transfer_Send");
                Until(() => Dialogs.Sheet is null);
            }

            var files = Directory.GetFiles(pc).Select(Path.GetFileName).ToList();
            _c.Check("SMB 로 올린 그림", "공유 안", string.Join(", ", files), files is [{ } file] && file.StartsWith(share + @"\paste-"));
            ClearLine();
            await LeaveAsync();
        }
        finally
        {
            Environment.CurrentDirectory = old;
        }
    }

    // ------------------------------------------------------------------ 도우미

    private static DialogService Dialogs => AppServices.Dialogs;

    private static IClipboard Clipboard => _c.Window.Clipboard!;

    /// <summary>끌어온 파일·폴더.</summary>
    private static async Task<DataTransfer> DraggedAsync(params string[] paths)
    {
        var data = new DataTransfer();
        foreach (var path in paths)
        {
            var folder = _c.Window.StorageProvider.TryGetFolderFromPathAsync(path);
            await _c.Wait(folder);
            var file = _c.Window.StorageProvider.TryGetFileFromPathAsync(path);
            await _c.Wait(file);
            data.Add(DataTransferItem.CreateFile((IStorageItem?)folder.Result ?? file.Result!));
        }

        return data;
    }

    private static void Drop(IDataTransfer data, Action? over = null)
    {
        var at = _page.Terminal.TranslatePoint(new Point(120, 80), _c.Window)!.Value;
        _c.Window.DragDrop(at, RawDragEventType.DragEnter, data, DragDropEffects.Copy);
        _c.Window.DragDrop(at, RawDragEventType.DragOver, data, DragDropEffects.Copy);
        _c.Pump(200);
        over?.Invoke();
        _c.Window.DragDrop(at, RawDragEventType.Drop, data, DragDropEffects.Copy);
    }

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
