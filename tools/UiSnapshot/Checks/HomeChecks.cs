using System.ComponentModel;
using Avalonia;
using Avalonia.Collections;
using Avalonia.Controls;
using Avalonia.VisualTree;
using ProxmoxClient.Core.Models;
using ProxmoxClient.UI.Localization;
using ProxmoxClient.UI.Services;
using ProxmoxClient.UI.ViewModels;
using ProxmoxClient.UI.Views.Controls;
using ProxmoxClient.UI.Views.Datacenter;
using static UiSnapshot.Checks.Screen;

namespace UiSnapshot.Checks;

/// <summary>메인 목록과 클러스터 상태 — 긴 목록에서 보던 자리와 새로 찾은 목록의 처음, 답이 늦는 서버, 꺼진 노드의 게스트, 지워진 게스트, 빈 서버, 긴 노드 이름.</summary>
public static class HomeChecks
{
    private const int TasksSection = 3;
    private static CheckContext _c = null!;

    public static async Task RunAsync(CheckContext c)
    {
        _c = c;
        c.Fake("extra_guests=60");
        await RefreshAsync();
        if (c.Desktop)
        {
            c.Fake("running=" + string.Join(',', Enumerable.Range(5000, 40)), "main2");
            await RefreshAsync();
            TablesStartAtTop();
            c.Fake("running=", "main2");
        }
        else
        {
            await ReturnsToPlaceAsync();
            await ListsStartAtTopAsync();
        }

        c.Fake("bulk=0", "main2");
        await RefreshAsync();
        await TellsSlowServerAsync();
        await KeepsOfflineGuestsAsync();
        await FitsLongNodeNameAsync();
        await StopsAskingDeletedGuestAsync();
        if (c.Desktop) return;

        await TellsDeletedGuestAsync();
        await OffersCreateOnEmptyServerAsync();
    }

    private static async Task RefreshAsync()
    {
        await _c.Wait(StartRefresh());
        _c.Pump(400);
    }

    private static Task StartRefresh() => _c.Main is { } main ? main.RefreshCommand.ExecuteAsync(null) : _c.Cluster.RefreshCommand.ExecuteAsync(null);

    // ---- 휴대폰: 열어 보고 돌아온 자리

    /// <summary>줄마다 높이가 다르다(켜진 게스트에는 사용량 막대가 있다) — 돌아올 때 자리를 어림하면 누른 줄이 밀린다.</summary>
    private static async Task ReturnsToPlaceAsync()
    {
        foreach (var y in new[] { 200, 425, 1500, 2490 }) await OpenAndReturnAsync($"게스트 {y}", y);

        _c.Fake("running=" + string.Join(',', Enumerable.Range(5000, 12)), "main2");
        await RefreshAsync();
        _c.Cluster.SectionIndex = TasksSection;
        _c.Pump(700);
        await OpenAndReturnAsync("작업", 500);
        _c.Fake("running=", "main2");
        _c.Cluster.SectionIndex = 0;
        _c.Pump(700);
        List.Offset = default;
        await RefreshAsync();
    }

    private static async Task OpenAndReturnAsync(string name, double y)
    {
        List.Offset = new Vector(0, y);
        _c.Pump(500);
        var row = Rows.First(r => Top(r) > 420);
        var (item, before) = (row.DataContext, Top(row));
        Tap(_c, row);
        _c.Pump(700);
        var opened = _c.Nav.CurrentPage?.DataContext != _c.Cluster;
        await BackAsync(_c);
        _c.Shot($"home-return-{name.Replace(' ', '-')}");
        var after = Rows.Where(r => r.DataContext == item).Select(Top).FirstOrDefault(double.NaN);
        _c.Check($"{name} 열어 보고 돌아오기", $"누른 줄이 그 자리({before:F0})에", $"연 화면 {opened} · {after:F0}", opened && Math.Abs(after - before) < 1);
    }

    // ---- 찾는 말·거르기·정렬·묶기를 바꾸면 맨 위부터

