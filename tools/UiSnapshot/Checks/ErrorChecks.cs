using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using ProxmoxClient.Core.Models;
using ProxmoxClient.Presentation.Guest;
using ProxmoxClient.UI.Localization;
using ProxmoxClient.UI.Services;
using ProxmoxClient.UI.ViewModels;
using ProxmoxClient.UI.Views.Shared;
using static UiSnapshot.Checks.Screen;

namespace UiSnapshot.Checks;

/// <summary>실패의 글 — 흔한 것은 앞줄에 쉬운 말로 적고, 서버의 글은 그 아래에 남는다.</summary>
public static class ErrorChecks
{
    public static async Task RunAsync(CheckContext c)
    {
        var home = c.Nav.CurrentPage;
        await NodeOffAsync(c, home);
        await LockedAsync(c);
        await TaskFailedAsync(c, home);
        await ServerDownAsync(c);
    }

    private static async Task NodeOffAsync(CheckContext c, object? home)
    {
        c.Fake("offline=pve2", "phone");
        await OpenAsync(c, 102, "hardware");
        c.WaitFor(() => Shows(c, "No route to host"));
        c.Shot("error-node-off");
        var text = Line(c, "No route to host");
        c.Check("꺼진 노드의 게스트", "노드에 닿지 않는다고 적고 서버의 글은 아랫줄에", text.ReplaceLineEndings(" ⏎ "),
            text.EndsWith($"{L.T("Error_NodeUnreachable")}\nNo route to host · HTTP 595", StringComparison.Ordinal));
        c.Fake("online=pve2", "phone");
        await HomeAsync(c, home);
    }

    private static async Task LockedAsync(CheckContext c)
    {
        c.Fake("power_refuse=100");
        var run = GuestTasks.RunPowerAsync(c.Session, Guest(c, 100), GuestPowerAction.Reboot);
        Confirm(c);
        c.WaitFor(() => AppServices.Dialogs.Current is not null);
        c.Pump(300);
        c.Shot("error-locked");
        var text = AppServices.Dialogs.Current?.Message ?? string.Empty;
        c.Check("백업 중인 게스트를 재부팅", "백업이 끝난 뒤 다시 하라고 적고 서버의 글은 아랫줄에", text.ReplaceLineEndings(" ⏎ "),
            text == $"{L.T("Error_GuestLocked", L.T("Shell_Lock_backup"))}\nVM is locked (backup) · HTTP 500");
        AppServices.Dialogs.HandleBack();
        await c.Wait(run);
        c.Fake("power_refuse=");
    }

    /// <summary>제때 꺼지지 않은 게스트 — 알림·작업 로그·작업 목록이 같은 말을 쓴다.</summary>
    private static async Task TaskFailedAsync(CheckContext c, object? home)
    {
        const string server = "ERROR: VM quit/powerdown failed - got timeout";
        var expected = $"{L.T("Error_NotShutDown")}\n{server}";
        c.Fake("power_fail=101&power_ms=300");
        var run = GuestTasks.RunPowerAsync(c.Session, Guest(c, 101), GuestPowerAction.Shutdown);
        Confirm(c);
        await c.Wait(run);
        c.Fake("power_fail=&power_ms=1500");
        c.WaitFor(() => AppServices.Dialogs.Notices.Count > 0);
        c.Pump(500);
        c.Shot("error-task-notice");
        var notice = AppServices.Dialogs.Notices.First();
        c.Check("실패한 종료의 알림", "제때 꺼지지 않았다고 적고 서버의 글은 아랫줄에", notice.Message.ReplaceLineEndings(" ⏎ "), notice.Message == expected);

        await c.Wait(notice.RunActionCommand.ExecuteAsync(null));
        c.WaitFor(() => c.Nav.CurrentPage?.DataContext is TaskLogViewModel { IsLoaded: true });
        c.Pump(300);
        c.Shot("error-task-log");
        var reason = Line(c, server);
        c.Check("그 작업의 로그", "같은 글", reason.ReplaceLineEndings(" ⏎ "), reason == expected);
        await HomeAsync(c, home);
        if (c.Desktop) await TaskRowsAsync(c, server, expected);
    }

