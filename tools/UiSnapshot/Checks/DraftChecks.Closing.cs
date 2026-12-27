using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using ProxmoxClient.Core.Vnc;
using ProxmoxClient.UI.Localization;
using ProxmoxClient.UI.Services;
using ProxmoxClient.UI.ViewModels;
using ProxmoxClient.UI.Views;
using ProxmoxClient.UI.Views.Console;
using ProxmoxClient.UI.Views.Controls;
using ProxmoxClient.UI.Views.Files;
using ProxmoxClient.UI.Views.Shared;
using ProxmoxClient.UI.Views.Storage;
using ProxmoxClient.UI.Views.Terminal;
using static UiSnapshot.Checks.Screen;

namespace UiSnapshot.Checks;

public static partial class DraftChecks
{
    private const string Iso = "proxmox-ve_9.0-1.iso";

    private static DialogService Dialogs => AppServices.Dialogs;

    private static async Task ClosingAsync(CheckContext c)
    {
        ConsoleWindows.IsEnabled = true;
        ConsoleWindows.FollowMain(c.Window); // 앱에서는 App 이 건다
        var home = c.Nav.CurrentPage;

        await OpenNodeAsync(c, "pve1", "NodeTab_Hosts");
        c.WaitFor(() => Hosts(c).Text?.Length > 0);
        c.Pump(300);
        c.Check("잃을 것이 없는 메인 창 닫기", "묻지 않는다", Asked(), Closes(c, c.Window) && Asked().Length == 0);

        var page = $"{c.Nav.CurrentPage!.Header}";
        var text = Hosts(c).Text + "10.0.0.9 nas";
        Type(c, Hosts(c), text);
        var held = !Closes(c, c.Window);
        c.Shot("close-unsaved");
        c.Check("고친 글이 있는 메인 창 닫기", "어느 화면인지 알리고 묻는다", Asked(), held && Asked().Contains($"• {page}"));
        Dialogs.HandleBack();
        c.Pump(300);
        c.Check("그 물음에서 취소", "글이 남는다", Hosts(c).Text!, Hosts(c).Text == text);

        await UnsavedAsync(c);

        // 메인 창에서 올리는 중 — 콘솔 창은 VNC 하나
        await c.Wait(ConsoleLauncher.OpenAsync(c.Session, Guest(c, 100), ConsoleProtocol.Vnc));
        var vnc = Connected(c);
        DialogLayer.BringToFront(c.Window);
        var upload = StartUpload(c);
        held = !Closes(c, vnc, WindowCloseReason.ApplicationShutdown);
        c.Check("앱 끝내기(⌘Q)", "메인 창이 묻는 동안 콘솔 창도 닫히지 않는다", $"막음 {held}", held);

        await c.Wait(ConsoleLauncher.OpenNodeShellAsync(c.Session.Api, "pve1"));
        var shell = Connected(c);
        held = !Closes(c, c.Window) && !Closes(c, c.Window); // 답하기 전에 거듭 누른다
        c.Shot("close-all");
        var asked = Asked();
        c.Check("올리는 중 · 고친 글 · 연결된 터미널", "한 창에 함께 적는다", asked.ReplaceLineEndings(" "),
            held && asked.Contains($"• {Iso}") && asked.Contains($"• {page}") && asked.Contains($"• {shell.Title}"));
        Dialogs.HandleBack();
        c.Pump(500);
        c.Check("그 물음에서 취소", "다시 묻지 않고, 올리던 것은 이어진다", $"{Asked()} · 창 {Dialogs.Sheet?.GetType().Name}", Asked().Length == 0 && Dialogs.Sheet is UploadSheet && !upload.IsCompleted);
        Click(c, "Common_Cancel");
        c.WaitFor(() => upload.IsCompleted);
        ConsoleWindows.CloseAll();
        c.Pump(300);
        await HomeAsync(c, home);

        c.Fake("real_shell=1");
        await ConsoleUploadsAsync(c);
        c.Fake("real_shell=0");

        upload = StartUpload(c);
        if (Closes(c, c.Window)) return; // 묻지 않았다 — 위에서 이미 실패했다

        Answer(c, c.Window, "Common_Close");
        c.WaitFor(() => !c.Window.IsVisible);
        c.Check("[닫기]", "올리던 것을 멈추고 앱이 끝난다", $"보임 {c.Window.IsVisible} · {(upload.IsCompleted ? upload.Result : "올리는 중")}",
            !c.Window.IsVisible && upload.IsCompleted && upload.Result == L.T("StorageUpload_Cancelled"));
    }