    private static async Task ListsStartAtTopAsync()
    {
        var cluster = _c.Cluster;
        await StepAsync("찾는 말", () => cluster.SearchText = "bulk", "5000", () => cluster.SearchText = string.Empty);
        await StepAsync("거르기", () => cluster.FilterStopped = true, "102", () => cluster.FilterAll = true);
        await StepAsync("정렬", () => cluster.Options = cluster.Options with { Sort = GuestSort.Name }, "5000", () => cluster.Options = new GuestListOptions());
        await StepAsync("묶기", () => cluster.Grouping = GuestGrouping.Node, "pve1", () => cluster.Grouping = GuestGrouping.None);

        cluster.SectionIndex = TasksSection;
        _c.Pump(700);
        List.Offset = new Vector(0, 300);
        _c.Pump(400);
        cluster.TaskFilterFailed = true;
        cluster.TaskFilterAll = true;
        _c.Pump(400);
        _c.Check("작업 거르기", "맨 위부터", $"{List.Offset.Y:F0}", List.Offset.Y == 0);
        cluster.SectionIndex = 0;
        _c.Pump(700);

        async Task StepAsync(string name, Action change, string first, Action undo)
        {
            List.Offset = new Vector(0, 2490);
            _c.Pump(400);
            change();
            _c.Pump(400);
            _c.Shot($"home-top-{name.Replace(' ', '-')}");
            _c.Check($"{name} 바꾼 목록", $"맨 위에 {first}", Shown(), List.Offset.Y == 0 && NameOf(Rows.First()) == first);

            List.Offset = new Vector(0, 1500);
            _c.Pump(400);
            var kept = Shown();
            await RefreshAsync();
            _c.Check($"{name} 뒤 새로 고침", $"보던 자리 {kept}", Shown(), Shown() == kept);
            undo();
            _c.Pump(400);
        }

        string Shown() => string.Join(" ", Rows.Where(r => Top(r) > Top(List)).Take(3).Select(NameOf));
    }

    private static void TablesStartAtTop()
    {
        var main = _c.Main!;
        var guests = Visible<DataGrid>(_c).First(g => g.Name == "GuestGrid");
        Step(guests, "찾는 말", () => main.GuestQuery = "bulk", "5000", () => main.GuestQuery = string.Empty);
        Step(guests, "거르기", () => main.IsFilterStopped = true, "102", () => main.IsFilterAll = true);
        Step(guests, "묶기", () => main.GroupingIndex = (int)GuestGrouping.Node, "pve1", () => main.GroupingIndex = 0);
        Step(guests, "정렬", () => ClickHeader(guests, L.T("MainWindow_40")), "5000", () => ClickHeader(guests, "VMID"));

        main.NavIndex = TasksSection;
        _c.Pump(500);
        var tasks = Visible<DataGrid>(_c).First(g => g.Name == "TaskGrid");
        tasks.ScrollIntoView(main.VisibleTasks[^1], null);
        _c.Pump(400);
        main.TaskQuery = "bulk-50";
        _c.Pump(400);
        _c.Check("작업을 찾은 표", "맨 위에 첫 작업", Shown(tasks), Shown(tasks).StartsWith(main.VisibleTasks[0].Id));
        main.TaskQuery = string.Empty;
        main.NavIndex = 0;
        _c.Pump(500);

        void Step(DataGrid table, string name, Action change, string first, Action undo)
        {
            table.ScrollIntoView(main.Guests.First(g => g.VmId == 5045), null);
            _c.Pump(400);
            var before = Shown(table);
            change();
            _c.Pump(400);
            _c.Shot($"home-top-{name.Replace(' ', '-')}");
            _c.Check($"{name} 바꾼 표", $"맨 위에 {first}", $"{before} → {Shown(table)}", Shown(table).Split(' ')[0] == first);
            undo();
            _c.Pump(400);
        }
    }

    private static void ClickHeader(DataGrid table, string text) =>
        ClickAt(_c, table.GetVisualDescendants().OfType<DataGridColumnHeader>().First(h => h.IsEffectivelyVisible && LabelOf(h) == text));

