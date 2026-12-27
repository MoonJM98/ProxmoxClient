using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Threading;
using Avalonia.VisualTree;
using ProxmoxClient.Presentation.Shared;
using ProxmoxClient.UI.Localization;
using ProxmoxClient.UI.Platform;
using ProxmoxClient.UI.Services;
using ProxmoxClient.UI.ViewModels;
using ProxmoxClient.UI.Views.Datacenter;
using ProxmoxClient.UI.Views.Shared;

namespace UiSnapshot.Checks;

/// <summary>공용 표·로그·데이터센터·노드 화면 — 사용자가 하는 대로(누르기·글자 넣기·끌기) 움직여 확인한다.</summary>
public static class TablesChecks
{
    public static async Task RunAsync(CheckContext c)
    {
        var node = c.Cluster.Nodes.First(n => n.Node == "pve1");
        ((NavWindow)FeatureRegistry.Node!(c.Session, node)).Show();
        c.Pump(500);
        await SystemLogAsync(c);
        await FileLogsAsync(c);
        await c.Wait(AppServices.Navigator.PopAsync());
        await TaskLogAsync(c);
        await TableAsync(c);

        c.Fake("ha_error=101"); // PC 는 창을 열자마자 요약을 읽는다
        ((NavWindow)FeatureRegistry.Datacenter!(c.Session)).Show();
        c.Pump(500);
        await SummaryAsync(c);
        await SearchAsync(c);
        await TaskHistoryAsync(c);
        await c.Wait(AppServices.Navigator.PopAsync());
        await MenuAsync(c);
        await GuestTasksAsync(c);
        await OptionMenuAsync(c);
        if (!c.Desktop) StorageCards(c);
    }

    // ------------------------------------------------------------ 로그

    private static async Task SystemLogAsync(CheckContext c)
    {
        OpenTab(c, "NodeTab_Syslog");
        var log = Find<LogView>(c)!;
        c.WaitFor(() => log.Text.Contains("pvesr"));
        c.Pump(300);
        c.Shot("syslog");
        var lines = log.Text.Split('\n');
        c.Check("시스템 로그", "최근 500줄 · 커서 줄 없음 · 맨 아래(최신)가 보임",
            $"{lines.Length}줄, 첫 줄 '{lines[0][..15]}', 따라가기 {log.IsFollowingTail}, 마지막 보임 {Shown(log).Contains(499)}",
            lines.Length == 500 && !log.Text.Contains("s=0;") && log.IsFollowingTail && Shown(log).Contains(499));

        // 찾기 — 아래(최신)에서 가까운 것부터, Enter 는 위로
        Type(c, log, "QMSTART");
        c.Shot("syslog-find");
        var first = CountText(log);
        Key(c, Avalonia.Input.Key.Enter);
        c.Check("로그에서 찾기", "대소문자 없이 찾고 Enter 로 위쪽 것", $"{first} → {CountText(log)}",
            first == "125/125" && CountText(log) == "124/125");
        Type(c, log, "ext4-fs error");
        c.Shot("syslog-find-far");
        c.Check("멀리 있는 줄 찾기", "1/1 · 그 줄이 보임 · 따라가기 멈춤",
            $"{CountText(log)}, 보임 {Shown(log).Contains(460)}, 따라가기 {log.IsFollowingTail}",
            CountText(log) == "1/1" && Shown(log).Contains(460) && !log.IsFollowingTail);

        // 위를 읽는 동안 새 줄이 와도 자리가 그대로, 맨 아래로 가면 다시 따라간다
        var before = Shown(log);
        c.Fake("syslog_extra=3");
        await c.Wait(Find<LogTab>(c)!.ReloadAsync());
        c.Pump(300);
        c.Check("위를 읽는 중 새 줄", "503줄 · 보던 자리 그대로", $"{log.Text.Split('\n').Length}줄, {before[0]} → {Shown(log)[0]}",
            log.Text.Split('\n').Length == 503 && Shown(log)[0] == before[0]);
        Type(c, log, "");
        Click(c, ButtonOf(c, "Tables_LogToEnd")!);
        c.Fake("syslog_extra=5");
        await c.Wait(Find<LogTab>(c)!.ReloadAsync());
        c.Pump(300);
        c.Check("맨 아래에서 새 줄", "505번째 줄까지 따라 내려감", $"{log.Text.Split('\n').Length}줄, 마지막 보임 {Shown(log).Contains(504)}",
            log.IsFollowingTail && Shown(log).Contains(504));

        if (c.Desktop) await SelectLinesAsync(c, log);
        c.Fake("syslog_extra=0");
        await CloseTabAsync(c);
    }

    /// <summary>마우스로 세 줄에 걸쳐 끌고 Ctrl+C.</summary>
    private static async Task SelectLinesAsync(CheckContext c, LogView log)
    {
        var scroll = log.GetVisualDescendants().OfType<ScrollViewer>().First(s => s.Content is ItemsControl);
        scroll.Offset -= new Vector(0, 1000); // 목록 가운데 — 누를 때 보던 자리가 움직이지 않아야 한다
        c.Pump(200);
        var rows = ShownLines(log);
        var middle = rows[3].Text;
        var from = rows[2].TranslatePoint(new Point(40, 5), c.Window)!.Value;
        var to = rows[4].TranslatePoint(new Point(200, 5), c.Window)!.Value;
        c.Window.MouseDown(from, MouseButton.Left);
        c.Window.MouseMove(to, RawInputModifiers.LeftMouseButton);
        c.Window.MouseUp(to, MouseButton.Left);
        c.Pump(100);
        c.Shot("log-select");
        Key(c, Avalonia.Input.Key.C, RawInputModifiers.Control);
        var copied = (await ClipboardAsync(c)).Split('\n');
        c.Check("여러 줄 선택 복사", "끌어서 고른 세 줄", $"{copied.Length}줄, 가운데 '{copied.ElementAtOrDefault(1)?[..20]}…'",
            copied.Length == 3 && copied[1].Trim() == middle);
    }

    /// <summary>방화벽·Ceph 로그 — 서버가 앞에서부터 주는 파일 로그도 마지막 500줄.</summary>
    private static async Task FileLogsAsync(CheckContext c)
    {
        foreach (var (tab, subTab, newest) in new[]
                 {
                     ("GuestTab_Firewall", "DcFirewall_Log", "SPT=41199"), ("DcTab_Ceph", "DcFirewall_Log", "OSD_DOWN")
                 })
        {
            OpenTab(c, tab);
            c.WaitFor(() => Find<SubTabsView>(c) is not null);
            Click(c, Screen.SubTab(c, subTab));
            c.WaitFor(() => Find<LogView>(c)?.Text.Contains(newest) == true);
            c.Pump(300);
            c.Shot("log-" + tab);
            var log = Find<LogView>(c)!;
            c.Check($"{L.T(tab)} 로그", "마지막 500줄, 최신 줄이 보임", $"{log.Text.Split('\n').Length}줄, 끝 '{log.Text[^20..]}'",
                log.Text.Split('\n').Length == 500 && log.Text.Split('\n')[^1].Contains(newest) && Shown(log).Contains(499));
            await CloseTabAsync(c);
        }
    }

    /// <summary>작업 로그 — 진행 중이면 [작업 중지]: 묻고, 취소하면 그대로, 확인하면 멈추고 '실패' 알림이 따로 뜨지 않는다.</summary>
    private static async Task TaskLogAsync(CheckContext c)
    {
        var dialogs = AppServices.Dialogs;
        var guest = c.Cluster.Guests.First(g => g.VmId == 100);
        c.Fake("power_ms=60000");
        Task<string> reboot;
        using (WriteConfirmation.Begin("test", confirmed: true))
            reboot = c.Session.Api.RebootGuestAsync(guest.Node, guest.Kind, guest.VmId);
        await c.Wait(reboot);
        c.WaitFor(() => c.Session.Tasks.HasRunning);
        c.Fake("tasklog_lines=0");
        var model = new TaskLogViewModel(c.Session.Api, c.Session.Tasks.Items[0]);
        await c.Wait(AppServices.Navigator.PushAsync(model));
        c.WaitFor(() => model.IsLoaded);
        c.Pump(300);
        var empty = $"{model.Message} · {model.Lines.Count}줄";
        c.Fake("tasklog_lines=3");
        model.OnAppearing(); // 다시 읽는다
        c.WaitFor(() => model.Lines.Count > 0);
        c.Pump(300);
        c.Shot("tasklog-running");
        c.Check("아직 비어 있는 로그", "서버의 'no content' 대신 안내를 보이고, 적히면 첫 줄부터", $"{empty} → {string.Join(" / ", model.Lines)}",
            empty == $"{L.T("Task_LogEmpty")} · 0줄" && model.Lines.SequenceEqual(["starting task", "doing things..."])); // TASK OK 는 끝나야 적힌다

        Click(c, ButtonOf(c, "Tables_StopTask")!);
        c.WaitFor(() => dialogs.Current is not null);
        c.Shot("tasklog-stop-confirm");
        var question = dialogs.Current?.Message;
        dialogs.Current?.CancelCommand.Execute(null);
        c.Pump(500);
        var stillRunning = model.TaskItem.IsRunning;
        Click(c, ButtonOf(c, "Tables_StopTask")!);
        c.WaitFor(() => dialogs.Current is not null);
        dialogs.Current?.ConfirmCommand.Execute(null);
        c.WaitFor(() => !model.TaskItem.IsRunning);
        c.WaitFor(() => !c.Session.Tasks.HasRunning);
        c.Pump(300);
        c.Shot("tasklog-stopped");
        c.Check("작업 중지", "한 번 묻고, 취소하면 그대로, 확인하면 멈춤 · 실패 알림 없음 · 단추 사라짐",
            $"'{question}' · 취소 뒤 진행 중 {stillRunning} · {model.TaskItem.Status} · 남는 알림 {dialogs.Notices.Count} · 단추 {(ButtonOf(c, "Tables_StopTask") is null ? "없음" : "있음")}",
            question?.Contains("web-01") == true && stillRunning && model.TaskItem.IsFailed && dialogs.Notices.Count == 0 &&
            dialogs.Current is null && ButtonOf(c, "Tables_StopTask") is null);
        c.Fake("power_ms=1500");
        await c.Wait(AppServices.Navigator.PopAsync());
    }

    // ------------------------------------------------------------ 공용 표