    /// <summary>적던 만들기 화면과 그 위의 입력 창 — 하나씩 묻지 않고 함께 적는다.</summary>
    private static async Task UnsavedAsync(CheckContext c)
    {
        var under = c.Nav.CurrentPage;
        await GuestChecks.OpenWizardAsync(c, "create-vm");
        Type(c, Field(c, "Table_Name"), "web-03");
        Following(c);
        Type(c, Field(c, "Table_Name"), "mine");
        PickItem(c, "Table_Type", "b");
        var held = !Closes(c, c.Window);
        c.Shot("close-drafts");
        var asked = Asked();
        c.Check("만들던 VM 과 적던 입력 창", "함께 적는다", asked.ReplaceLineEndings(" "), held && asked.Contains($"• {L.T("Wz_CreateVm")}") && asked.Contains("• 따라 바뀌는 칸"));
        Dialogs.HandleBack();
        c.Pump(300);
        Click(c, "Common_Cancel");
        var left = AppServices.Navigator.PopAsync();
        Confirm(c);
        await c.Wait(left);
        c.WaitFor(() => c.Nav.CurrentPage == under);
    }

    /// <summary>콘솔 창에서 올리는 중에 그 창을 닫는다 — 묻는 창, 진행 표시, 파일 화면.</summary>
    private static async Task ConsoleUploadsAsync(CheckContext c)
    {
        var folder = $"/tmp/fakepve-shell/home/닫기-{c.Port}";
        if (Directory.Exists(folder)) Directory.Delete(folder, recursive: true);
        Directory.CreateDirectory(folder);

        await c.Wait(ConsoleLauncher.OpenNodeShellAsync(c.Session.Api, "pve1"));
        var shell = Connected(c);
        c.Pump(1000);
        await DropAsync(c, shell);
        SendTo(c, folder);
        c.WaitFor(() => Received(folder) > 1_000_000);
        var held = !Closes(c, shell);
        c.Pump(300);
        shell.SaveFrame(Out("close-console-sheet"));
        c.Check("올리는 창이 떠 있는 콘솔 창 닫기", "그 창에서 묻는다", $"{Asked().ReplaceLineEndings(" ")}",
            held && DialogLayer.IsOpenIn(shell) && Asked().Contains("• big.bin"));
        Dialogs.Current?.CancelCommand.Execute(null);
        Until(c, () => !Dialogs.IsSheetOpen);
        c.Check("그 물음에서 취소", "마저 올린다", string.Join(", ", Directory.GetFiles(folder).Select(Path.GetFileName)), Received(folder) == Big);

        // 다시 묻지 않기로 했다 — 진행 표시만 뜬다
        await DropAsync(c, shell);
        c.WaitFor(() => Directory.GetFiles(folder).Length > 1 && Dialogs.IsBusyVisible);
        held = !Closes(c, shell);
        c.Pump(300);
        shell.SaveFrame(Out("close-console-busy"));
        var asked = Asked();
        c.Check("올리는 중인 터미널 창 닫기", "멈추는 파일과 끊기는 셸을 함께 적는다", asked.ReplaceLineEndings(" "),
            held && asked.Contains("• big.bin") && asked.Contains(L.T("Con_LeaveShell", shell.Title!)));
        Answer(c, shell, "MainWindow_02");
        c.WaitFor(() => ConsoleWindows.All.Count == 0 && Directory.GetFiles(folder).Length == 1); // 서버가 받던 셸을 정리하는 데 조금 걸린다
        c.Pump(1000);
        c.Shot("close-console-after");
        c.Check("[연결 끊기]", "올리기를 멈추고 닫힌다. 받다 만 파일도, 메인 창에 뜨는 것도 없다",
            $"창 {ConsoleWindows.All.Count}개 · {string.Join(", ", new DirectoryInfo(folder).GetFiles().Select(f => $"{f.Name} {f.Length}"))} · {Asked()}",
            ConsoleWindows.All.Count == 0 && Directory.GetFiles(folder).Length == 1 && Asked().Length == 0 && !Dialogs.IsSheetOpen && !Dialogs.IsBusyVisible);

        // VNC 창 — 셸이 없어 파일만 묻는다
        await c.Wait(ConsoleLauncher.OpenAsync(c.Session, Guest(c, 100), ConsoleProtocol.Vnc));
        var vnc = Connected(c);
        await DropAsync(c, vnc);
        SendTo(c, "/tmp");
        c.Pump(700);
        held = !Closes(c, vnc);
        c.Pump(300);
        vnc.SaveFrame(Out("close-vnc"));
        c.Check("올리는 중인 VNC 창 닫기", "묻는다", Asked().ReplaceLineEndings(" "), held && Asked().Contains("• big.bin"));
        Answer(c, vnc, "Common_Close");
        c.WaitFor(() => ConsoleWindows.All.Count == 0);
        c.Pump(1500);
        c.Check("그 물음에서 [닫기]", "닫히고, 메인 창에 뜨는 것이 없다", $"창 {ConsoleWindows.All.Count}개 · {Asked()} · 시트 {Dialogs.IsSheetOpen}",
            ConsoleWindows.All.Count == 0 && Asked().Length == 0 && !Dialogs.IsSheetOpen);
        Directory.Delete(folder, recursive: true);

        // 그 창에서 연 파일 화면
        const string root = "/var/lib/lxc/200/rootfs";
        var before = Directory.GetFiles(root).Length;
        await c.Wait(ConsoleLauncher.OpenGuestAsync(c.Session, Guest(c, 200)));
        shell = Connected(c);
        c.Pump(1000);
        var more = shell.GetVisualDescendants().OfType<Button>().Last(b => b.Flyout is MenuFlyout && LabelOf(b) == L.T("Common_More"));
        ((MenuFlyout)more.Flyout!).Items.OfType<MenuItem>().First(i => i.Header as string == L.T("Term_Files")).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        Confirm(c); // 컨테이너를 읽어도 되는지
        c.Pump(3000);
        await DropAsync(c, shell);
        Confirm(c);
        c.WaitFor(() => Directory.GetFiles(root).Length > before);
        var receiving = Directory.GetFiles(root).Length - before;
        held = !Closes(c, shell);
        shell.SaveFrame(Out("close-files"));
        c.Check("파일 화면에서 올리는 중인 창 닫기", "묻는다", Asked().ReplaceLineEndings(" "), held && Asked().Contains("• big.bin"));
        Answer(c, shell, "MainWindow_02");
        c.WaitFor(() => ConsoleWindows.All.Count == 0 && Directory.GetFiles(root).Length == before);
        c.Check("그 물음에서 [연결 끊기]", "올리기를 멈추고 닫힌다", $"창 {ConsoleWindows.All.Count}개 · 받다 만 파일 {receiving} → {Directory.GetFiles(root).Length - before}개",
            ConsoleWindows.All.Count == 0 && receiving == 1 && Directory.GetFiles(root).Length == before);
    }

