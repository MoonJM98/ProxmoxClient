using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using ProxmoxClient.Core.Models;
using ProxmoxClient.UI.Localization;
using ProxmoxClient.UI.Services;
using ProxmoxClient.UI.ViewModels;
using ProxmoxClient.UI.Views.Controls;

namespace UiSnapshot.Checks;

/// <summary>휴대폰 목록·상세 — 화면의 단추를 실제로 눌러 보고, 화면과 서버 상태로 확인한다.</summary>
public static class PhoneChecks
{
    public static async Task RunAsync(CheckContext c)
    {
        if (c.Desktop) return;

        // 정렬·즐겨찾기·앱 설정을 저장한다 — 이 컴퓨터의 진짜 파일을 건드리지 않게 빈 폴더에
        const string configHome = "XDG_CONFIG_HOME";
        var original = Environment.GetEnvironmentVariable(configHome);
        var folder = Directory.CreateTempSubdirectory("phone-checks");
        Environment.SetEnvironmentVariable(configHome, folder.FullName);
        try
        {
            Narrow(c);
            RowMenu(c);
            Favorites(c);
            SortAndFilter(c);
            Tasks(c);
            LostResult(c);
            SeenFailure(c);
            await ManageCardsAsync(c);
            Facts(c);
            GuestDetail(c);
            ForceStop(c);
            await c.Wait(AppServices.Navigator.PopAsync());
            Migrate(c);
            Delete(c);
            Settings(c);
            await LimitedAsync(c);
            Problems(c);
            await Logout(c);
        }
        finally
        {
            Environment.SetEnvironmentVariable(configHome, original);
            folder.Delete(true);
        }
    }

    /// <summary>폭 360 인 휴대폰 — 하단 탭과 전원 단추의 글자가 잘리지 않는다.</summary>
    private static void Narrow(CheckContext c)
    {
        var width = c.Window.Width;
        c.Window.Width = 360;
        c.Pump(300);
        c.Shot("narrow-list");
        var cut = Cut(c, c.Window.GetVisualDescendants().OfType<TabItem>());
        Tap(c, Row(c, Guest(c, 100))!);
        c.WaitFor(() => Find(c, "192.168.10.21") is not null);
        c.Shot("narrow-detail");
        cut.AddRange(Cut(c, c.Window.GetVisualDescendants().OfType<Button>().Where(b => b.Classes.Contains("tile"))));
        c.WaitFor(() => AppServices.Navigator.PopAsync().IsCompleted);
        c.Window.Width = width;
        c.Pump(300);
        c.Check("좁은 화면(360)", "하단 탭·전원 단추 글자가 잘리지 않음", cut.Count == 0 ? "잘린 글자 없음" : string.Join(",", cut), cut.Count == 0);
    }

    /// <summary>줄을 길게 누르거나 ⋯ 을 눌러 상세에 들어가지 않고 작업한다.</summary>
    private static void RowMenu(CheckContext c)
    {
        var db = Guest(c, 101);
        var row = Row(c, db)!;
        var at = Center(c, row);
        var finger = c.Window.TouchBegin(at, RawInputModifiers.None);
        row.RaiseEvent(new ContextRequestedEventArgs()); // 화면 없는 환경은 길게 누르기 타이머가 돌지 않아 Avalonia 대신 알린다
        c.Window.TouchEnd(finger, at, RawInputModifiers.None);
        c.Pump(400);
        c.Shot("list-row-menu");
        var held = AppServices.Dialogs.Sheet is not null && c.Nav.CurrentPage?.DataContext is ClusterViewModel;
        AppServices.Dialogs.HandleBack();
        c.Pump(200);

        Tap(c, Find(c, L.T("Phone_Menu"), db)!);
        var choices = Texts(c, null, AppServices.Dialogs.Sheet!);
        Tap(c, Find(c, L.T("GuestPower_Shutdown"))!);
        Answer(c);
        c.WaitFor(() => db.RunningTask is { Upid.Length: > 0 });
        var doing = Text(Row(c, db)!).Contains(L.T("Power_DoingShutdown"));
        c.WaitFor(() => db.RunningTask is null);
        c.Pump(300);
        c.Check("목록에서 바로 작업", "길게 누르면 메뉴만 열리고, ⋯ 에서 종료하면 그 줄에 진행 표시 뒤 중지됨",
            $"길게 누름 {held}, [{string.Join("·", choices)}], 진행 표시 {doing}, {db.Status}",
            held && doing && db.Status == "stopped" && choices.Contains(L.T("Console_Open")) && choices.Contains(L.T("Phone_Details"))
            && Text(Row(c, db)!).Contains(L.T("Status_Stopped")));

        Tap(c, Find(c, L.T("Phone_Menu"), db)!);
        c.Shot("list-row-menu-stopped");
        Tap(c, Find(c, L.T("GuestPower_Start"))!);
        Answer(c);
        c.WaitFor(() => db is { IsRunning: true, RunningTask: null });
    }