    /// <summary>40줄짜리 표 하나로 정렬·새로 고침·거르기·복사·저절로 새로 고침을 본다.</summary>
    private static async Task TableAsync(CheckContext c)
    {
        var (loads, version, opened) = (0, 0, 0);
        var table = new TableTab(() =>
            {
                loads++;
                return Task.FromResult<IReadOnlyList<IReadOnlyDictionary<string, string>>>(Enumerable.Range(0, 40)
                    .Select(i => i * 7 % 40 + 1).Select(n => new Dictionary<string, string>
                    {
                        ["name"] = $"disk-{n}", ["size"] = $"{n * 300L * 1024 * 1024}", ["used"] = $"{version}",
                        ["time"] = $"{1_800_000_000 - n * 86400L * 9}", ["status"] = n % 10 == 0 ? "failed" : "running",
                        ["pool"] = version > 0 ? "production" : "", // 처음에는 모두 비어 열을 숨긴다
                        ["note"] = $"{n}번 디스크 — " + string.Concat(Enumerable.Repeat("아주 긴 설명 ", 12))
                    }).ToList());
            },
            [
                new TableColumn { Key = "name", HeaderKey = "Table_Name", Width = 110 },
                new TableColumn { Key = "status", HeaderKey = "Table_State", Width = 90 },
                new TableColumn { Key = "size", HeaderKey = "Table_Size", Width = 90, Format = TableFormats.Bytes, Mobile = MobileColumn.Summary },
                new TableColumn { Key = "used", HeaderKey = "Table_Usage", Width = 60, Mobile = MobileColumn.Summary },
                new TableColumn { Key = "time", HeaderKey = "Table_NextRun", Width = 140, Format = TableFormats.EpochDate },
                new TableColumn { Key = "pool", HeaderKey = "Table_Pool", Width = 150, HideWhenEmpty = true },
                new TableColumn { Key = "note", HeaderKey = "Table_Comment", Width = 0 }
            ], "",
            [
                new TableAction
                {
                    LabelKey = "Action_Delete", IconKey = "IconTrash", NeedsSelection = true,
                    Run = (row, _) => Task.FromResult<string?>(row!["name"])
                }
            ], open: (_, _) => opened++);
        await c.Wait(AppServices.Navigator.PushViewAsync("표", table));
        c.WaitFor(() => Rows(c).Count > 0);
        c.Pump(300);
        c.Shot("table");
        var focused = c.Window.FocusManager!.GetFocusedElement();
        c.Check("행이 많으면 필터 칸", "filterable 이 아니어도 40줄이면 보임 · 휴대폰은 여는 순간 초점(화면 키보드)이 가지 않음",
            $"{Find<TextBox>(c) is not null} · 초점 {focused?.GetType().Name}", Find<TextBox>(c) is not null && (c.Desktop || focused is not TextBox));
        if (c.Desktop) await GridAsync(c, table, () => version++, () => opened);
        else await CardsAsync(c, table, () => version++);

        // 걸러서 하나만 남긴 뒤 비우면 모두 돌아온다. 상태 이름으로도 찾는다
        var box = Find<TextBox>(c)!;
        var height = box.Bounds.Height;
        Type(c, table, "disk-33");
        c.Shot("table-find");
        var clear = (Button)box.InnerRightContent!;
        var (left, top) = clear.TranslatePoint(new Point(clear.Bounds.Width / 2, 0), c.Window)!.Value;
        var tall = Enumerable.Range((int)top - 10, 80).Count(y => c.Window.InputHitTest(new Point(left, y + 0.5)) is Visual hit && clear.IsVisualAncestorOf(hit));
        c.Check("찾기 칸의 지우기 단추", "손가락 화면은 눌리는 곳이 44 이상 · 나와도 칸의 높이는 그대로",
            $"{clear.Bounds.Width:0}x{tall} · 칸 {height:0} → {box.Bounds.Height:0}",
            (!PlatformInfo.IsTouch || Math.Min(clear.Bounds.Width, tall) >= 44) && box.Bounds.Height == height);
        var found = string.Join(",", Rows(c).Select(r => r["name"]));
        Type(c, table, L.T("Tables_State_failed"));
        var failed = Rows(c).Count;
        Type(c, table, "없는 글자");
        c.Shot("table-nomatch");
        var none = Find<TextBlock>(c, t => t.Text == L.T("Tables_NoMatch")) is not null;
        Type(c, table, "");
        c.Check("거르기", "이름 한 줄 · 상태 이름 네 줄 · 없으면 안내", $"{found} · {failed}줄 · 안내 {none}", found == "disk-33" && failed == 4 && none);
        await c.Wait(AppServices.Navigator.PopAsync());
        c.Pump(300);

        await EditAsync(c);
        await ResultAsync(c);
        await UnreadableAsync(c);
        await DoneButUnreadableAsync(c);
        await BannerAsync(c);
        await LiveAsync(c);
        if (c.Desktop) await ResizeAsync(c);
        else await HoldAsync(c);
    }

    private static async Task GridAsync(CheckContext c, TableTab table, Action change, Func<int> opened)
    {
        var grid = Find<DataGrid>(c)!;
        var delete = ButtonOf(c, "Action_Delete")!;
        ClickHeader(c, "Table_Size");
        var bySize = Rows(c).Select(r => r["name"]).ToList();
        ClickHeader(c, "Table_NextRun");
        var byDate = Rows(c).Select(r => r["name"]).ToList();
        ClickHeader(c, "Table_Name");
        var byName = Rows(c).Select(r => r["name"]).ToList();
        c.Check("값 순 정렬", "크기 1,2,3… · 날짜는 오래된 것(40)부터 · 이름 속 숫자도 1,2,3…",
            $"{string.Join(",", bySize.Take(4))} · {string.Join(",", byDate.Take(3))} · {string.Join(",", byName.Take(3))}",
            bySize.Take(4).SequenceEqual(["disk-1", "disk-2", "disk-3", "disk-4"]) && byDate[0] == "disk-40" && byName[2] == "disk-3");

        // 아래로 내려 한 줄을 고르고 모든 줄의 값이 바뀐 목록을 새로 읽는다
        var scroll = grid.GetVisualDescendants().OfType<Avalonia.Controls.Primitives.ScrollBar>()
            .First(b => b.Orientation == Avalonia.Layout.Orientation.Vertical);
        grid.ScrollIntoView(RowNamed(grid, "disk-35"), null);
        c.Pump(200);
        Click(c, RowOf(c, r => r["name"] == "disk-30")!);
        var (offset, top) = (scroll.Value, Rows(c)[0]["name"]);
        change();
        await c.Wait(table.ReloadAsync());
        c.Pump(300);
        c.Shot("table-reload");
        c.Check("새로 고침 뒤", "정렬·고른 줄·보던 자리 그대로",
            $"{offset:0} → {scroll.Value:0} · 맨 위 {top} → {Rows(c)[0]["name"]} · 고른 줄 {Selected(grid)} · 사용량 {Rows(c)[0]["used"]}",
            offset > 0 && Math.Abs(offset - scroll.Value) < 1 && Rows(c)[0]["name"] == top && Selected(grid) == "disk-30" &&
            Rows(c)[0]["used"] == "1" && delete.IsEnabled);
        var across = grid.GetVisualDescendants().OfType<Avalonia.Controls.Primitives.ScrollBar>()
            .First(b => b.Orientation == Avalonia.Layout.Orientation.Horizontal);
        var pool = Find<TextBlock>(c, t => t.Text == "production") is not null;
        c.Check("숨었던 열이 나온 뒤", "모든 열이 들어가면 옆으로 밀리지 않음", $"풀 열 {pool} · 가로 막대 {across.IsEffectivelyVisible}({across.Maximum:0})", pool && !across.IsEffectivelyVisible);

        // 고른 줄(30)에서 멀리 떨어진 맨 위를 보는 동안
        var moved = new List<string>();
        foreach (var (key, modifiers) in new[]
                 { (Avalonia.Input.Key.LeftCtrl, RawInputModifiers.None), (Avalonia.Input.Key.LeftAlt, RawInputModifiers.None),
                     (Avalonia.Input.Key.C, RawInputModifiers.Control), (Avalonia.Input.Key.F5, RawInputModifiers.None) })
        {
            grid.ScrollIntoView(RowNamed(grid, "disk-1"), null);
            c.Pump(200);
            Key(c, key, modifiers);
            c.Pump(300);
            if (scroll.Value > 1) moved.Add($"{key} {scroll.Value:0}");
        }

        Key(c, Avalonia.Input.Key.Down);
        c.Check("보던 자리와 키", "Ctrl·Alt·복사·F5 는 그대로 두고, 화살표는 고른 줄로", $"튄 키 [{string.Join(", ", moved)}] · ↓ {Selected(grid)} {scroll.Value:0}",
            moved.Count == 0 && Selected(grid) == "disk-31" && scroll.Value > 1);

        Type(c, table, "disk-3");
        var kept = Selected(grid);
        Type(c, table, "disk-1");
        c.Check("거르기와 고른 줄", "남아 있으면 그대로, 걸러지면 고르지 않은 상태(삭제 못 누름)", $"{kept} → {Selected(grid) ?? "없음"} · 삭제 {delete.IsEnabled}",
            kept == "disk-31" && Selected(grid) is null && !delete.IsEnabled);
        Type(c, table, "");

        // 잘린 값 — 마우스를 올리면 전체 글
        var note = Rows(c)[2];
        var cell = Find<TextBlock>(c, t => t.Text == note["note"])!;
        var at = cell.TranslatePoint(new Point(20, 8), c.Window)!.Value;
        c.Window.MouseMove(at);
        c.Window.MouseMove(at + new Vector(3, 0));
        RunTimers(c, 900);
        c.Shot("table-tooltip");
        c.Check("잘린 값 툴팁", "전체 글", $"{ToolTip.GetTip(cell) as string == note["note"]} · 열림 {ToolTip.GetIsOpen(cell)}",
            ToolTip.GetTip(cell) as string == note["note"] && ToolTip.GetIsOpen(cell));

        // 오른쪽 클릭 — 그 줄을 고르고 값·줄 복사
        Click(c, Find<TextBlock>(c, t => t.Text == note["size"])!, MouseButton.Right);
        c.Pump(300);
        c.Shot("table-menu");
        var chosen = Selected(grid);
        ClickMenu(c, "Tables_CopyValue");
        var value = await ClipboardAsync(c);
        Click(c, Find<TextBlock>(c, t => t.Text == note["size"])!, MouseButton.Right);
        ClickMenu(c, "Tables_CopyRow");
        var line = await ClipboardAsync(c);
        c.Check("오른쪽 클릭 복사", "그 줄이 골라지고 값·줄(탭으로 나눔)이 복사됨", $"{chosen} · '{value}' · {line.Split('\t').Length}칸",
            chosen == note["name"] && value == note["size"] && line.Split('\t').Length == 7 && line.StartsWith(note["name"] + "\t"));

        grid.Focus();
        AppServices.Dialogs.Toast("-");
        Key(c, Avalonia.Input.Key.C, RawInputModifiers.Control);
        var byKey = await ClipboardAsync(c);
        c.Check("Ctrl+C", "[줄 복사]와 같은 글 · 복사했다고 알림", $"{byKey.Replace('\t', '|')} · {AppServices.Dialogs.ToastText}", byKey == line && AppServices.Dialogs.ToastText == L.T("Common_Copied"));

        ClickHeader(c, "Table_Size");
        ClickHeader(c, "Table_Size");
        var before = opened();
        OpenRow(c, r => r["name"] == Rows(c)[3]["name"]);
        c.Check("두 번 누르기", "머리글은 열지 않고 줄은 연다", $"머리글 {before} · 줄 {opened()}", before == 0 && opened() == 1);
    }