    /// <summary>PC·태블릿의 작업 줄 — 앞줄만 보여 줄의 높이가 그대로고, 복사하면 한 줄이다.</summary>
    private static async Task TaskRowsAsync(CheckContext c, string server, string expected)
    {
        var refresh = c.Main!.RefreshDataAsync();
        await c.Wait(refresh);
        if (!c.Main.ShowTaskDock) c.Main.ToggleTaskDockCommand.Execute(null);
        c.Pump(500);
        c.Shot("error-task-rows");
        var list = Visible<RecentTaskList>(c).First().GetVisualDescendants().OfType<ListBox>().First();
        var row = list.GetVisualDescendants().OfType<ListBoxItem>().First(item => (item.DataContext as PveTask)?.Status == server);
        var cell = row.GetVisualDescendants().OfType<TextBlock>().First(t => Grid.GetColumn(t) == 2);
        var others = list.GetVisualDescendants().OfType<ListBoxItem>().Select(item => $"{item.Bounds.Height:0}").Distinct().ToList();
        c.Check("작업 줄의 까닭", "줄 높이가 모두 같고 툴팁에 다 적힘", $"{cell.Text?.ReplaceLineEndings(" ⏎ ")} · 줄 높이 {string.Join(", ", others)}",
            cell.Text == expected && ToolTip.GetTip(cell) as string == expected && others.Count == 1);

        list.SelectedItem = row.DataContext;
        row.Focus();
        c.Window.KeyPressQwerty(PhysicalKey.C, RawInputModifiers.Control);
        c.Window.KeyReleaseQwerty(PhysicalKey.C, RawInputModifiers.Control);
        c.Pump(300);
        var copied = await ClipboardAsync(c) ?? string.Empty;
        c.Check("그 줄을 복사", "한 줄", copied.Replace("\t", " | "), !copied.Contains('\n') && copied.Contains(server));
        c.Main.ToggleTaskDockCommand.Execute(null);
    }

    /// <summary>프록시는 답하는데 서버가 아직 뜨는 중 — 목록 위(휴대폰)와 아래 상태 줄(PC·태블릿).</summary>
    private static async Task ServerDownAsync(CheckContext c)
    {
        var bar = c.Desktop ? Visible<TextBlock>(c).First(t => t.Name == "StatusText") : null;
        var height = bar?.Bounds.Height;
        c.Fake("resources_fail=502");
        await RefreshAsync(c);
        c.Shot("error-server-down");
        var text = Line(c, "Bad Gateway");
        c.Check("서버가 뜨는 중", "아직 준비되지 않았다고 적고 서버의 글은 아랫줄에", text.ReplaceLineEndings(" ⏎ "),
            text.Contains($"{L.T("Error_NotReady")}\nBad Gateway · HTTP 502"));
        if (bar is not null)
            c.Check("아래 상태 줄", "높이가 그대로고 툴팁에 다 적힘", $"{height:0} → {bar.Bounds.Height:0} · {(ToolTip.GetTip(bar) as string)?.ReplaceLineEndings(" ⏎ ")}",
                bar.Bounds.Height == height && ToolTip.GetTip(bar) as string == bar.Text);
        c.Fake("resources_fail=");
        await RefreshAsync(c);
    }

    private static async Task RefreshAsync(CheckContext c)
    {
        await c.Wait(c.Main is { } main ? main.RefreshDataAsync() : c.Cluster.RefreshAsync(false));
        c.Pump(400);
    }

    /// <summary>그 글이 든 글 전체.</summary>
    private static string Line(CheckContext c, string part) => TextBlocks(c).FirstOrDefault(t => t.Text?.Contains(part) == true)?.Text ?? "없음";
}