    private const int Big = 60_000_000;

    private static long Received(string folder) => Directory.GetFiles(folder).Sum(file => new FileInfo(file).Length);

    /// <summary>콘솔 창에 큰 파일을 놓는다.</summary>
    private static async Task DropAsync(CheckContext c, ConsoleWindow window)
    {
        var data = await DraggedAsync(c, "big.bin");
        File.WriteAllBytes(Path.Combine(AppServices.ProfilesDirectory!, "drag", "big.bin"), new byte[Big]);
        Drop(c, window.GetVisualDescendants().OfType<Control>().First(x => x is TerminalView or VncSurface or GuestFilesPanel && x.IsEffectivelyVisible), data);
    }

    /// <summary>묻는 창에서 다음부터 묻지 않기로 하고 올린다.</summary>
    private static void SendTo(CheckContext c, string folder)
    {
        c.WaitFor(() => Dialogs.IsSheetOpen);
        Field(c, "Transfer_Folder").Text = folder;
        CheckBoxOf(c, "Transfer_SkipAsking").IsChecked = true;
        SubmitButton().RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        c.Pump(100);
    }

    private static Task<string?> StartUpload(CheckContext c)
    {
        var upload = UploadSheet.ShowAsync(new UploadTarget(c.Session.Api, "pve1", "local", "iso"),
            new UploadFile(Iso, 4 << 20, () => Task.FromResult<Stream>(new SlowFile(4 << 20))));
        c.WaitFor(() => Dialogs.IsSheetOpen);
        Submit(c);
        c.Pump(700);
        return upload;
    }