    private static async Task CardsAsync(CheckContext c, TableTab table, Action change)
    {
        var list = Find<ListBox>(c)!;
        var scroll = list.GetVisualDescendants().OfType<ScrollViewer>().First();
        scroll.Offset = new Vector(0, 900);
        c.Pump(200);
        var (offset, top) = (scroll.Offset.Y, Rows(c)[0]["name"]);
        change();
        await c.Wait(table.ReloadAsync());
        c.Pump(300);
        c.Shot("table-reload");
        c.Check("새로 고침 뒤", "값만 바뀌고 보던 자리 그대로",
            $"{offset:0} → {scroll.Offset.Y:0} · 맨 위 {top} → {Rows(c)[0]["name"]} · 사용량 {Rows(c)[0]["used"]}",
            offset > 0 && Math.Abs(offset - scroll.Offset.Y) < 1 && Rows(c)[0]["name"] == top && Rows(c)[0]["used"] == "1");
    }

    /// <summary>여는 화면이 없는 표는 두 번 누르면(휴대폰은 시트에서) [편집] — 할 수 없는 행이면 하지 않는다.</summary>
    private static async Task EditAsync(CheckContext c)
    {
        var edited = new List<string>();
        var table = new TableTab(() => Task.FromResult<IReadOnlyList<IReadOnlyDictionary<string, string>>>(
                [new Dictionary<string, string> { ["name"] = "내 것" }, new Dictionary<string, string> { ["name"] = "내장" }]),
            [new TableColumn { Key = "name", HeaderKey = "Table_Name" }], "",
            [
                new TableAction
                {
                    LabelKey = "Action_Edit", IconKey = "IconPencil", NeedsSelection = true, AppliesTo = row => row["name"] != "내장",
                    Run = (row, _) =>
                    {
                        edited.Add(row!["name"]);
                        return Task.FromResult<string?>(null);
                    }
                }
            ]);
        await c.Wait(AppServices.Navigator.PushViewAsync("표", table));
        c.WaitFor(() => Rows(c).Count > 0);
        OpenRow(c, r => r["name"] == "내 것");
        c.Pump(300);
        if (!c.Desktop) Click(c, WindowButton(c, "Action_Edit")!);
        c.Pump(300);
        OpenRow(c, r => r["name"] == "내장");
        c.Pump(300);
        var offered = WindowButton(c, "Action_Edit") is not null;
        if (!c.Desktop) Click(c, WindowButton(c, "Common_Close")!);
        c.Check("두 번 누르면 편집", "할 수 있는 행만 · 못 하는 행은 단추도 못 누름", $"{string.Join(",", edited)} · 내장 단추 {offered}",
            edited.SequenceEqual(["내 것"]) && !offered);
        await c.Wait(AppServices.Navigator.PopAsync());
        c.Pump(300);
    }

    /// <summary>표에서 시작한 서버 작업 — 도는 동안과 끝난 뒤의 상태 줄, 꺼 둔 줄, 위험한 단추.</summary>
    private static async Task ResultAsync(CheckContext c)
    {
        var guest = c.Cluster.Guests.First(g => g.VmId == 100);
        var table = new TableTab(() => Task.FromResult<IReadOnlyList<IReadOnlyDictionary<string, string>>>(Enumerable.Range(0, 60)
                .Select(i => new Dictionary<string, string> { ["name"] = $"job-{i}", ["enabled"] = i % 2 == 0 ? "1" : "0" }).ToList()),
            [
                new TableColumn { Key = "enabled", HeaderKey = "Table_Enabled", Width = 110, Format = TableFormats.EnabledFlag, Mobile = MobileColumn.Status },
                new TableColumn { Key = "name", HeaderKey = "Table_Name", Width = 0 }
            ], "",
            [
                new TableAction { LabelKey = "Action_Delete", IconKey = "IconTrash", Run = (_, _) => Task.FromResult<string?>(null) },
                new TableAction
                {
                    LabelKey = "Common_Refresh", IconKey = "IconPlay",
                    Confirm = _ => "재부팅",
                    Run = async (_, _) => await FormHelpers.RunTaskAsync(c.Session.Api,
                        c.Session.Api.RebootGuestAsync(guest.Node, guest.Kind, guest.VmId), "NodeDisks_Created")
                }
            ]);
        await c.Wait(AppServices.Navigator.PushViewAsync("표", table));
        c.WaitFor(() => Rows(c).Count > 0);
        c.Pump(300);
        if (c.Desktop)
        {
            var grid = Find<DataGrid>(c)!;
            grid.ScrollIntoView(RowNamed(grid, "job-59"), null);
            c.Pump(200);
            grid.ScrollIntoView(RowNamed(grid, "job-0"), null);
            c.Pump(200);
            var dimmed = grid.GetVisualDescendants().OfType<DataGridRow>()
                .Where(row => row.IsEffectivelyVisible && row.DataContext is TableRow)
                .ToLookup(row => row.Classes.Contains("off"), row => ((TableRow)row.DataContext!).Source["enabled"]);
            var delete = ButtonOf(c, "Action_Delete")!;
            c.Check("꺼 둔 줄", "스크롤해도 꺼 둔 줄만 흐림 · [삭제]는 붉은 글자로 맨 뒤",
                $"흐림 {string.Join("", dimmed[true].Distinct())} · 보통 {string.Join("", dimmed[false].Distinct())} · 삭제 {string.Join(",", delete.Classes.Where(x => x == "danger"))}",
                dimmed[true].Any() && dimmed[true].All(x => x == "0") && dimmed[false].All(x => x == "1") &&
                delete.Classes.Contains("danger") && delete.Bounds.Left > ButtonOf(c, "Common_Refresh")!.Bounds.Left);
        }

        c.Fake("power_ms=3000");
        c.Fake("power_fail=100");
        Run();
        c.WaitFor(() => Status().StartsWith(L.T("TaskType_qmreboot")));
        c.Shot("table-doing");
        var (doing, canOpen, bar) = (Status(), LinkShown("TaskNotice_OpenLog"), Find<ProgressBar>(c) is not null);
        c.WaitFor(() => Status().StartsWith(L.T("TableTab_ActionFailed", "")[..5]), 15000);
        c.Pump(300);
        c.Shot("table-failed");
        var failed = Find<TextBlock>(c, t => t.Text == Status())!;
        c.Check("표에서 시작한 작업", "도는 동안 '하는 중'과 [로그 보기], 실패하면 붉은 글('마쳤습니다' 없음)",
            $"'{doing}' 로그 {canOpen} 막대 {bar} → '{Status()}' {failed.Foreground}",
            canOpen && bar && !Status().Contains(L.T("NodeDisks_Created")) && failed.Foreground == StatusChip.BrushOf(StatusLevel.Error));
        Click(c, ButtonOf(c, "TaskNotice_OpenLog")!);
        c.WaitFor(() => c.Nav.CurrentPage?.DataContext is TaskLogViewModel);
        c.Pump(400);
        c.Check("표의 작업 로그", "방금 실패한 작업의 로그", $"{(c.Nav.CurrentPage?.DataContext as TaskLogViewModel)?.Title}",
            c.Nav.CurrentPage?.DataContext is TaskLogViewModel { TaskItem.Type: "qmreboot" });
        await c.Wait(AppServices.Navigator.PopAsync());
        c.Pump(300);

        c.Fake("power_fail=0");
        c.Fake("power_ms=1500");
        foreach (var notice in AppServices.Dialogs.Notices.ToList()) notice.Close();
        Run();
        c.WaitFor(() => Status() == L.T("NodeDisks_Created"), 15000);
        var done = Find<TextBlock>(c, t => t.Text == Status())!;
        c.Shot("table-done");
        c.Check("표에서 끝난 작업", "초록 결과 글", $"'{Status()}' {done.Foreground}", done.Foreground == StatusChip.BrushOf(StatusLevel.Good));
        await c.Wait(AppServices.Navigator.PopAsync());
        c.Pump(300);

        void Run()
        {
            Click(c, ButtonOf(c, "Common_Refresh")!);
            c.WaitFor(() => AppServices.Dialogs.Current is not null);
            AppServices.Dialogs.Current!.ConfirmCommand.Execute(null);
        }

        string Status() => Find<TextBlock>(c, t => t.Classes.Contains("DialogStatus"))?.Text ?? "";

        bool LinkShown(string key) => ButtonOf(c, key) is { IsEffectivelyEnabled: true };
    }