    /// <summary>표의 맨 위 줄들 — 제목 줄은 묶음의 이름.</summary>
    private static string Shown(DataGrid table) => string.Join(" ", table.GetVisualDescendants().OfType<Control>()
        .Where(r => r is DataGridRow or DataGridRowGroupHeader && r.IsEffectivelyVisible && r.TranslatePoint(new Point(0, r.Bounds.Height / 2), table)!.Value.Y > 30)
        .OrderBy(Top).Take(3).Select(NameOf));

    private static string NameOf(Control row) => row.DataContext switch
    {
        PveResource guest => $"{guest.VmId}",
        PveTask task => task.Id,
        DataGridCollectionViewGroup { Key: GuestGroup group } => group.Title,
        GuestGroup group => group.Title,
        var other => $"{other}"
    };

    // ---- 답이 늦는 서버

    private static async Task TellsSlowServerAsync()
    {
        INotifyPropertyChanged model = _c.Main is { } main ? main : _c.Cluster;
        var changes = 0;
        model.PropertyChanged += CountSlow;
        for (var i = 0; i < 3; i++) await RefreshAsync();
        model.PropertyChanged -= CountSlow;
        _c.Check("빨리 끝난 새로 고침", "기다리는 표시가 켜지지 않는다", $"{changes}번 바뀜", changes == 0);

        var before = Shown();
        _c.Fake("resources_delay_ms=3000");
        var load = StartRefresh();
        _c.Pump(600);
        var early = Shown();
        _c.Pump(1200);
        var late = Shown();
        _c.Shot("home-slow");
        _c.Fake("resources_delay_ms=0");
        await _c.Wait(load);
        _c.Pump(300);
        _c.Check("답이 늦는 서버", $"1초까지는 '{before}', 그 뒤에는 기다리는 중, 답이 오면 다시 그대로", $"{early} → {late} → {Shown()}",
            early == before && late == L.T("Main2_Waiting") + (_c.Desktop ? string.Empty : " · 도는 그림") && Shown() == before);

        void CountSlow(object? sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName == "IsSlow") changes++;
        }

        // PC 는 도구 모음의 연결 상태, 휴대폰은 계정 줄과 제목 줄의 새로고침 그림
        string Shown() => _c.Desktop
            ? Visible<TextBlock>(_c).Single(t => t.Name == "ConnectionText").Text!
            : TextBlocks(_c).First(t => t.Text == _c.Cluster.Subtitle).Text + (Spins() ? " · 도는 그림" : string.Empty);