    /// <summary>즐겨찾기 — 상세의 별을 누르면 목록 맨 위로 오고 이 기기에 남는다. 줄의 메뉴에서 푼다.</summary>
    private static void Favorites(CheckContext c)
    {
        var dns = Guest(c, 200);
        Tap(c, Row(c, dns)!);
        Tap(c, Find(c, L.T("Phone_Favorite"))!);
        c.Shot("detail-favorite");
        c.WaitFor(() => AppServices.Navigator.PopAsync().IsCompleted);
        c.WaitFor(() => c.Cluster.Guests[0] == dns);
        c.Pump(300);
        c.Shot("list-favorite");
        var pinned = c.Cluster.Guests[0] == dns;
        var saved = GuestListStore.Load(c.Session.Profile.Id).Favorites;
        Tap(c, Find(c, L.T("Phone_Menu"), dns)!);
        c.Shot("list-favorite-menu");
        Tap(c, Find(c, L.T("Phone_Unfavorite"))!);
        c.Check("즐겨찾기", "상세의 별 → 목록 맨 위·이 기기에 저장, 줄 메뉴에서 풀면 제자리",
            $"맨 위 {pinned}, 저장 [{string.Join(",", saved)}], 푼 뒤 {string.Join(",", c.Cluster.Guests.Select(g => g.VmId))}",
            pinned && saved is [200] && c.Cluster.Guests[0].VmId == 100 && GuestListStore.Load(c.Session.Profile.Id).Favorites.Count == 0);
    }

    /// <summary>정렬·필터 시트와 칩.</summary>
    private static void SortAndFilter(CheckContext c)
    {
        string Shown() => string.Join(",", c.Cluster.Guests.Select(g => g.VmId));

        Tap(c, Find(c, L.T("Phone_Filter"))!);
        c.Shot("filter-sheet");
        Tap(c, Choice(c, "CPU")!);
        Tap(c, Choice(c, "VM")!);
        c.Shot("filter-sheet-picked");
        Tap(c, Find(c, L.T("Common_Close"))!);
        c.Shot("list-filtered");
        var sorted = c.Cluster.Guests.Select(g => g.CpuUsagePercent).ToList();
        var vms = Shown();
        Tap(c, Find(c, "VM")!);
        var withoutKind = Shown();
        c.Check("정렬·필터", "CPU 높은 순 VM 만, VM 칩을 누르면 CT 도 다시 보임. 정렬은 기억함", $"{vms} → {withoutKind}",
            sorted.SequenceEqual(sorted.OrderDescending()) && !vms.Contains("200") && withoutKind.Contains("200")
            && GuestListStore.Load(c.Session.Profile.Id).Sort == GuestSort.Cpu);

        Tap(c, Choice(c, L.T("Cluster_FilterStopped"))!);
        var stopped = Shown();
        c.Cluster.SearchText = "없는 이름";
        c.Pump(300);
        c.Shot("list-no-match");
        Tap(c, Find(c, L.T("Phone_ClearFilters"))!);
        c.Check("중지됨·결과 없음", "템플릿은 섞이지 않고, 결과가 없으면 한 번에 지움", $"중지됨 {stopped}, 지운 뒤 {Shown()}",
            stopped == "102" && c.Cluster.Guests.Count == 5);
        c.Cluster.Options = new GuestListOptions();
    }

    /// <summary>작업 탭 — 실패만 보기, 걸린 시간, 다른 곳에서 시작한 작업을 보고 멈추기.</summary>
    private static void Tasks(CheckContext c)
    {
        var dns = Guest(c, 200);
        Tap(c, Find(c, L.T("Phone_Menu"), dns)!);
        Tap(c, Find(c, L.T("GuestPower_Shutdown"))!);
        c.Fake("backup=200", "phone"); // 종료를 묻는 사이 다른 곳에서 백업이 시작됐다
        c.WaitFor(() => c.Cluster.RefreshAsync(false).IsCompleted);
        c.WaitFor(() => dns.RunningTask is not null);
        Answer(c);
        c.Check("작업이 겹칠 때", "백업 중에는 종료를 시작하지 않고 까닭을 알림", $"{AppServices.Dialogs.ToastText}, {dns.RunningTask?.Type}",
            AppServices.Dialogs.ToastText == L.T("Phone_Busy", TaskTypes.Describe(dns.RunningTask!)) && dns is { IsRunning: true, RunningTask.Type: "vzdump" });
        c.Pump(300);
        c.Shot("list-backup-badge");
        var badge = c.Cluster.RunningTaskCount;
        Tap(c, Tab(c, L.T("Cluster_TabTasks")));
        c.Shot("tasks-all");
        Tap(c, Choice(c, L.T("TaskStatus_Failed"))!);
        c.Shot("tasks-failed");
        var failed = c.Cluster.Tasks.ToList();
        var row = Text(Row(c, failed[0])!);
        Tap(c, Choice(c, L.T("TaskStatus_Running"))!);
        var running = c.Cluster.Tasks.Select(t => t.Type).ToList();
        c.Check("작업 탭", "실패만 볼 때 까닭·걸린 시간, 다른 곳의 백업도 배지와 진행 중에", $"배지 {badge}, 실패 [{string.Join(" / ", row)}], 진행 중 {string.Join(",", running)}",
            badge == 1 && failed.All(t => t.IsFailed) && row.Any(t => t.Contains("timeout")) && row.Contains(L.T("TaskStatus_Failed"))
            && running is ["vzdump"]);

        Tap(c, Find(c, L.T("Phone_Menu"), c.Cluster.Tasks[0])!);
        c.Shot("task-menu");
        var openGuest = Find(c, L.T("Phone_OpenGuest")) is not null;
        Tap(c, Find(c, L.T("Phone_StopTask"))!);
        c.Shot("task-stop");
        Answer(c);
        c.WaitFor(() => dns.RunningTask is null && c.Cluster.Tasks.Count == 0, 3000);
        c.Shot("tasks-none-running");
        c.Check("작업 중지", "묻고 멈추면 게스트 줄의 진행 표시와 배지도 사라짐", $"게스트 열기 {openGuest}, 배지 {c.Cluster.RunningTaskCount}",
            openGuest && dns.RunningTask is null && c.Cluster is { RunningTaskCount: 0, Tasks.Count: 0 });
        c.Cluster.TaskFilter = TaskFilter.All;
        Tap(c, Tab(c, L.T("Cluster_TabGuests")));
    }