    /// <summary>읽지 못한 표 — 까닭을 붉은 글로 보이고 [다시 시도]로 읽는다. 읽어 둔 줄은 남는다.</summary>
    private static async Task UnreadableAsync(CheckContext c)
    {
        var fails = true;
        var table = new TableTab(() => fails
                ? throw new InvalidOperationException("command timed out")
                : Task.FromResult<IReadOnlyList<IReadOnlyDictionary<string, string>>>([new Dictionary<string, string> { ["name"] = "a" }]),
            [new TableColumn { Key = "name", HeaderKey = "Table_Name" }], "");
        await c.Wait(AppServices.Navigator.PushViewAsync("표", table));
        c.WaitFor(() => ButtonOf(c, "Tables_Retry") is not null);
        c.Pump(300);
        c.Shot("table-unreadable");
        var why = Find<TextBlock>(c, t => t.Text == L.T("MainViewModel_M07", ErrorText.Explain("command timed out")));
        fails = false;
        Click(c, ButtonOf(c, "Tables_Retry")!);
        c.WaitFor(() => Rows(c).Count == 1);
        var gone = ButtonOf(c, "Tables_Retry") is null;
        fails = true;
        await c.Wait(table.ReloadAsync());
        c.Pump(300);
        c.Shot("table-stale");
        c.Check("읽지 못한 표", "까닭과 [다시 시도] → 목록 → 다음에 실패하면 줄은 남고 아래에 까닭과 [다시 시도]",
            $"까닭 {why is not null} · 읽은 뒤 단추 없음 {gone} · 남은 줄 {Rows(c).Count} · 단추 {ButtonOf(c, "Tables_Retry") is not null}",
            why is not null && gone && Rows(c).Count == 1 && ButtonOf(c, "Tables_Retry") is not null);
        await c.Wait(AppServices.Navigator.PopAsync());
        c.Pump(300);
    }

    /// <summary>작업은 됐는데 그 뒤로 목록을 못 읽으면 둘 다 알린다 — 결과만 보이면 옛 목록이 지금 상태인 줄 안다.</summary>
    private static async Task DoneButUnreadableAsync(CheckContext c)
    {
        var fails = false;
        var table = new TableTab(() => fails
                ? throw new InvalidOperationException("command timed out")
                : Task.FromResult<IReadOnlyList<IReadOnlyDictionary<string, string>>>([new Dictionary<string, string> { ["name"] = "a" }]),
            [new TableColumn { Key = "name", HeaderKey = "Table_Name" }], "",
            [
                new TableAction
                {
                    LabelKey = "Action_Add", IconKey = "IconPlus",
                    Run = (_, _) =>
                    {
                        fails = true;
                        return Task.FromResult<string?>("추가했습니다.");
                    }
                }
            ], refreshEvery: TimeSpan.FromMilliseconds(300));
        await c.Wait(AppServices.Navigator.PushViewAsync("표", table));
        c.WaitFor(() => Rows(c).Count == 1);
        Click(c, ButtonOf(c, "Action_Add")!);
        c.Pump(300);
        c.Shot("table-done-unreadable");
        var atOnce = State();
        fails = false;
        RunTimers(c, 800); // 저절로 하는 읽기
        var read = State();
        fails = true;
        RunTimers(c, 800);
        var later = State();
        if (ButtonOf(c, "Tables_Retry") is { } retry) Click(c, retry); // 이제 앞 작업의 결과는 지운다
        var retried = State();

        var why = L.T("MainViewModel_M07", ErrorText.Explain("command timed out"));
        var both = $"추가했습니다.\n{why} / {StatusLevel.Error} / 다시 시도 True";
        c.Check("작업 뒤 목록을 못 읽음", "결과와 까닭을 함께 붉게, [다시 시도] · 저절로 읽히면 결과만 · 또 못 읽으면 다시 함께 · [다시 시도]를 눌러도 못 읽으면 까닭만",
            $"{atOnce} → {read} → {later} → {retried}".Replace('\n', '|'),
            atOnce == both && read == $"추가했습니다. / {StatusLevel.Good} / 다시 시도 False" && later == both &&
            retried == $"{why} / {StatusLevel.Error} / 다시 시도 True" && Rows(c).Count == 1);
        await c.Wait(AppServices.Navigator.PopAsync());
        c.Pump(300);

        string State()
        {
            var line = StatusLine(c);
            var level = new[] { StatusLevel.Error, StatusLevel.Good }.FirstOrDefault(x => line?.Foreground == StatusChip.BrushOf(x), StatusLevel.Neutral);
            return $"{line?.Text} / {level} / 다시 시도 {ButtonOf(c, "Tables_Retry") is not null}";
        }
    }

    /// <summary>표 위의 안내 — 그 자리에서 하는 작업이 끝나 알릴 것이 없어지면 사라진다. PC 의 사용률 열은 막대도 그린다.</summary>
    private static async Task BannerAsync(CheckContext c)
    {
        var pending = true;
        var table = new TableTab(
            () => Task.FromResult<IReadOnlyList<IReadOnlyDictionary<string, string>>>(
                [new Dictionary<string, string> { ["name"] = "vmbr0", ["use"] = "0.93" }, new Dictionary<string, string> { ["name"] = "vmbr1", ["use"] = "0.2" }]),
            [
                new TableColumn { Key = "name", HeaderKey = "Table_Name" },
                new TableColumn { Key = "use", HeaderKey = "Table_MemoryUsage", Width = 100, Format = TableFormats.Percent }
            ], "")
        {
            Banner = () => Task.FromResult(pending
                ? new TableBanner("적용하지 않은 변경이 있습니다.", false,
                    new TableAction { LabelKey = "NodeNetwork_Apply", IconKey = "IconPlay", Run = (row, _) =>
                    {
                        pending = row is not null;
                        return Task.FromResult<string?>("적용함");
                    } },
                    new TableAction { LabelKey = "NodeNetwork_Revert", IconKey = "IconUndo", IsDanger = true, Run = (_, _) => Task.FromResult<string?>(null) })
                : null)
        };
        await c.Wait(AppServices.Navigator.PushViewAsync("표", table));
        c.WaitFor(() => ButtonOf(c, "NodeNetwork_Apply") is not null);
        c.Pump(300);
        c.Shot("table-banner");
        var bars = Find<DataGrid>(c)?.GetVisualDescendants().OfType<ProgressBar>().Where(b => b.IsEffectivelyVisible).Select(b => b.Value).ToList();
        Click(c, ButtonOf(c, "NodeNetwork_Apply")!);
        c.WaitFor(() => ButtonOf(c, "NodeNetwork_Apply") is null);
        c.Check("표 위의 안내", "단추로 바로 하고, 알릴 것이 없어지면 사라짐 · PC 는 사용률 막대",
            $"안내 {ButtonOf(c, "NodeNetwork_Apply") is not null} · 막대 {string.Join(",", bars ?? [])}",
            ButtonOf(c, "NodeNetwork_Apply") is null && (!c.Desktop || bars is [93, 20]));
        await c.Wait(AppServices.Navigator.PopAsync());
        c.Pump(300);
    }

    /// <summary>상태를 지켜보는 표 — 보이는 동안만, 대화상자가 떠 있으면 쉰다.</summary>
    private static async Task LiveAsync(CheckContext c)
    {
        var loads = 0;
        var table = new TableTab(() =>
        {
            loads++;
            return Task.FromResult<IReadOnlyList<IReadOnlyDictionary<string, string>>>(
                [new Dictionary<string, string> { ["name"] = "a", ["state"] = loads % 2 == 0 ? "active" : "failed" }]);
        }, [new TableColumn { Key = "name", HeaderKey = "Table_Name" }, new TableColumn { Key = "state", HeaderKey = "Table_State" }],
            "", refreshEvery: TimeSpan.FromMilliseconds(300));
        await c.Wait(AppServices.Navigator.PushViewAsync("표", table));
        RunTimers(c, 1500);
        var seen = loads;
        var filter = Find<TextBox>(c) is not null;
        var question = AppServices.Dialogs.ConfirmAsync("확인", "떠 있는 동안");
        RunTimers(c, 400);
        var paused = loads;
        RunTimers(c, 1200);
        var during = loads - paused;
        AppServices.Dialogs.Current?.CancelCommand.Execute(null);
        await c.Wait(question);
        RunTimers(c, 1200);
        var resumed = loads - paused;
        await c.Wait(AppServices.Navigator.PopAsync());
        c.Pump(500);
        var closed = loads;
        RunTimers(c, 1200);
        c.Check("저절로 새로 고침", "보이는 동안 돌고, 대화상자가 떠 있거나 닫으면 쉼 · 한 줄이면 필터 칸 없음",
            $"보임 {seen}번 · 대화상자 {during}번 · 다시 {resumed}번 · 닫은 뒤 {loads - closed}번 · 필터 칸 {filter}",
            seen >= 4 && during == 0 && resumed > 0 && loads == closed && !filter);
    }

    /// <summary>열 경계를 끌면 그 열만 좁아지고 넓어지며 새로 읽어도 그대로다. 경계가 아닌 곳을 끌면 그대로 둔다.</summary>
    private static async Task ResizeAsync(CheckContext c)
    {
        string[] keys = ["Table_Name", "Table_Node", "Table_State", "MainWindow_54"];
        foreach (var (name, letters) in new[] { ("들어가는 표", 20), ("옆으로 넘치는 표", 60), ("빈 표", 0) })
        {
            var loads = 0;
            var table = new TableTab(() =>
                {
                    var row = keys.ToDictionary(key => key, _ => new string('a', letters));
                    row["note"] = $"{loads++}"; // 바뀐 것이 있어야 표를 새로 그린다
                    return Task.FromResult<IReadOnlyList<IReadOnlyDictionary<string, string>>>(letters == 0 ? [] : [row]);
                },
                [
                    .. keys.Select(key => new TableColumn { Key = key, HeaderKey = key, Width = 120 }),
                    new TableColumn { Key = "note", HeaderKey = "Table_Comment", Width = 0 }
                ], "");
            await c.Wait(AppServices.Navigator.PushViewAsync("표", table));
            c.Pump(400);
            var before = Widths();
            var middle = await DragAsync(0.5, -60);
            var narrow = await DragAsync(1, -60);
            if (letters == 60) c.Shot("table-narrow-column");
            var wide = await DragAsync(1, 100);
            c.Check($"열 폭 바꾸기 — {name}", "머리글 가운데를 끌면 그대로 · 둘째 열의 경계를 끌면 그 열만 60 좁아지고 100 넓어짐(새로 읽은 뒤)",
                string.Join(" → ", new[] { before, middle, narrow, wide }.Select(widths => string.Join(",", widths))),
                middle.SequenceEqual(before) && narrow.SequenceEqual(SecondBy(-60)) && wide.SequenceEqual(SecondBy(40)));
            await c.Wait(AppServices.Navigator.PopAsync());
            c.Pump(300);

            double[] Widths() => [.. Find<DataGrid>(c)!.Columns.Take(keys.Length).Select(column => Math.Round(column.ActualWidth))];

            double[] SecondBy(double change) => [before[0], before[1] + change, before[2], before[3]];

            async Task<double[]> DragAsync(double at, double by)
            {
                var header = Find<DataGridColumnHeader>(c, h => h.Content as string == L.T(keys[1]))!;
                var from = header.TranslatePoint(new Point(header.Bounds.Width * at - 2, header.Bounds.Height / 2), c.Window)!.Value;
                c.Window.MouseMove(from);
                c.Window.MouseDown(from, MouseButton.Left);
                c.Window.MouseMove(from + new Vector(by / 2, 0), RawInputModifiers.LeftMouseButton);
                c.Window.MouseMove(from + new Vector(by, 0), RawInputModifiers.LeftMouseButton);
                c.Window.MouseUp(from + new Vector(by, 0), MouseButton.Left);
                c.Pump(300);
                await c.Wait(table.ReloadAsync());
                c.Pump(300);
                return Widths();
            }
        }
    }