    private static TextBox Hosts(CheckContext c) => Visible<TextEditTab>(c).Single().GetVisualDescendants().OfType<TextBox>().Single();

    private static string Asked() => Dialogs.Current?.Message ?? string.Empty;

    private static string Out(string name)
    {
        var args = Environment.GetCommandLineArgs();
        return Path.Combine(args[Array.IndexOf(args, "--out") + 1], name + ".png");
    }

    /// <summary>방금 연 창이 연결될 때까지.</summary>
    private static ConsoleWindow Connected(CheckContext c)
    {
        c.WaitFor(() => ConsoleWindows.All[^1].Console is ConsoleViewModelBase { IsConnected: true });
        c.Pump(300);
        return ConsoleWindows.All[^1];
    }

    /// <summary>그 창에 떠 있는 대화상자의 단추.</summary>
    private static void Answer(CheckContext c, Window window, string key)
    {
        window.GetVisualDescendants().OfType<DialogLayer>().Single().GetVisualDescendants().OfType<Button>()
            .FirstOrDefault(b => b.IsEffectivelyVisible && b.Content as string == L.T(key))?.Command?.Execute(null);
        c.Pump(300);
    }

    /// <summary>창의 닫기 단추(X)를 누른 것과 같다 — 앱이 막지 않았으면 true. 메인 창은 그래도 닫지 않는다(검사가 이어지게).</summary>
    private static bool Closes(CheckContext c, Window window, WindowCloseReason reason = WindowCloseReason.WindowClosing)
    {
        const BindingFlags all = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
        var allowed = false;
        void Hold(object? sender, WindowClosingEventArgs e) => (allowed, e.Cancel) = (!e.Cancel, true);
        if (window == c.Window) window.Closing += Hold;
        var impl = typeof(TopLevel).GetProperty("PlatformImpl", all)!.GetValue(window)!;
        var canceled = ((Func<WindowCloseReason, bool>)impl.GetType().GetProperty("Closing", all)!.GetValue(impl)!)(reason);
        window.Closing -= Hold;
        c.Pump(300);
        return allowed || !canceled;
    }

    private static void Until(CheckContext c, Func<bool> condition)
    {
        c.WaitFor(condition, 60000);
    }

    /// <summary>느린 회선처럼 조금씩 읽히는 파일.</summary>
    private sealed class SlowFile(int length) : MemoryStream(new byte[length])
    {
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            await Task.Delay(300, cancellationToken);
            return await base.ReadAsync(buffer[..Math.Min(buffer.Length, 50_000)], cancellationToken);
        }
    }
}