    /// <summary>결과를 읽지 못한 작업 — 그 뒤로는 서버의 목록이 아는 대로 보인다.</summary>
    private static void LostResult(CheckContext c)
    {
        void Refresh()
        {
            var refresh = c.Cluster.RefreshAsync(false);
            c.WaitFor(() => refresh.IsCompleted);
            c.Pump(200);
        }

        var db = Guest(c, 101);
        c.Fake("task_unreadable=1&power_fail=101&power_ms=300");
        Tap(c, Find(c, L.T("Phone_Menu"), db)!);
        Tap(c, Find(c, L.T("GuestPower_Reboot"))!);
        Answer(c);
        c.WaitFor(() => AppServices.Dialogs.Notices.Count > 0);
        foreach (var notice in AppServices.Dialogs.Notices.ToList()) notice.CloseCommand.Execute(null);
        Refresh();
        c.Shot("list-lost-result");
        var running = $"{db.RunningTask?.Type} · 배지 {c.Cluster.RunningTaskCount}";

        c.Fake("task_unreadable=0&power_fail=&power_ms=1500");
        var asked = c.Session.Api.GetTaskStatusAsync(c.Session.Tasks.Items[0].Upid); // 가짜 서버는 물어볼 때 작업을 끝낸다
        c.WaitFor(() => asked.IsCompleted);
        Refresh();
        c.Cluster.TaskFilter = TaskFilter.Failed;
        var failed = c.Cluster.Tasks.FirstOrDefault(t => t.Type == "qmreboot")?.Status;
        c.Cluster.TaskFilter = TaskFilter.All;
        c.Check("결과를 읽지 못한 작업", "도는 동안은 그 줄과 배지에, 실패로 끝나면 실패한 작업에", $"{running} → {failed} · {db.RunningTask?.Type} · {c.Cluster.ProblemText}",
            running == "qmreboot · 배지 1" && failed?.Contains("timeout") == true && db.RunningTask is null
            && c.Cluster.Problems.Any(p => p.Text == L.T("Problem_TasksFailed", 1))); // 앞의 실패는 작업 탭에서 보았다
    }

    /// <summary>실패를 보고 돌아오면 배너가 사라지고 다시 켜도 그대로다 — 그 뒤에 새로 난 실패만 알린다.</summary>
    private static void SeenFailure(CheckContext c)
    {
        string Refreshed(string shot)
        {
            Tap(c, Find(c, L.T("Common_Refresh"))!);
            c.Pump(500);
            c.Shot(shot);
            return c.Cluster.ProblemText;
        }

        // 앱을 다시 켜면 이 기기에 적힌 것만 안다
        int Reopened(Guid server) => new RecentTasks(c.Session.Api, c.Session.Tasks, server).NewFailures(c.Cluster.Tasks).Count();

        var first = c.Cluster.ProblemText;
        Tap(c, Find(c, first)!);
        c.Shot("failure-list");
        c.Window.RaiseEvent(new RoutedEventArgs(TopLevel.BackRequestedEvent));
        c.Pump(400);
        var seen = c.Cluster.ProblemText + Refreshed("failure-seen");
        var (here, elsewhere) = (Reopened(c.Session.Profile.Id), Reopened(Guid.NewGuid()));

        c.Fake("running=200", "main2");
        c.Fake("running=&result=job%20errors", "main2"); // 밤사이 예약 백업이 실패했다
        var next = Refreshed("failure-new");
        c.Cluster.TaskFilter = TaskFilter.Running; // 실패가 보이지 않는 목록
        Tap(c, Tab(c, L.T("Cluster_TabTasks")));
        Tap(c, Tab(c, L.T("Cluster_TabGuests")));
        c.Check("본 실패", "배너를 눌러 보고 돌아오면 사라지고 다시 켜도 그대로(다른 서버는 따로), 새 실패만 다시, 진행 중만 보고 오면 그대로",
            $"'{first}' → '{seen}' · 다시 켜면 {here}, 다른 서버 {elsewhere} → '{next}' → '{c.Cluster.ProblemText}'",
            first == L.T("Problem_TasksFailed", 1) && seen.Length == 0 && here == 0 && elsewhere > 0 && next == first && c.Cluster.ProblemText.Length > 0);
        c.Cluster.TaskFilter = TaskFilter.All;
    }