    /// <summary>카드를 길게 누르면(마우스는 오른쪽 단추) 상세 시트만 — 손가락을 떼도 누르기(바로 열기·시트)가 이어지지 않는다.</summary>
    private static async Task HoldAsync(CheckContext c)
    {
        foreach (var tapOpens in new[] { true, false })
        {
            var opened = 0;
            var table = new TableTab(
                () => Task.FromResult<IReadOnlyList<IReadOnlyDictionary<string, string>>>([new Dictionary<string, string> { ["name"] = "a" }]),
                [new TableColumn { Key = "name", HeaderKey = "Table_Name" }], "",
                [new TableAction { LabelKey = "Action_Edit", IconKey = "IconPencil", NeedsSelection = true, Run = (_, _) => Task.FromResult<string?>(null) }],
                open: (_, _) => opened++) { TapOpens = tapOpens };
            await c.Wait(AppServices.Navigator.PushViewAsync("표", table));
            c.WaitFor(() => Rows(c).Count == 1);
            Hold(c, RowOf(c, _ => true)!);
            var held = CloseAll();
            Click(c, RowOf(c, _ => true)!, MouseButton.Right);
            var right = CloseAll();
            var before = opened;
            Click(c, RowOf(c, _ => true)!);
            var tapped = CloseAll();
            c.Check(tapOpens ? "길게 누르기 — 누르면 바로 여는 목록" : "길게 누르기 — 누르면 시트가 뜨는 목록",
                "길게 누르기·오른쪽 단추는 시트 하나뿐 · 누르기는 평소대로", $"길게 {held} · 오른쪽 {right} · 누름 {tapped}, 열기 {before} → {opened}번",
                (held, right, before) == (1, 1, 0) && (tapped, opened) == (tapOpens ? (0, 1) : (1, 0)));
            await c.Wait(AppServices.Navigator.PopAsync());
            c.Pump(300);
        }

        // 하나씩 닫으며 몇 장이 떠 있었는지 센다
        int CloseAll()
        {
            RunTimers(c, 300);
            var sheets = 0;
            for (; AppServices.Dialogs.IsSheetOpen && sheets < 5; sheets++) CloseSheet(c);
            return sheets;
        }
    }

    // ------------------------------------------------------------ 데이터센터

    private static async Task SummaryAsync(CheckContext c)
    {
        if (!c.Desktop) OpenTab(c, "GuestTab_Summary");
        var view = Find<ClusterSummaryView>(c)!;
        var model = (ClusterSummaryViewModel)view.DataContext!;
        c.WaitFor(() => model.IsLoaded);
        c.Pump(500);
        c.Shot("dc-summary");
        c.Check("데이터센터 요약", "이름·쿼럼·합계 5칸·노드 2·HA 오류·Ceph 경고(꺼 둔 경고는 빼고)·백업 안 된 게스트",
            $"{model.Name}/{model.Quorum?.Name} · 칸 {model.Tiles.Count} · 노드 {model.Nodes.Count} · HA {model.Ha?.Name} · Ceph {model.Ceph?.Name} · " +
            string.Join(" / ", model.Problems.Select(p => p.Text)),
            model.Name == "pve-lab" && model.Tiles.Count == 5 && model.Nodes.Count == 2 && model.Problems.Any(p => p.Text.Contains("vm:101")) &&
            model.Problems.Count(p => p.Target as string == "ceph") == 1 && model.Problems.Any(p => p.Target as string == "backup"));

        // 노드를 누르면 그 노드 화면(PC 는 관리 창, 휴대폰은 상세)
        Click(c, Find<TextBlock>(c, t => t.Text == "pve2")!);
        c.Pump(500);
        c.Shot("dc-summary-node");
        var page = c.Nav.CurrentPage!;
        c.Check("요약에서 노드 열기", "pve2 화면", $"{page.Header} · {page.DataContext?.GetType().Name}",
            page.Header?.ToString()?.Contains("pve2") == true);
        await c.Wait(AppServices.Navigator.PopAsync());
        c.Pump(300);

        // HA 카드를 누르면 HA 탭
        var ha = Find<TextBlock>(c, t => t.Text == "HA")!;
        Click(c, ha);
        c.WaitFor(() => Find<TableTab>(c) is not null);
        c.Pump(500);
        c.Shot("dc-ha");
        c.Check("요약에서 HA 열기", "HA 상태 표에 오류가 보임", $"{Find<TextBlock>(c, t => t.Text == L.T("Tables_State_error"))?.Text}",
            Find<TextBlock>(c, t => t.Text == L.T("Tables_State_error")) is not null);
        if (!c.Desktop) await c.Wait(AppServices.Navigator.PopAsync()); // HA → 요약
        await CloseTabAsync(c);

        // Ceph 가 없는 클러스터는 카드가 없고 탭은 안내만
        c.Fake("ceph=none");
        c.Fake("ha_error=0");
        OpenTab(c, "DcTab_Ceph");
        c.Pump(500);
        c.Shot("dc-ceph-none");
        c.Fake("ceph=ok");
        await c.Wait(Find<CephStatusTab>(c)!.ReloadAsync());
        c.Pump(300);
        c.Shot("dc-ceph");
        c.Check("Ceph 상태", "경고 문장이 보임(JSON 아님)", $"{Find<TextBlock>(c, t => t.Text == "1 osds down")?.Text}",
            Find<TextBlock>(c, t => t.Text == "1 osds down") is not null);
        await CloseTabAsync(c);
    }

    private static async Task SearchAsync(CheckContext c)
    {
        OpenTab(c, "DcTab_Search");
        c.WaitFor(() => Find<TextBlock>(c, t => t.Text == "web-01") is not null);
        c.Pump(300);
        c.Shot("dc-search");
        var template = RowOf(c, r => r["description"] == "debian-12-template")!.GetVisualDescendants().OfType<TextBlock>()
            .Where(t => t.IsEffectivelyVisible && t.Text?.Length > 0).Select(t => t.Text).ToList();
        c.Check("검색의 템플릿", "꺼진 게스트가 아니라 템플릿", string.Join(" · ", template), template.Contains(L.T("MainWindow_43")));
        if (Find<DataGrid>(c) is { } grid)
        {
            grid.ScrollIntoView(Rows(c)[0], grid.Columns[^1]);
            c.Pump(300);
            c.Shot("dc-search-scrolled");
            double At(string text) => Find<TextBlock>(c, t => t.Text == text)!.TranslatePoint(default, grid)!.Value.X;
            var pool = grid.Columns.Any(column => column.IsVisible && column.Header as string == L.T("Table_Pool"));
            c.Check("옆으로 민 검색 표", "이름은 그대로 보이고, 모두 빈 풀 열은 없음", $"이름 {At("web-01"):0} · 업타임 {At(L.T("Table_Uptime")):0} · 풀 열 {pool}",
                At("web-01") > 0 && At(L.T("Table_Uptime")) < grid.Bounds.Width && !pool);
        }

        foreach (var (id, title) in new[] { ("qemu/100", "web-01"), ("node/pve2", "pve2"), ("storage/pve2/nas", "nas") })
        {
            Type(c, Find<TableTab>(c)!, title);
            OpenRow(c, row => row["id"] == id);
            c.WaitFor(() => c.Nav.CurrentPage?.Header?.ToString()?.Contains(title) == true);
            c.Pump(500);
            c.Shot("search-open-" + title);
            var page = c.Nav.CurrentPage!;
            c.Check($"검색 결과 열기 {id}", $"{title} 화면", $"{page.Header} · {page.DataContext?.GetType().Name ?? "관리 창"}",
                page.Header?.ToString()?.Contains(title) == true);
            await c.Wait(AppServices.Navigator.PopAsync());
            c.Pump(400);
        }

        await CloseTabAsync(c);
    }

    /// <summary>좁은 휴대폰에서 글자를 키워도 상태 칩이 [조건] 단추를 덮지 않는다.</summary>
    private static void Narrow(CheckContext c, Control tab, Button conditions)
    {
        var width = c.Window.Width;
        c.Window.Width = 360;
        var covered = new List<string>();
        foreach (var percent in new[] { 100, 130, 170 })
        {
            TextScale.UserPercent = percent;
            c.Pump(300);
            covered.AddRange(tab.GetVisualDescendants().OfType<RadioButton>().Where(chip => At(chip).Intersects(At(conditions))).Select(chip => $"{chip.Content} {percent}%"));
            if (percent == 130) c.Shot("tasks-narrow");
        }

        TextScale.UserPercent = 100;
        c.Window.Width = width;
        c.Pump(300);
        c.Check("좁은 화면의 상태 칩", "넘치면 다음 줄로 내려가고 [조건]을 덮지 않음", $"덮은 칩 [{string.Join(", ", covered)}]", covered.Count == 0);

        Rect At(Control control) => new(control.TranslatePoint(default, c.Window)!.Value, control.Bounds.Size);
    }