        bool Spins() => _c.Window.GetVisualDescendants().OfType<Avalonia.Controls.Shapes.Path>()
            .Any(p => p.Classes.Contains("spin") && p.RenderTransform is { Value.IsIdentity: false });
    }

    // ---- 꺼진 노드의 게스트

    /// <summary>서버는 번호와 상태만 준다 — 이름은 알던 것을 지키고, 모르는 상태를 멈춘 것으로 세지 않는다.</summary>
    private static async Task KeepsOfflineGuestsAsync()
    {
        _c.Fake("offline=pve2", "phone");
        await RefreshAsync();
        _c.Shot("home-offline");
        var names = string.Join(" ", (_c.Main?.Guests ?? _c.Cluster.Guests).Where(g => g.Node == "pve2").Select(g => g.Name));
        _c.Check("꺼진 노드의 게스트 이름", "알던 이름 그대로", names, names == "win11-test dns" && Shows(_c, "win11-test"));

        var unknown = L.T("Main2_AndUnknown", 2);
        var summary = _c.Main?.GuestSummary ?? _c.Cluster.GuestSummary;
        _c.Check("첫 화면의 게스트 수", $"멈춤이 아니라 '{unknown}'", summary, summary.Contains(unknown) && !summary.Contains(Halted) && Shows(_c, summary));

        var home = _c.Nav.CurrentPage;
        await OpenDatacenterAsync(_c, "GuestTab_Summary");
        _c.WaitFor(() => HasText(_c, "Tab_Guests"));
        _c.Pump(500);
        _c.Shot("home-offline-datacenter");
        var tile = TextBlocks(_c).Select(t => t.Text ?? string.Empty).First(t => t.StartsWith("VM ", StringComparison.Ordinal) && t.Contains('\n'));
        _c.Check("데이터센터 요약의 게스트 수", "VM 과 CT 에 하나씩 '알 수 없음'", tile.ReplaceLineEndings(" / "),
            tile.Split('\n').All(line => line.Contains(L.T("Main2_AndUnknown", 1)) && !line.Contains(Halted)));
        await HomeAsync(_c, home);
        _c.Fake("online=pve2", "phone");
        await RefreshAsync();
    }

    // ---- 데이터센터 요약의 긴 노드 이름

    private static async Task FitsLongNodeNameAsync()
    {
        var home = _c.Nav.CurrentPage;
        await OpenDatacenterAsync(_c, "GuestTab_Summary");
        var model = (ClusterSummaryViewModel)Visible<ClusterSummaryView>(_c).First().DataContext!;
        _c.WaitFor(() => model.Nodes.Count == 2);
        model.Nodes[0].Node.Node = "pve-seoul-datacenter-rack12-node03";
        model.Nodes[1].Node.Node = "pve-busan-datacenter-rack07-node12.internal.example.com";
        _c.Pump(400);
        _c.Shot("home-long-node");
        foreach (var node in model.Nodes)
        {
            var texts = TextBlocks(_c).Where(t => t.DataContext == node).ToList();
            var (name, detail) = (texts.First(t => t.Text == node.Node.Node), texts.First(t => t.Text == node.Detail));
            _c.Check($"긴 노드 이름({name.Text!.Length}자)", "다 보이거나 '…'로 줄고, 주소는 다 보인다", $"이름 {Fit(name)} · 주소 {Fit(detail)}",
                Fit(name) != "잘림" && Fit(detail) == "다 보임");
        }

        await HomeAsync(_c, home);

        string Fit(TextBlock text) => text.TextLayout.TextLines[0].HasCollapsed ? "…" : IsWhole(text) && text.TextLayout.WidthIncludingTrailingWhitespace <= text.Bounds.Width + 1 ? "다 보임" : "잘림";
    }

    // ---- 보고 있는 사이 다른 곳에서 지운 게스트

    private static async Task TellsDeletedGuestAsync()
    {
        await _c.Wait(_c.Cluster.OpenGuestCommand.ExecuteAsync(Guest(_c, 102)));
        _c.Pump(700);
        var detail = (GuestDetailViewModel)_c.Nav.CurrentPage!.DataContext!;
        var before = Shown();
        await ReloadAsync("gone=102");
        _c.Shot("home-deleted");
        var gone = Shown();
        await ReloadAsync("back=1");
        _c.Check("다른 곳에서 지운 게스트", "'삭제된 게스트'이고 누를 단추와 오류가 없다, 다시 생기면 처음대로", $"{before} → {gone} → {Shown()}",
            before.StartsWith($"{L.T("Status_Stopped")}: ", StringComparison.Ordinal) && before.Split(',').Length == 5 && gone == $"{L.T("Guest2_Gone")}: " && Shown() == before);
        await BackAsync(_c);
        await RefreshAsync();

        async Task ReloadAsync(string change)
        {
            _c.Fake(change, "phone");
            await _c.Wait(detail.ReloadCommand.ExecuteAsync(null));
            _c.Pump(400);
        }

        // 상태 칩: 이 게스트에 일을 시키는 단추, 오류
        string Shown()
        {
            var chip = Visible<ContentControl>(_c).First(t => t.Classes.Contains("status")).Content;
            string[] actions = [L.T("GuestPower_Start"), L.T("Console_Open"), L.T("Snapshot_Create"), L.T("Snapshot_Rollback"), L.T("Shell_BackupNow")];
            var buttons = Visible<Button>(_c).Where(b => b.IsEffectivelyEnabled).Select(b => ToolTip.GetTip(b) as string ?? LabelOf(b));
            return $"{chip}: {string.Join(", ", buttons.Intersect(actions))}{detail.ErrorMessage}";
        }
    }

    /// <summary>요약이나 안쪽 화면으로 들어서기 전에 지워진 게스트 — 없는 게스트에 되풀이해 묻지 않고, 휴대폰 상세는 마지막으로 읽은 메모를 남긴다.</summary>
    private static async Task StopsAskingDeletedGuestAsync()
    {
        const string memo = "지우기 전의 메모";
        FakeConfig(_c, 200, "description=" + memo);
        var guest = Guest(_c, 200);
        if (!_c.Desktop)
        {
            await _c.Wait(_c.Cluster.OpenGuestCommand.ExecuteAsync(guest));
            _c.WaitFor(HasMemo);
            await OpenAsync(_c, 200, "hardware");
        }

        _c.Fake("gone=200", "phone");
        if (_c.Desktop) await OpenAsync(_c, 200, "summary");
        else await BackAsync(_c);
        TablesChecks.RunTimers(_c, 6000);
        var path = _c.Desktop ? "/lxc/200/pending" : "/lxc/200/"; // PC 의 IP 줄은 따로 다시 읽는다
        var before = Asked(path);
        TablesChecks.RunTimers(_c, 11000); // 두 주기
        var again = Asked(path) - before;
        _c.Shot("home-deleted-behind");
        _c.Check("보지 않는 사이 지워진 게스트", _c.Desktop ? "읽지 못한 메모를 되풀이해 묻지 않는다" : "마지막으로 읽은 메모는 남고, 오류도 되풀이해 묻는 것도 없다",
            $"다시 물음 {again}번 · 메모 {HasMemo()} · 오류 {Shows(_c, "does not exist")}", again == 0 && (_c.Desktop || HasMemo() && !Shows(_c, "does not exist")));
        _c.Fake("back=1", "phone");
        await BackAsync(_c);
        await RefreshAsync();

        bool HasMemo() => Visible<MarkdownView>(_c).Any(view => view.Text == memo);
    }

    // ---- 게스트가 하나도 없는 서버

    private static async Task OffersCreateOnEmptyServerAsync()
    {
        _c.Fake("resources_empty=1");
        await RefreshAsync();
        _c.Shot("home-empty");
        var home = _c.Nav.CurrentPage;
        var opened = new List<string>();
        foreach (var key in new[] { "Wz_CreateVm", "Wz_CreateCt" })
        {
            if (Visible<Button>(_c).FirstOrDefault(b => LabelOf(b) == L.T(key)) is not { } button) continue;

            Tap(_c, button);
            _c.Pump(700);
            opened.Add($"{(_c.Nav.CurrentPage as Page)?.Header}");
            await HomeAsync(_c, home);
        }

        _c.Check("빈 서버의 첫 화면", "만들기 둘이 있고 누르면 그 마법사가 열린다", string.Join(", ", opened),
            HasText(_c, "Cluster_NoGuests") && opened.SequenceEqual([L.T("Wz_CreateVm"), L.T("Wz_CreateCt")]));

        _c.Fake("privs=VM.Audit");
        await SecurityChecks.UsePermissionsAsync(_c);
        await _c.Wait(AppServices.Navigator.PushAsync(new ClusterViewModel(_c.Session)));
        _c.Pump(700);
        _c.Shot("home-empty-readonly");
        var offered = Visible<Button>(_c).Select(LabelOf).Where(label => label == L.T("Wz_CreateVm") || label == L.T("Wz_CreateCt")).ToList();
        _c.Check("만들 권한이 없는 빈 서버", "글만 있고 만들기는 없다", $"{HasText(_c, "Cluster_NoGuests")} · {string.Join(", ", offered)}",
            HasText(_c, "Cluster_NoGuests") && offered.Count == 0);
        await BackAsync(_c);
        _c.Fake("privs=0&resources_empty=0");
        await SecurityChecks.UsePermissionsAsync(_c);
        await RefreshAsync();
    }

    private static string Halted => L.T("Main2_AndHalted", string.Empty).Trim();

    /// <summary>보이는 탭의 목록.</summary>
    private static ScrollViewer List => Visible<ScrollViewer>(_c).First(s => s.FindAncestorOfType<RefreshContainer>() is not null);

    /// <summary>목록의 줄 — 위부터.</summary>
    private static IEnumerable<Button> Rows =>
        Visible<Button>(_c).Where(b => b.Classes.Contains("row") && b.DataContext is PveResource or PveTask or GuestGroup).OrderBy(Top);

    private static double Top(Control control) => control.TranslatePoint(default, _c.Window)!.Value.Y;
}