    /// <summary>보기 권한만 있는 사용자 — 만들 수 없는 VM·CT 는 관리 탭에도 바로 찾기에도 없다.</summary>
    private static async Task LimitedAsync(CheckContext c)
    {
        c.Fake("privs=VM.Audit");
        await SecurityChecks.UsePermissionsAsync(c);
        var entries = new ClusterViewModel(c.Session).ManagementEntries.Select(entry => entry.Label).ToList();
        Tap(c, Find(c, L.T("Shell_Find"))!);
        Screen.Type(c, Screen.Visible<TextBox>(c).First(box => box.Name == "Query"), L.T("Wz_CreateVm"));
        c.Pump(300);
        c.Shot("limited-find");
        var found = Text(c.Window).Contains(L.T("Wz_CreateVm"));
        AppServices.Dialogs.HandleBack();
        c.Fake("privs=0");
        await SecurityChecks.UsePermissionsAsync(c);
        c.Check("만들 권한이 없으면", "관리 탭과 바로 찾기에 만들기가 없음", $"{string.Join("·", entries)} / 찾기 {found}",
            entries.Count > 1 && !entries.Contains(L.T("Wz_CreateVm")) && !entries.Contains(L.T("Wz_CreateCt")) && !found);
    }

    /// <summary>설정에서 바꾼 새로 고침 간격과 용량 단위가 돌아오자마자 적용된다.</summary>
    private static void Settings(CheckContext c)
    {
        Tap(c, Tab(c, L.T("Cluster_TabManage")));
        c.Shot("manage");
        Tap(c, Find(c, L.T("MainWindow_04"))!);
        c.Pump(500);
        var interval = c.Window.GetVisualDescendants().OfType<TextBox>().First(t => t.IsEffectivelyVisible);
        var shown = interval.Text;
        interval.Text = "20";
        c.Window.GetVisualDescendants().OfType<CheckBox>().First(b => b.IsEffectivelyVisible).IsChecked = false;
        c.Window.GetVisualDescendants().OfType<ComboBox>().Last(b => b.IsEffectivelyVisible).SelectedIndex = 2;
        c.Pump(200);
        c.Shot("settings");
        Tap(c, Find(c, L.T("Common_Save"))!);
        c.WaitFor(() => c.Nav.CurrentPage?.DataContext is ClusterViewModel);
        c.Pump(500);
        Tap(c, Tab(c, L.T("Cluster_TabGuests")));
        c.Shot("list-megabytes");
        var memory = Text(Row(c, Guest(c, 101))!).FirstOrDefault(t => t.Contains("MiB"));
        c.Check("앱 설정", "간격 기본값 5초, 저장하면 간격·용량 단위·자동 새로고침 끔이 바로 적용",
            $"처음 {shown}초 → {c.Session.Settings.RefreshIntervalSeconds}초, {memory}, {c.Cluster.Subtitle}",
            shown == "5" && c.Session.Settings.RefreshIntervalSeconds == 20 && memory is not null
            && !c.Cluster.Subtitle.Contains(c.Session.UserDisplay));
    }

    /// <summary>문제 배너 → 목록 → 해당 화면.</summary>
    private static void Problems(CheckContext c)
    {
        c.Fake("offline=pve2&full=local-lvm", "phone");
        Tap(c, Find(c, L.T("Common_Refresh"))!);
        c.WaitFor(() => c.Cluster.Problems.Count >= 3);
        c.Pump(300);
        c.Shot("list-problems");
        Tap(c, Find(c, c.Cluster.ProblemText)!);
        c.Shot("problems-sheet");
        var listed = c.Cluster.Problems.All(p => Find(c, p.Text) is not null);
        Tap(c, Find(c, L.T("Problem_NodeOffline", "pve2"))!);
        c.Pump(500);
        c.Shot("problem-node");
        var opened = c.Nav.CurrentPage?.DataContext as NodeDetailViewModel;
        c.WaitFor(() => AppServices.Navigator.PopAsync().IsCompleted);
        c.Pump(300);
        Tap(c, Find(c, c.Cluster.ProblemText)!);
        Tap(c, Find(c, c.Cluster.Problems.First(p => p.Target is null).Text)!);
        c.Shot("problem-tasks");
        c.Check("문제 배너", "여러 문제면 목록이 열리고 누르면 그 노드·실패한 작업", $"{c.Cluster.ProblemText} → {opened?.Title}, 작업 탭 {c.Cluster.SectionIndex}",
            listed && opened?.Title == "pve2" && c.Cluster is { SectionIndex: 3, TaskFilterFailed: true });
        c.Cluster.TaskFilter = TaskFilter.All;
        Tap(c, Tab(c, L.T("Cluster_TabNodes")));
        c.Shot("nodes");
        Tap(c, Row(c, c.Cluster.Nodes[0])!);
        c.Pump(500);
        c.Shot("node");
        var graph = Graph(c, "node-graph");
        c.Check("노드 그래프", "노드의 CPU·메모리·네트워크 추이", graph, graph.Contains(L.T("Common_Memory")) && graph.Contains("CPU"));
        c.WaitFor(() => AppServices.Navigator.PopAsync().IsCompleted);
        c.Pump(300);
        Tap(c, Tab(c, L.T("Cluster_TabStorage")));
        c.Shot("storages");
        Tap(c, Tab(c, L.T("Cluster_TabGuests")));
    }