    /// <summary>작업 기록 — 요약의 '실패한 작업'에서 들어와 조건을 바꾸고, 더 보고, 로그를 연다.</summary>
    private static async Task TaskHistoryAsync(CheckContext c)
    {
        OpenTab(c, "GuestTab_Summary");
        c.WaitFor(() => Find<TextBlock>(c, IsFailedTasks) is not null);
        Click(c, Find<TextBlock>(c, IsFailedTasks)!);
        c.WaitFor(() => Rows(c).Count > 0);
        c.Pump(500);
        c.Shot("tasks-failed");
        var failed = Rows(c).Select(r => r.Source["status"]).ToList();
        c.Check("요약에서 실패한 작업", "지난 24시간에 실패한 것만", string.Join(" / ", failed),
            failed.Count == 5 && failed.TrueForAll(s => s is not ("OK" or "RUNNING")));

        // 조건을 지우고 [전체] — 100개씩 더 본다
        var tab = Find<TaskHistoryTab>(c)!;
        if (!c.Desktop)
        {
            var conditions = Find<Button>(c, b => b.Content as string == L.T("Tables_Conditions") + " 1")!;
            Narrow(c, tab, conditions);
            Click(c, conditions);
            c.Shot("tasks-conditions");
        }

        Click(c, ButtonOf(c, "Tables_ClearConditions")!);
        Click(c, Find<RadioButton>(c, r => r.Content as string == L.T("Cluster_FilterAll"))!);
        var count = () => Find<TextBlock>(c, t => t.Classes.Contains("DialogStatus") && t.Text?.Length > 0)?.Text;
        c.WaitFor(() => count()?.Contains("100") == true);
        c.Pump(300);
        c.Shot("tasks");
        var (first, total) = (count(), tab.GetVisualDescendants().OfType<TableTab>().First().Total);
        Click(c, ButtonOf(c, "Common_More")!);
        c.WaitFor(() => count()?.Contains("200") == true);
        c.Check("작업 기록 더 보기", "전체 개수(360개 넘음)와 함께 100개 → 200개", $"{first} → {count()}",
            total > 360 && first == L.T("Tables_CountOfTotal", 100, total) && count() == L.T("Tables_CountOfTotal", 200, total));

        // 유형·사용자·기간
        var choices = tab.GetVisualDescendants().OfType<ComboBox>().ToList();
        choices[0].IsDropDownOpen = true;
        c.Pump(400);
        c.Shot("tasks-types");
        choices[0].IsDropDownOpen = false;
        c.Pump(200);
        choices[0].SelectedItem = L.T("TaskType_vzdump");
        choices[1].SelectedIndex = 2;
        var user = tab.GetVisualDescendants().OfType<TextBox>().First(b => b.PlaceholderText == L.T("MainWindow_60"));
        Click(c, user);
        c.Window.KeyTextInput("BACKUP");
        RunTimers(c, 700);
        c.WaitFor(() => count()?.Contains("14") == true);
        c.Pump(300);
        c.Shot("tasks-filtered");
        c.Check("작업 기록 조건", "유형·사용자·기간을 서버가 함께 거름", $"{count()} · {string.Join(",", Rows(c).Select(r => r.Source["user"]).Distinct())}",
            count() == L.T("TableTab_Count", 14) && Rows(c).TrueForAll(r => r.Source["type"] == L.T("TaskType_vzdump") && r.Source["user"] == "backup@pve"));

        // 날짜를 직접 고르기 — 하루만
        choices[1].SelectedIndex = 4;
        c.Pump(300);
        var day = DateTime.Today.AddDays(-20);
        foreach (var date in tab.GetVisualDescendants().OfType<CalendarDatePicker>()) date.SelectedDate = day;
        c.WaitFor(() => count() == L.T("TableTab_Count", 2));
        var picker = tab.GetVisualDescendants().OfType<CalendarDatePicker>().First();
        picker.IsDropDownOpen = true;
        c.Pump(400);
        c.Shot("tasks-dates");
        picker.IsDropDownOpen = false;
        c.Pump(200);
        c.Check("작업 기록 날짜", "고른 하루의 백업 둘(노드마다 하나)", $"{count()} · {Rows(c)[0]["start"]}",
            count() == L.T("TableTab_Count", 2) && Rows(c).TrueForAll(r => r["start"].StartsWith(day.ToString("yyyy-MM-dd"))));

        // 행을 열면 로그
        OpenRow(c, r => r["node"] == "pve2");
        c.WaitFor(() => c.Nav.CurrentPage?.DataContext is TaskLogViewModel);
        c.Pump(400);
        var log = c.Nav.CurrentPage?.DataContext as TaskLogViewModel;
        c.Check("작업 기록에서 로그", "pve2 의 백업 로그", $"{log?.Title} · {log?.TaskItem.Node}", log?.TaskItem is { Node: "pve2", Type: "vzdump" });
        await c.Wait(AppServices.Navigator.PopAsync());
        c.Pump(400);

        // 도는 작업만 멈출 수 있고, 상태는 어디서나 같은 말이다
        Click(c, ButtonOf(c, "Tables_ClearConditions")!);
        Click(c, Find<RadioButton>(c, r => r.Content as string == L.T("TaskStatus_Running"))!);
        c.WaitFor(() => count() == L.T("TableTab_Count", 1));
        c.Pump(300); // 줄이 다시 놓인 뒤 누른다
        var (canStop, running) = (CanStop(c, _ => true), await StatusWordsAsync(c, _ => true));
        Click(c, Find<RadioButton>(c, r => r.Content as string == L.T("Cluster_FilterAll"))!);
        c.WaitFor(() => count()?.Contains("100") == true);
        c.Pump(300);
        var (canStopDone, ok) = (CanStop(c, r => r["status"] == "OK"), await StatusWordsAsync(c, r => r["status"] == "OK"));
        c.Check("작업 중지 단추", "도는 작업에서만 눌림(휴대폰은 시트에 나옴)", $"진행 중 {canStop} · 끝난 작업 {canStopDone}", canStop && !canStopDone);
        c.Check("작업 상태의 말", $"{(c.Desktop ? "칸 · 툴팁 · 값 복사" : "카드의 칩 · 시트의 칩 · 시트의 줄")}에 같은 말",
            $"{string.Join(",", running)} · {string.Join(",", ok)}",
            running is [_, _, _] && running.TrueForAll(w => w == L.T("TaskStatus_Running")) && ok is [_, _, _] && ok.TrueForAll(w => w == L.T("TaskStatus_Ok")));

        c.Fake("tasks_down=pve2"); // 응답하지 않는 노드는 알린다
        await c.Wait(tab.GetVisualDescendants().OfType<TableTab>().First().ReloadAsync());
        c.Pump(300);
        c.Shot("tasks-node-down");
        var notice = Find<TextBlock>(c, t => t.Text == L.T("Tables_TasksMissing", "pve2"));
        c.Check("응답 없는 노드", "나머지는 보이고 못 읽은 노드 이름을 알림", $"{notice?.Text} · {Rows(c).Count}줄", notice is not null && Rows(c).Count > 0);
        c.Fake("tasks_down=-");
        await CloseTabAsync(c);
        if (c.Desktop) OpenTab(c, "GuestTab_Summary");
        c.WaitFor(() => Find<TextBlock>(c, IsFailedTasks) is null);
        c.Check("요약에서 본 실패", "돌아오면 문제에서 빠짐", Find<TextBlock>(c, IsFailedTasks)?.Text ?? "없음", Find<TextBlock>(c, IsFailedTasks) is null);
        if (!c.Desktop) await c.Wait(AppServices.Navigator.PopAsync()); // 작업 기록 → 요약 → 메뉴
        c.Pump(300);

        static bool IsFailedTasks(TextBlock text) => Enumerable.Range(1, 9).Any(n => text.Text == L.T("Problem_TasksFailed", n));
    }