    /// <summary>기기의 뒤로 가기 — 다른 탭에서는 게스트 탭으로, 게스트 탭에서는 로그아웃을 묻는다(취소하면 그대로, 확인하면 서버 목록).</summary>
    private static async Task Logout(CheckContext c)
    {
        var tabs = new List<string>();
        foreach (var name in new[] { "Cluster_TabNodes", "Cluster_TabStorage", "Cluster_TabTasks", "Cluster_TabManage" }.Select(key => L.T(key)))
        {
            Tap(c, Tab(c, name));
            c.Window.RaiseEvent(new RoutedEventArgs(TopLevel.BackRequestedEvent));
            c.Pump(400);
            tabs.Add($"{name} → {(AppServices.Dialogs.Current?.Title ?? c.Cluster.SectionIndex.ToString())}");
            AppServices.Dialogs.HandleBack();
            c.Pump(300);
        }

        c.Shot("back-to-guests");
        c.Check("다른 탭에서 뒤로 가기", "로그아웃을 묻지 않고 게스트 탭(0)으로", string.Join(", ", tabs), tabs.All(tab => tab.EndsWith("→ 0")));
        c.Cluster.SectionIndex = 0;

        c.Fake("power_ms=60000");
        Tap(c, Find(c, L.T("Phone_Menu"), Guest(c, 100))!);
        Tap(c, Find(c, L.T("GuestPower_Start"))!);
        Answer(c);
        c.WaitFor(() => c.Session.Tasks.HasRunning);

        Tap(c, c.Window.GetVisualDescendants().OfType<Button>().First(b => b.Name == "PART_BackButton"));
        c.Shot("logout");
        var question = AppServices.Dialogs.Current?.Message;
        AppServices.Dialogs.HandleBack();
        c.Pump(300);
        var stayed = c.Nav.CurrentPage?.DataContext == c.Cluster;
        await c.Wait(AppServices.Navigator.PopAsync()); // 기기의 뒤로 가기도 이 길로 온다
        Answer(c);
        c.WaitFor(() => c.Nav.CurrentPage?.DataContext is ProfilesViewModel);
        c.Check("뒤로 가기", "묻고, 취소하면 그대로·확인하면 로그아웃. 진행 중 작업을 알림", $"{question?.ReplaceLineEndings(" ")} / 취소 뒤 그대로 {stayed}",
            question?.Contains(L.T("Phone_LogoutTasks", 1)) == true && stayed && c.Nav.CurrentPage?.DataContext is ProfilesViewModel);
    }

    /// <summary>요약 화면에만 있던 것이 상세에 — 풀·마지막 백업·네트워크 카드·에이전트 켜기. 늦게 온 값이 전원 단추를 밀지 않는다.</summary>
    private static void Facts(CheckContext c)
    {
        double Power() => c.Window.GetVisualDescendants().OfType<Button>().First(b => b.IsEffectivelyVisible && b.Classes.Contains("tile")).TranslatePoint(default, c.Window)!.Value.Y;
        List<string> Shown() => Text(c.Nav.CurrentPage!);

        c.Fake("pools=1&guest_content_ms=2000&guest_agent_ms=1000");
        c.WaitFor(() => c.Cluster.RefreshAsync(false).IsCompleted);
        Tap(c, Row(c, Guest(c, 100))!);
        c.Shot("facts-loading");
        var (waiting, first) = (Shown().Contains("…") && Shown().Contains(L.T("Phone_AddressesLoading")), Power());
        c.WaitFor(() => !Shown().Contains("…"));
        c.Shot("facts");
        var backup = Shown().FirstOrDefault(t => t.Contains(L.T("Guest2_DaysAgo", 2)));
        c.Check("늦게 온 주소와 마지막 백업", "그 자리에 나타나고 전원 단추는 밀리지 않음", $"읽는 중 {waiting}, {backup}, 전원 단추 {first:F0} → {Power():F0}",
            waiting && backup is not null && Find(c, "192.168.10.21") is not null && Power() == first);
        var pool = Shown().FirstOrDefault(t => t.StartsWith(L.T("MainWindow_22")));
        c.Check("요약에만 있던 것", "풀이 보이고, 관리 목록에 요약이 없음", $"{pool}, 관리 {string.Join("·", ((GuestDetailViewModel)c.Nav.CurrentPage!.DataContext!).ManagementEntries.Select(e => e.Label))}",
            pool?.Contains("prod") == true && Find(c, L.T("GuestTab_Summary")) is null && Find(c, L.T("Phone_UsageGraph")) is not null);

        Tap(c, Find(c, L.T("Gs_NetworkDetails"))!);
        c.WaitFor(() => Shown().Any(t => t.Contains("BC:24:11:AA:BB:CC")));
        c.Shot("facts-network");
        c.Check("주소 자세히", "네트워크 카드마다 MAC 과 주소", "", Shown().Any(t => t.Contains("BC:24:11:AA:BB:CC")));
        c.WaitFor(() => AppServices.Navigator.PopAsync().IsCompleted);
        c.Pump(300);

        c.Fake("pools=0&guest_content_ms=0&guest_agent_ms=0");
        c.Fake("vmid=100&agent=0", "config");
        var width = c.Window.Width;
        foreach (var narrow in new[] { 360, width })
        {
            c.Window.Width = narrow;
            Tap(c, Find(c, L.T("Common_Refresh"))!);
            c.WaitFor(() => Find(c, L.T("Gs_TurnAgentOn")) is not null);
            c.Pump(300);
            c.Shot($"facts-agent-off-{narrow}");
            var line = ((Control)Find(c, L.T("Gs_TurnAgentOn"))!.Parent!).Bounds.Height;
            c.Check($"에이전트 꺼짐(폭 {narrow})", "까닭과 [에이전트 켜기]가 주소 한 줄의 높이 안에", $"높이 {line:F0}, 전원 단추 {Power():F0}", line == 44 && Power() == first);
        }

        Tap(c, Find(c, L.T("Gs_TurnAgentOn"))!);
        c.WaitFor(() => AppServices.Dialogs.Sheet is not null);
        Tap(c, AppServices.Dialogs.Sheet!.GetVisualDescendants().OfType<CheckBox>().First(b => b.Content as string == L.T("Agent_Enabled")));
        c.Shot("facts-agent-form");
        Tap(c, Find(c, L.T("Common_Ok"))!);
        Answer(c);
        c.WaitFor(() => Find(c, "192.168.10.21") is not null);
        c.Shot("facts-agent-on");
        c.Check("에이전트 켜기", "그 자리에서 켜고 주소를 다시 물음", "", Find(c, "192.168.10.21") is not null && Find(c, L.T("Gs_TurnAgentOn")) is null);
        c.WaitFor(() => AppServices.Navigator.PopAsync().IsCompleted);
        c.Pump(300);
    }

    /// <summary>상세의 목록 — 여는 화면과 게스트에 하는 일이 제목 달린 두 카드로 나뉜다. 템플릿은 [게스트 복제]가 맨 위에 있다.</summary>
    private static async Task ManageCardsAsync(CheckContext c)
    {
        Tap(c, Row(c, Guest(c, 100))!);
        c.Pump(300);
        Center(c, Find(c, L.T("GuestLife_Delete"))!); // 거기까지 민다
        c.Shot("manage-cards");
        var texts = Text((Visual)c.Nav.CurrentPage!);
        var places = new[] { "Guest_Manage", "GuestTab_Hardware", "GuestTab_Backup", "Guest_Actions", "Shell_BackupNow", "CloneWindow_01", "GuestLife_Delete" }
            .Select(key => texts.IndexOf(L.T(key))).ToList();
        var same = c.Window.GetVisualDescendants().OfType<Button>().Where(b => b.Classes.Contains("row")).Select(b => b.DataContext).OfType<MenuEntry>()
            .GroupBy(entry => entry.IconKey).Where(icon => icon.Count() > 1).Select(icon => string.Join("=", icon.Select(entry => entry.Label))).ToList();
        c.Check("상세의 두 카드", "관리(여는 화면) 아래에 작업(하는 일), 같은 그림 없음", $"차례 {string.Join("<", places)}, 같은 그림 [{string.Join(", ", same)}]",
            places[0] >= 0 && places.SequenceEqual(places.Order()) && same.Count == 0);
        await c.Wait(AppServices.Navigator.PopAsync());
        c.Pump(300);

        Tap(c, Row(c, Guest(c, 9000))!);
        c.Pump(300);
        c.Shot("detail-template");
        var clone = Find(c, L.T("CloneWindow_01"))!;
        var top = clone.TranslatePoint(default, c.Window)!.Value.Y;
        Tap(c, clone);
        c.Check("템플릿의 첫 단추", "요약 바로 아래의 [게스트 복제]가 복제 화면을 엶", $"위 끝 {top:F0}, {c.Nav.CurrentPage?.Header}",
            top < 260 && c.Nav.CurrentPage?.Header is string title && title.StartsWith(L.T("CloneWindow_01")));
        c.Shot("detail-template-clone");
        await c.Wait(AppServices.Navigator.PopAsync());
        await c.Wait(AppServices.Navigator.PopAsync());
        c.Pump(300);
    }

    /// <summary>상세 첫 화면과 전원·작업 목록.</summary>
    private static void GuestDetail(CheckContext c)
    {
        var web = Guest(c, 100);
        Tap(c, Row(c, web)!);
        c.WaitFor(() => Find(c, "192.168.10.21") is not null);
        c.Shot("detail-running");
        var power = Texts(c, "tile");
        var console = Find(c, L.T("Console_Open"));
        c.Check("상세 첫 화면", "상태·IP·사용량·전원·콘솔이 스크롤 없이 보임",
            $"{string.Join("·", power)}, 콘솔 단추 아래 끝 {Bottom(c, console):F0}/{c.Window.Bounds.Height:F0}",
            power.SequenceEqual([L.T("GuestPower_Shutdown"), L.T("GuestPower_Reboot"), L.T("GuestPower_Stop"), L.T("Common_More")])
            && Bottom(c, console) < c.Window.Bounds.Height);

        Tap(c, Find(c, L.T("Common_More"))!);
        c.Shot("detail-power-more");
        Tap(c, Find(c, L.T("GuestPower_Hibernate"))!);
        var question = AppServices.Dialogs.Current?.Message;
        Answer(c);
        c.WaitFor(() => web.Status == "stopped" && web.RunningTask is null);
        c.Check("최대 절전", "묻고 나서 디스크에 저장하고 꺼짐", $"물음 {(question is null ? "없음" : "있음")}, {web.Status}",
            question is not null && web.Status == "stopped" && c.Session.Tasks.Items[0].Type == "qmsuspend");
        c.Shot("detail-stopped");

        Tap(c, Find(c, L.T("GuestPower_Start"))!);
        Answer(c);
        c.WaitFor(() => web is { IsRunning: true, RunningTask: null } && Find(c, "192.168.10.21") is not null);

        Tap(c, Find(c, L.T("GuestLife_AgentMenu"))!);
        c.Shot("detail-agent-menu");
        var agent = Find(c, L.T("GuestLife_AgentInfo"));
        AppServices.Dialogs.HandleBack();
        var graph = Graph(c, "detail-graph");
        c.Check("없던 작업", "에이전트 작업·그래프·이전·템플릿 변환·삭제가 상세에 있음", $"에이전트 {agent is not null}, 그래프 {graph}",
            agent is not null && graph.Contains("CPU") && Find(c, L.T("GuestLife_Migrate")) is not null
            && Find(c, L.T("GuestLife_Template")) is not null && Find(c, L.T("GuestLife_Delete")) is not null);
    }