    /// <summary>게스트의 작업 기록 — 노드·클러스터와 같은 화면이라 더 보고, 거르고, 저절로 새로 읽고, 도는 작업만 멈춘다.</summary>
    private static async Task GuestTasksAsync(CheckContext c)
    {
        c.Fake("guest_tasks=150");
        await Screen.OpenAsync(c, 100, "tasks");
        c.WaitFor(() => Rows(c).Count > 0);
        c.Pump(300);
        c.Shot("guest-tasks");
        var tab = Find<TaskHistoryTab>(c)!;
        var table = tab.GetVisualDescendants().OfType<TableTab>().First();
        var (first, firstExpected) = (Status(), L.T("Tables_CountOfTotal", 100, table.Total));
        Click(c, ButtonOf(c, "Common_More")!);
        c.WaitFor(() => Status() == L.T("TableTab_Count", table.Total));
        var (all, allExpected) = (Status(), L.T("TableTab_Count", table.Total));
        c.Fake("guest_tasks=151"); // 예약 작업처럼 이 앱이 시작하지 않은 것
        for (var i = 0; i < 24 && Status() == all; i++) RunTimers(c, 500);
        c.Check("게스트 작업 기록", "100개 → 더 보기로 모두 → 다른 곳에서 시작한 작업도 저절로 나타남", $"{first} → {all} → {Status()}",
            table.Total > 150 && first == firstExpected && all == allExpected && Status() == L.T("TableTab_Count", table.Total) && Status() != all);

        if (!c.Desktop) Click(c, ButtonOf(c, "Tables_Conditions")!);
        tab.GetVisualDescendants().OfType<ComboBox>().First().SelectedItem = L.T("TaskType_qmsnapshot");
        Click(c, tab.GetVisualDescendants().OfType<TextBox>().First(b => b.PlaceholderText == L.T("MainWindow_60")));
        c.Window.KeyTextInput("backup");
        RunTimers(c, 700);
        c.WaitFor(() => Status() == L.T("TableTab_Count", 51));
        c.Pump(300);
        c.Shot("guest-tasks-filtered");
        c.Check("게스트 작업 기록 조건", "유형·사용자로 이 게스트의 작업을 거름", $"{Status()}",
            Status() == L.T("TableTab_Count", 51) && Rows(c).TrueForAll(r => r.Source["user"] == "backup@pve"));

        var upid = Rows(c)[0].Source["upid"];
        if (c.Desktop)
        {
            Click(c, RowOf(c, r => r["upid"] == upid)!, MouseButton.Right);
            ClickMenu(c, "Mb_CopyTaskNumber");
        }
        else
        {
            Hold(c, RowOf(c, r => r["upid"] == upid)!); // 누르면 로그가 열린다
            c.Shot("guest-tasks-copy");
            Click(c, WindowButton(c, "Mb_CopyTaskNumber")!);
        }

        var number = await ClipboardAsync(c);
        c.Check("작업 번호 복사", "줄의 메뉴(휴대폰은 상세 시트)에서 그 작업의 번호", number, number == upid);
        Click(c, ButtonOf(c, "Tables_ClearConditions")!);
        RunTimers(c, 500); // 사용자 칸은 적기를 멈춘 뒤에 거른다
        if (!c.Desktop) Click(c, ButtonOf(c, "Tables_Conditions")!);

        // 이 앱에서 시작한 작업은 바로 나타난다 — 묻고 멈춘다
        c.Fake("power_ms=60000");
        var guest = c.Cluster.Guests.First(g => g.VmId == 100);
        Task<string> reboot;
        using (WriteConfirmation.Begin("test", confirmed: true)) reboot = c.Session.Api.RebootGuestAsync(guest.Node, guest.Kind, guest.VmId);
        await c.Wait(reboot);
        c.WaitFor(() => RowOf(c, IsReboot) is not null);
        c.Pump(300);
        var (canStop, canStopDone) = (CanStop(c, IsReboot), CanStop(c, r => r["status"] == "OK"));
        if (c.Desktop) Click(c, RowOf(c, IsReboot)!);
        else Hold(c, RowOf(c, IsReboot)!); // 누르면 로그가 열린다
        c.Shot("guest-tasks-stop");
        var stop = WindowButton(c, "Tables_StopTask")!;
        var at = stop.TranslatePoint(new Point(stop.Bounds.Width / 2, stop.Bounds.Height / 2), c.Window)!.Value;
        c.Window.MouseMove(at);
        c.Window.MouseDown(at, MouseButton.Left);
        c.Pump(1100); // 걸린 시간이 달라져 표가 새로 그려진다
        await c.Wait(tab.RefreshAsync()); // 누르고 있는 사이에 저절로 새로 읽어도 눌린다
        c.Window.MouseUp(at, MouseButton.Left);
        c.Pump(150);
        c.WaitFor(() => AppServices.Dialogs.Current is not null);
        var question = AppServices.Dialogs.Current?.Message;
        AppServices.Dialogs.Current?.ConfirmCommand.Execute(null);
        c.WaitFor(() => Status() == L.T("TasksTab_Stopped"));
        c.Pump(300);
        var still = RowOf(c, IsReboot) is not null;
        c.Shot("guest-tasks-stopped");
        c.Check("게스트의 작업 멈추기", "도는 작업만, 무엇을 멈출지 묻고 · 멈춘 줄은 '중단됨'", $"진행 중 {canStop} · 끝난 작업 {canStopDone} · '{question}' · {Status()} · 아직 돎 {still}",
            canStop && !canStopDone && question?.Contains(L.T("TaskType_qmreboot")) == true && Status() == L.T("TasksTab_Stopped") && !still &&
            Find<TextBlock>(c, t => t.Text == L.T("TaskStatus_Aborted")) is not null);
        c.Fake("power_ms=1500");
        c.Fake("guest_tasks=0");
        await Screen.BackAsync(c);

        string? Status() => StatusLine(c)?.Text;

        bool IsReboot(IReadOnlyDictionary<string, string> row) =>
            row["type"].StartsWith(L.T("TaskType_qmreboot")) && StatusNames.TaskLevel(row["status"]) == StatusLevel.Busy;
    }

    /// <summary>옵션 줄의 메뉴(PC 는 오른쪽 클릭, 휴대폰은 길게 누르기)에 고치는 단추는 하나다. 두 번 누르기(휴대폰은 누르기)도 고친다.</summary>
    private static async Task OptionMenuAsync(CheckContext c)
    {
        await Screen.OpenAsync(c, 100, "options");
        c.WaitFor(() => Rows(c).Count > 0);
        c.Pump(300);
        List<string?> items;
        if (c.Desktop)
        {
            Click(c, RowOf(c, IsName)!, MouseButton.Right);
            c.Pump(300);
            c.Shot("option-menu");
            items = [.. c.Window.GetVisualDescendants().OfType<MenuItem>().Where(m => m.IsEffectivelyVisible).Select(m => m.Header as string)];
            Key(c, Avalonia.Input.Key.Escape);
        }
        else
        {
            Hold(c, RowOf(c, IsName)!);
            c.Shot("option-menu");
            items = [.. ((Control)AppServices.Dialogs.Sheet!).GetVisualDescendants().OfType<Button>().Where(b => b.IsEffectivelyVisible).Select(b => b.Content as string)];
            CloseSheet(c);
        }

        var closed = !AppServices.Dialogs.IsSheetOpen;
        OpenRow(c, IsName);
        c.Pump(400);
        string[] expected = !c.Desktop ? [L.T("ServerManagerWindow_03"), L.T("Common_Close")]
            : PlatformInfo.IsTouch ? [L.T("ServerManagerWindow_03"), L.T("Dialog_Details"), L.T("Tables_CopyValue"), L.T("Tables_CopyRow")]
            : [L.T("ServerManagerWindow_03"), L.T("Tables_CopyValue"), L.T("Tables_CopyRow")];
        c.Check("옵션 줄의 메뉴", $"{string.Join(" · ", expected)} · 닫으면 끝 · 누르면 편집 창",
            $"{string.Join(" · ", items)} · 닫힘 {closed} · {AppServices.Dialogs.Sheet?.GetType().Name}",
            items.SequenceEqual(expected) && closed && AppServices.Dialogs.Sheet is FormSheet);
        CloseSheet(c);
        await Screen.BackAsync(c);

        static bool IsName(IReadOnlyDictionary<string, string> row) => row["_key"] == "name";
    }

    /// <summary>휴대폰의 저장소 목록 — 유형과 콘텐츠는 서버의 낱말(lvmthin, images) 대신 PC 와 같은 이름으로.</summary>
    private static void StorageCards(CheckContext c)
    {
        Click(c, Find<TabItem>(c, t => t.Header as string == L.T("Cluster_TabStorage"))!);
        c.Pump(400);
        c.Shot("storage-cards");
        var texts = c.Nav.CurrentPage!.GetVisualDescendants().OfType<TextBlock>().Where(t => t.IsEffectivelyVisible)
            .Select(t => t.Inlines?.Text ?? t.Text ?? "").ToList();
        string[] expected = [$"pve1 · {L.T("StorageType_LvmThin")}", $"{L.T("StorageContent_Images")}, {L.T("StorageContent_rootdir")}", $"pve1 · {L.T("StorageType_Dir")}"];
        c.Check("저장소 카드", string.Join(" / ", expected), string.Join(" / ", texts.Where(t => t.Contains("pve") || t.Contains(','))),
            expected.All(texts.Contains) && !texts.Exists(t => t.Contains("lvmthin") || t.Contains("rootdir") || t.Contains("vztmpl")));
        Click(c, Find<TabItem>(c, t => t.Header as string == L.T("Cluster_TabGuests"))!);
        c.Pump(300);
    }

    // ------------------------------------------------------------ 메뉴

    /// <summary>묶음 제목 · 방향키 · 보던 탭 기억(PC) · 휴대폰 제목과 확인 문구의 노드 이름.</summary>
    private static async Task MenuAsync(CheckContext c)
    {
        var nodes = c.Cluster.Nodes.ToDictionary(n => n.Node);
        ((NavWindow)FeatureRegistry.Node!(c.Session, nodes["pve1"])).Show();
        c.Pump(500);
        c.Shot("menu-node");
        var menu = Menu(c);
        var titles = menu.Items.OfType<ListBoxItem>().Where(i => !i.IsEnabled).ToList();
        Click(c, titles[1]);
        c.Check("묶음 제목", "메뉴가 묶음으로 나뉘고 제목은 눌리지 않음",
            $"{string.Join(" · ", titles.Select(t => (t.Content as TextBlock)?.Text))} · 고른 것 {menu.SelectedIndex}",
            titles.Count == 4 && menu.SelectedIndex != menu.Items.IndexOf(titles[1]));

        OpenTab(c, "NodeTab_Services");
        c.WaitFor(() => RowOf(c, r => r["name"] == "pveproxy") is not null);
        c.Shot("menu-services");
        if (!c.Desktop)
            c.Check("휴대폰 제목", "탭 이름과 노드 이름", $"{(c.Nav.CurrentPage as ContentPage)?.Header}",
                (c.Nav.CurrentPage as ContentPage)?.Header as string == $"{L.T("NodeTab_Services")} · pve1");

        Click(c, RowOf(c, r => r["name"] == "corosync")!);
        c.Pump(300);
        c.Shot("menu-service-actions");
        var canStart = WindowButton(c, "NodeServices_Start") is not null;
        Click(c, WindowButton(c, "NodeServices_Stop")!);
        c.WaitFor(() => AppServices.Dialogs.Current is not null);
        c.Shot("menu-service-confirm");
        var question = AppServices.Dialogs.Current?.Message;
        AppServices.Dialogs.Current?.CancelCommand.Execute(null);
        c.Pump(300);
        c.Check("서비스 중지 확인", "켜진 서비스는 시작할 수 없고, 어느 노드의 서비스인지 묻는다", $"시작 {canStart} · '{question}'",
            !canStart && question?.Contains("pve1") == true && question.Contains("corosync"));
        await CloseTabAsync(c);

        if (c.Desktop)
        {
            OpenTab(c, "NodeTab_Subscription"); // '시스템' 묶음의 마지막 — 아래 방향키는 제목을 건너 다음 묶음으로
            Key(c, Avalonia.Input.Key.Down);
            var next = ((menu.SelectedItem as ListBoxItem)?.Tag as NavTab)?.Id;
            OpenTab(c, "NodeTab_Disks");
            await c.Wait(AppServices.Navigator.PopAsync());
            ((NavWindow)FeatureRegistry.Node!(c.Session, nodes["pve2"])).Show();
            c.Pump(800);
            c.Shot("menu-node-last-tab");
            var item = (ListBoxItem)Menu(c).SelectedItem!;
            var bottom = item.TranslatePoint(new Point(0, item.Bounds.Height), c.Window)?.Y;
            c.Check("보던 탭", "방향키는 제목을 건너뛰고, 다른 노드를 열면 보던 탭이 보이는 자리에서 시작",
                $"구독 아래 {next} · pve2 는 {((NavTab)item.Tag!).Id}, 아래 끝 {bottom:0}",
                next == "network" && ((NavTab)item.Tag!).Id == "disks" && bottom <= c.Window.Height);
        }

        await c.Wait(AppServices.Navigator.PopAsync());
    }

    // ------------------------------------------------------------ 도우미

    private static T? Find<T>(CheckContext c, Func<T, bool>? where = null) where T : Control
    {
        return c.Nav.CurrentPage!.GetVisualDescendants().OfType<T>()
            .FirstOrDefault(x => x.IsEffectivelyVisible && (where is null || where(x)));
    }

    private static Button? ButtonOf(CheckContext c, string labelKey)
    {
        return Find<Button>(c, b => ToolTip.GetTip(b) as string == L.T(labelKey) || b.Content as string == L.T(labelKey));
    }

    /// <summary>지금 누를 수 있는 단추 — 아래에서 올라온 시트까지 찾는다.</summary>
    private static Button? WindowButton(CheckContext c, string labelKey)
    {
        return c.Window.GetVisualDescendants().OfType<Button>().FirstOrDefault(b =>
            b is { IsEffectivelyVisible: true, IsEffectivelyEnabled: true } &&
            (ToolTip.GetTip(b) as string == L.T(labelKey) || b.Content as string == L.T(labelKey)));
    }

    /// <summary>표 아래의 상태 줄.</summary>
    private static TextBlock? StatusLine(CheckContext c)
    {
        return Find<TextBlock>(c, t => t.Classes.Contains("DialogStatus") && t.Text?.Length > 0);
    }

    /// <summary>탐색 창의 메뉴.</summary>
    private static ListBox Menu(CheckContext c)
    {
        return Find<ListBox>(c, list => list.Classes.Contains("nav"))!;
    }

    /// <summary>탐색 창의 메뉴를 이름으로 누른다 — PC 는 오른쪽에, 휴대폰은 새 화면으로 열린다.</summary>
    private static void OpenTab(CheckContext c, string labelKey)
    {
        var menu = Menu(c);
        var item = menu.Items.OfType<ListBoxItem>().First(i => i.Tag is NavTab tab && tab.LabelKey == labelKey);
        menu.ScrollIntoView(item); // 화면 밖 항목은 아직 만들어지지 않았다
        c.Pump(100);
        Click(c, item);
        c.Pump(400);
    }

    private static async Task CloseTabAsync(CheckContext c)
    {
        if (!c.Desktop) await c.Wait(AppServices.Navigator.PopAsync());
        c.Pump(300);
    }

    /// <summary>기다리는 동안 타이머(주기 새로 고침·툴팁)도 돌게 한다 — Pump 는 타이머를 돌리지 않는다.</summary>
    internal static void RunTimers(CheckContext c, int ms)
    {
        var frame = new DispatcherFrame();
        using var end = new Timer(_ => frame.Continue = false, null, ms, Timeout.Infinite);
        Dispatcher.UIThread.PushFrame(frame);
        c.Pump(50);
    }

    /// <summary>화면에 보이는 행들(위에서부터).</summary>
    private static List<TableRow> Rows(CheckContext c)
    {
        return c.Nav.CurrentPage!.GetVisualDescendants().OfType<Control>()
            .Where(x => x is DataGridRow or ListBoxItem && x.IsEffectivelyVisible && x.DataContext is TableRow)
            .Select(x => (Row: (TableRow)x.DataContext!, x.TranslatePoint(default, c.Window)!.Value.Y))
            .OrderBy(x => x.Y).Select(x => x.Row).ToList();
    }

    private static object RowNamed(DataGrid grid, string name)
    {
        return grid.ItemsSource!.Cast<TableRow>().First(r => r["name"] == name);
    }

    private static string? Selected(DataGrid grid)
    {
        return (grid.SelectedItem as TableRow)?["name"];
    }

    private static void ClickHeader(CheckContext c, string labelKey)
    {
        Click(c, Find<DataGridColumnHeader>(c, h => h.Content as string == L.T(labelKey))!);
        c.Pump(200);
    }

    /// <summary>떠 있는 메뉴에서 항목을 누른다(메뉴는 창 위 겹침 층에 있다).</summary>
    private static void ClickMenu(CheckContext c, string labelKey)
    {
        c.Pump(200);
        var item = TopLevel.GetTopLevel(c.Window)!.GetVisualDescendants().OfType<MenuItem>()
            .First(m => m.IsEffectivelyVisible && m.Header as string == L.T(labelKey));
        Click(c, item);
        c.Pump(300);
    }

    private static async Task<string> ClipboardAsync(CheckContext c)
    {
        var text = c.Window.Clipboard!.TryGetTextAsync();
        await c.Wait(text);
        return text.Result ?? "";
    }

    /// <summary>표의 한 행(PC)·카드(휴대폰).</summary>
    private static Control? RowOf(CheckContext c, Func<IReadOnlyDictionary<string, string>, bool> match)
    {
        return Find<Control>(c, x => x is DataGridRow or ListBoxItem && x.DataContext is TableRow row && match(row.Source));
    }

    /// <summary>행을 연다 — PC 는 두 번 누르기, 휴대폰은 카드 누르기.</summary>
    private static void OpenRow(CheckContext c, Func<IReadOnlyDictionary<string, string>, bool> match)
    {
        Click(c, RowOf(c, match)!);
        if (c.Desktop) Click(c, RowOf(c, match)!);
    }

    /// <summary>손가락으로 길게 눌렀다 뗀다.</summary>
    private static void Hold(CheckContext c, Control target)
    {
        target.BringIntoView();
        c.Pump(100);
        var at = target.TranslatePoint(new Point(target.Bounds.Width / 2, target.Bounds.Height / 2), c.Window)!.Value;
        var finger = c.Window.TouchBegin(at, RawInputModifiers.None);
        RunTimers(c, 900);
        c.Window.TouchEnd(finger, at, RawInputModifiers.None);
        RunTimers(c, 400);
    }

    private static void CloseSheet(CheckContext c)
    {
        if (AppServices.Dialogs.IsSheetOpen) AppServices.Dialogs.HandleBack();
        RunTimers(c, 400);
    }

    /// <summary>이 작업을 멈출 수 있는지 — PC 는 고르면 위의 단추가 켜지고, 휴대폰은 길게 눌러 연 시트에 나온다.</summary>
    private static bool CanStop(CheckContext c, Func<IReadOnlyDictionary<string, string>, bool> match)
    {
        if (c.Desktop) Click(c, RowOf(c, match)!);
        else Hold(c, RowOf(c, match)!);
        var can = WindowButton(c, "Tables_StopTask") is not null;
        CloseSheet(c);
        return can;
    }

    /// <summary>한 작업의 상태를 이르는 말 — PC 는 칸·툴팁·값 복사, 휴대폰은 카드의 칩·시트의 칩·시트의 줄.</summary>
    private static async Task<List<string?>> StatusWordsAsync(CheckContext c, Func<IReadOnlyDictionary<string, string>, bool> match)
    {
        if (c.Desktop)
        {
            var cell = RowOf(c, match)!.GetVisualDescendants().OfType<TextBlock>().First(t => t.IsEffectivelyVisible && t.Text?.Length > 0);
            var at = cell.TranslatePoint(new Point(5, 5), c.Window)!.Value;
            c.Window.MouseMove(at);
            c.Window.MouseMove(at + new Vector(2, 0));
            c.Pump(100);
            var tip = ToolTip.GetTip(cell) as string ?? cell.Text; // 칸에 다 보이면 툴팁이 없다
            Click(c, cell, MouseButton.Right);
            ClickMenu(c, "Tables_CopyValue");
            return [cell.Text, tip, await ClipboardAsync(c)];
        }

        var chip = Chip(RowOf(c, match)!);
        Hold(c, RowOf(c, match)!);
        var sheet = (Control)AppServices.Dialogs.Sheet!;
        var label = sheet.GetVisualDescendants().OfType<TextBlock>().First(t => t.Text == L.T("MainWindow_42"));
        List<string?> words = [chip, Chip(sheet), label.GetVisualParent()!.GetVisualDescendants().OfType<TextBlock>().Last().Text];
        CloseSheet(c);
        return words;

        static string? Chip(Control root) => root.GetVisualDescendants().OfType<TextBlock>().First(t => t.Parent is Border { CornerRadius.TopLeft: 10 }).Text;
    }

    private static void Click(CheckContext c, Control target, MouseButton button = MouseButton.Left)
    {
        target.BringIntoView();
        c.Pump(100);
        var at = target.TranslatePoint(new Point(target.Bounds.Width / 2, target.Bounds.Height / 2), c.Window)!.Value;
        c.Window.MouseMove(at);
        c.Window.MouseDown(at, button);
        c.Window.MouseUp(at, button);
        c.Pump(150);
    }

    private static void Key(CheckContext c, Key key, RawInputModifiers modifiers = RawInputModifiers.None)
    {
        c.Window.KeyPress(key, modifiers, PhysicalKey.None, null);
        c.Window.KeyRelease(key, modifiers, PhysicalKey.None, null);
        c.Pump(150);
    }

    /// <summary>찾기·필터 칸을 비우고 글자를 넣는다.</summary>
    private static void Type(CheckContext c, Control root, string text)
    {
        var box = root.GetVisualDescendants().OfType<TextBox>().First(b => b.IsEffectivelyVisible);
        Click(c, box);
        box.SelectAll();
        if (text.Length == 0) Key(c, Avalonia.Input.Key.Delete);
        else c.Window.KeyTextInput(text);
        c.Pump(300);
    }

    private static string? CountText(LogView log)
    {
        return log.GetVisualDescendants().OfType<TextBlock>().Where(t => t.IsEffectivelyVisible)
            .Select(t => t.Text).FirstOrDefault(t => t?.Contains('/') == true && t.Length < 10);
    }

    /// <summary>화면에 보이는 줄 번호들.</summary>
    private static List<int> Shown(LogView log)
    {
        return ShownLines(log).Select(l => l.Index).ToList();
    }

    private static List<LogLine> ShownLines(LogView log)
    {
        var view = log.GetVisualDescendants().OfType<ScrollViewer>().First(s => s.Content is ItemsControl);
        return log.GetVisualDescendants().OfType<LogLine>()
            .Where(l => l.IsEffectivelyVisible && l.TranslatePoint(default, view) is { } at && at.Y > -1 &&
                        at.Y + l.Bounds.Height <= view.Bounds.Height + 1)
            .OrderBy(l => l.Index).ToList();
    }
}