    /// <summary>사용량 그래프를 열어 하루로 바꿔 보고 돌아온다 — 그려진 그래프 제목.</summary>
    private static string Graph(CheckContext c, string shot)
    {
        Tap(c, Find(c, L.T("Phone_UsageGraph"))!);
        c.Pump(500);
        Tap(c, Choice(c, L.T("MainWindow_25"))!);
        c.Pump(500);
        c.Shot(shot);
        var drawn = c.Window.GetVisualDescendants().OfType<GraphLine>().Select(g => g.Title).ToList();
        c.WaitFor(() => AppServices.Navigator.PopAsync().IsCompleted);
        c.Pump(300);
        return string.Join("·", drawn);
    }

    /// <summary>끝나지 않는 종료 — 나갔다 와도 이어서 보이고, 도중에 강제 정지할 수 있다.</summary>
    private static void ForceStop(CheckContext c)
    {
        var web = Guest(c, 100);
        c.Fake("power_ms=60000");
        Tap(c, Find(c, L.T("GuestPower_Shutdown"))!);
        Answer(c);
        c.WaitFor(() => web.RunningTask is { Upid.Length: > 0 });
        c.Pump(300);
        c.Shot("detail-shutting-down");
        var shutdown = web.RunningTask?.Upid;
        var locked = Find(c, L.T("Snapshot_Rollback")) is { IsEffectivelyEnabled: false };

        c.WaitFor(() => AppServices.Navigator.PopAsync().IsCompleted);
        c.Pump(500);
        c.Shot("list-shutting-down");
        var inRow = Row(c, web) is { } row && Text(row).Contains(GuestTasks.Doing(web.RunningTask!));
        Tap(c, Row(c, Guest(c, 101))!);
        var otherFree = Texts(c, "tile").Contains(L.T("GuestPower_Shutdown"));
        c.WaitFor(() => AppServices.Navigator.PopAsync().IsCompleted);
        c.Pump(300);
        Tap(c, Row(c, web)!);
        c.Check("종료 진행 표시", "목록 줄과 다시 연 상세에 이어서 보이고, 그 게스트의 스냅숏만 잠그고 다른 게스트는 막지 않음",
            $"줄 {inRow}, 상세 {Find(c, L.T("GuestPower_Stop")) is not null}, 스냅숏 잠김 {locked}, 다른 게스트 {otherFree}",
            inRow && locked && otherFree && Find(c, L.T("GuestPower_Stop")) is not null && web.RunningTask?.Upid == shutdown);

        var doing = string.Join(", ", new[] { "vzdump", "qmsnapshot", "vzmigrate" }.Select(type => GuestTasks.Doing(new PveTask { Type = type })));
        c.Check("전원이 아닌 작업", "그 작업의 이름", doing, !doing.Contains('_'));

        c.Fake("power_ms=1500");
        Tap(c, Find(c, L.T("GuestPower_Stop"))!);
        Answer(c);
        c.WaitFor(() => web.Status == "stopped" && web.RunningTask is null);
        c.Pump(500);
        c.Check("종료 중 강제 정지", "도는 종료를 멈추고 꺼짐, 실패 알림 없음",
            $"{web.Status}, 종료 작업 {c.Session.Tasks.Items.First(t => t.Upid == shutdown).Status}, 알림 {AppServices.Dialogs.Notices.Count}",
            web.Status == "stopped" && !c.Session.Tasks.Items.First(t => t.Upid == shutdown).IsRunning
            && AppServices.Dialogs.Notices.Count == 0);
    }

    /// <summary>이전 — 끝나면 상세가 새 노드를 따라간다(옛 노드에 물으면 오류다).</summary>
    private static void Migrate(CheckContext c)
    {
        var db = Guest(c, 101);
        Tap(c, Row(c, db)!);
        Tap(c, Find(c, L.T("GuestLife_Migrate"))!);
        c.WaitFor(() => AppServices.Dialogs.Sheet is not null);
        c.Pump(300);
        c.Shot("detail-migrate");
        Tap(c, Screen.SubmitButton());
        c.WaitFor(() => db.RunningTask is not null);
        c.WaitFor(() => db is { Node: "pve2", RunningTask: null }, 5000);
        c.Pump(800);
        c.Shot("detail-migrated");
        var detail = (GuestDetailViewModel)c.Nav.CurrentPage!.DataContext!;
        var errors = new[] { detail.ErrorMessage, detail.SnapshotsError, detail.ConfigError }.OfType<string>().ToList();
        c.Check("이전", "끝나면 상세가 새 노드의 상태·스냅숏·설정을 보임", $"{db.Node}, {db.Status}, 오류 {string.Join(" / ", errors)}",
            db is { Node: "pve2", Status: "running" } && errors.Count == 0);
        c.WaitFor(() => AppServices.Navigator.PopAsync().IsCompleted);
        c.Pump(300);
    }

    /// <summary>삭제 — 이름을 직접 입력해야 하고, 지우면 목록으로 돌아온다.</summary>
    private static void Delete(CheckContext c)
    {
        var win = Guest(c, 102);
        Tap(c, Row(c, win)!);
        Tap(c, Find(c, L.T("GuestLife_Delete"))!);
        Answer(c); // 켜져 있으면 끄고 지울지 먼저 묻는다
        c.WaitFor(() => AppServices.Dialogs.Sheet is not null);
        c.Shot("detail-delete");
        var detail = (GuestDetailViewModel)c.Nav.CurrentPage!.DataContext!;
        var errors = new List<string>(); // 지운 게스트를 다시 읽으면 나가기 전에 오류가 깜빡인다
        detail.PropertyChanged += (_, _) => { if (detail.ErrorMessage is { } error && !errors.Contains(error)) errors.Add(error); };
        AppServices.Dialogs.Sheet!.GetVisualDescendants().OfType<TextBox>().Last().Text = "win11-test";
        c.Pump(100);
        Tap(c, Screen.SubmitButton());
        c.WaitFor(() => c.Cluster.Guests.All(g => g.VmId != 102));
        c.Pump(500);
        c.Shot("list-after-delete");
        c.Check("게스트 삭제", "지운 뒤 오류 없이 목록으로 돌아오고 줄이 사라짐",
            $"{c.Nav.CurrentPage?.DataContext?.GetType().Name}, 남은 게스트 {string.Join(",", c.Cluster.Guests.Select(g => g.VmId))}, 오류 {string.Join(" / ", errors)}",
            c.Nav.CurrentPage?.DataContext is ClusterViewModel && c.Cluster.Guests.All(g => g.VmId != 102) && errors.Count == 0);
    }

    private static PveResource Guest(CheckContext c, int vmid) => c.Cluster.Guests.First(g => g.VmId == vmid);

    /// <summary>보이는 단추 가운데 이 글자(아이콘뿐이면 이름)가 든 것 — 겹쳐 떠 있으면 위의 것.</summary>
    private static Button? Find(CheckContext c, string text, object? item = null) =>
        c.Window.GetVisualDescendants().OfType<Button>().LastOrDefault(b => b.IsEffectivelyVisible && (item is null || b.DataContext == item)
            && (Text(b).Contains(text) || ToolTip.GetTip(b) as string == text));

    private static RadioButton? Choice(CheckContext c, string text) =>
        c.Window.GetVisualDescendants().OfType<RadioButton>().LastOrDefault(b => b.IsEffectivelyVisible && b.Content as string == text);

    private static TabItem Tab(CheckContext c, string text) =>
        c.Window.GetVisualDescendants().OfType<TabItem>().First(t => t.Header as string == text);

    private static Button? Row(CheckContext c, object item) =>
        c.Window.GetVisualDescendants().OfType<Button>()
            .FirstOrDefault(b => b.IsEffectivelyVisible && b.Classes.Contains("row") && b.DataContext == item);

    /// <summary>보이는 글자 — 줄 안의 조각 글자(Run)는 이어 붙인다.</summary>
    private static List<string> Text(Visual root) =>
        [.. root.GetVisualDescendants().OfType<TextBlock>().Where(t => t.IsEffectivelyVisible).Select(t => t.Inlines?.Text ?? t.Text ?? string.Empty)];

    private static List<string> Texts(CheckContext c, string? buttonClass, Visual? within = null) =>
        [.. (within ?? c.Window).GetVisualDescendants().OfType<Button>()
            .Where(b => b.IsEffectivelyVisible && (buttonClass is null || b.Classes.Contains(buttonClass))).SelectMany(Text)];

    /// <summary>제 칸보다 넓어 잘린 글자.</summary>
    private static List<string> Cut(CheckContext c, IEnumerable<Control> controls) =>
        [.. controls.SelectMany(control => control.GetVisualDescendants().OfType<TextBlock>().Where(t => t.IsEffectivelyVisible && t.Text is { Length: > 0 }
            && (t.TextLayout.TextLines.Any(line => line.HasCollapsed) || t.TextLayout.WidthIncludingTrailingWhitespace > control.Bounds.Width)).Select(t => t.Text!))];

    private static double Bottom(CheckContext c, Control? control) =>
        control?.TranslatePoint(new Point(0, control.Bounds.Height), c.Window)?.Y ?? double.MaxValue;

    private static Point Center(CheckContext c, Control target)
    {
        target.BringIntoView();
        c.Pump(150);
        return target.TranslatePoint(new Point(target.Bounds.Width / 2, target.Bounds.Height / 2), c.Window)!.Value;
    }

    private static void Tap(CheckContext c, Control target, MouseButton button = MouseButton.Left)
    {
        var at = Center(c, target);
        c.Window.MouseMove(at, RawInputModifiers.None);
        c.Window.MouseDown(at, button, RawInputModifiers.None);
        c.Window.MouseUp(at, button, RawInputModifiers.None);
        c.Pump(400);
    }

    /// <summary>확인 창의 확인을 누른다.</summary>
    private static void Answer(CheckContext c)
    {
        c.WaitFor(() => AppServices.Dialogs.Current is not null, 2000);
        if (AppServices.Dialogs.Current is { } dialog) Tap(c, Find(c, dialog.ConfirmText)!);
    }
}
