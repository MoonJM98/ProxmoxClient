using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Shapes;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Threading;
using Avalonia.VisualTree;
using ProxmoxClient.Core.Models;
using ProxmoxClient.Core.Settings;
using ProxmoxClient.Core.Vnc;
using ProxmoxClient.Presentation.Shared;
using ProxmoxClient.UI.Localization;
using ProxmoxClient.UI.Platform;
using ProxmoxClient.UI.Services;
using ProxmoxClient.UI.ViewModels;
using ProxmoxClient.UI.Views;
using ProxmoxClient.UI.Views.Console;
using ProxmoxClient.UI.Views.Controls;
using ProxmoxClient.UI.Views.Guest;
using ProxmoxClient.UI.Views.Main;
using ProxmoxClient.UI.Views.Node;
using ProxmoxClient.UI.Views.Settings;
using ProxmoxClient.UI.Views.Shared;
using ProxmoxClient.UI.Views.Terminal;
using static UiSnapshot.Checks.Screen;

namespace UiSnapshot.Checks;

/// <summary>메인 화면과 화면 사이의 이동 — 모르는 값, 잠긴 게스트, 작업 표시, 바로 찾기, 관리 창에서 옮겨 다니기.</summary>
public static class NavigationChecks
{
    public static async Task RunAsync(CheckContext c)
    {
        var home = c.Nav.CurrentPage;
        await UnknownDiskAsync(c, home);
        await LockedAsync(c, home);
        await UnsavedAsync(c, home);
        if (PlatformInfo.IsTouch) await BackClosesMenusAsync(c, home);
        if (c.Main is null)
        {
            await PhoneFindAsync(c, home);
            await PhoneSameGuestAsync(c, home);
            await PhoneQuickActionsAsync(c, home);
            await DirectOpenAsync(c, home);
            await SettingsAsync(c, home);
            await PhoneCreateAsync(c, home);
            await TagsAsync(c, home);
            await PhoneNodeShareAsync(c, home);
            PhoneGroups(c);
            c.Cluster.SectionIndex = 2;
            c.Pump(100);
            await c.Wait(AppServices.Navigator.PushAsync(new ClusterViewModel(c.Session)));
            c.Pump(1000);
            c.Shot("nav-remembered");
            c.Check("앱을 다시 켠 것처럼", "보던 아래쪽 탭(스토리지)", $"{(c.Nav.CurrentPage as TabbedPage)?.SelectedIndex}", c.Nav.CurrentPage is TabbedPage { SelectedIndex: 2 });
            return;
        }

        var store = new AppSettingsStore();
        var saved = await Loaded(c, store.LoadAsync());
        try
        {
            await TasksAsync(c, c.Main, store);
            await TargetsAsync(c, c.Main);
            await MovedAsync(c, home);
            await OfflineNodeAsync(c, home);
            await FindAsync(c, home);
            await QuickActionsAsync(c, c.Main, home);
            if (PlatformInfo.IsTouch) HeldMenu(c, c.Main);
            await DirectOpenAsync(c, home);
            await SettingsAsync(c, home);
            await CreateHereAsync(c, c.Main, home);
            await TagsAsync(c, home);
            await NodeShareAsync(c, c.Main, home);
            Groups(c, c.Main);
            await ColumnWidthsAsync(c, home);
            await RemembersAsync(c, c.Main, home); // 새 메인 화면을 얹으므로 맨 끝에
        }
        finally
        {
            await c.Wait(store.SaveAsync(saved));
        }
    }

    /// <summary>VM 이 쓰는 디스크는 서버가 모른다 — 0 으로 보이지 않는다.</summary>
    private static async Task UnknownDiskAsync(CheckContext c, object? home)
    {
        foreach (var (vmid, expected) in new[] { (100, "32 GiB"), (102, "64 GiB"), (200, "1.12 GiB / 8 GiB") })
        {
            if (c.Desktop) await OpenAsync(c, vmid, "summary");
            else await c.Wait(AppServices.Navigator.PushAsync(new GuestDetailViewModel(c.Session, Guest(c, vmid))));
            c.Pump(1500);
            c.Shot($"nav-disk-{vmid}");
            var texts = TextBlocks(c).Select(t => t.Text ?? string.Empty).ToList();
            var line = texts.FirstOrDefault(t => t.StartsWith(expected, StringComparison.Ordinal));
            var bars = Visible<ProgressBar>(c).Count(b => b.Classes.Contains("usage"));
            // 꺼진 VM 의 요약 탭은 CPU·메모리 막대가 0 으로 남는다(실제로 쓰지 않는다)
            var wanted = vmid == 200 ? 3 : vmid == 100 || c.Desktop ? 2 : 0;
            c.Check($"{vmid} 의 디스크", $"{expected} · 막대 {wanted}개", $"{line ?? "없음"} · 막대 {bars}개",
                line is not null && bars == wanted && (vmid == 200 || !texts.Any(t => t.StartsWith("0 B / 32") || t.StartsWith("0 B / 64"))));
            await HomeAsync(c, home);
        }

        await OpenDatacenterAsync(c, "DcTab_Search");
        c.WaitFor(() => HasTextExact(c, "web-01"));
        c.Pump(500);
        c.Shot("nav-disk-search");
        if (c.Desktop)
        {
            var cells = new[] { "web-01", "dns", "win11-test" }.Select(name => $"{name} {Usage(c, name)}").ToList();
            c.Check("데이터센터 검색의 디스크 사용률", "VM 은 비고 켜진 CT 는 14.0 %", string.Join(" · ", cells),
                cells.SequenceEqual(["web-01 ", "dns 14.0 %", "win11-test "]));
        }

        await HomeAsync(c, home);
    }

    /// <summary>잠긴 까닭·최대 절전·HA 오류가 목록과 상세, 관리 창에 보이고, 최대 절전한 VM 은 이어서 켠다.</summary>
    private static async Task LockedAsync(CheckContext c, object? home)
    {
        c.Fake("vmid=100&lock=backup&hastate=started", "main2");
        c.Fake("vmid=101&hastate=error", "main2");
        c.Fake("vmid=102&lock=suspended", "main2");
        Reload(c);
        if (c.Main is { } main)
        {
            c.Check("목록의 상태", "백업 중 · 실행 중 HA 오류 · 최대 절전", $"{StateOf(c, 100)} · {StateOf(c, 101)} · {StateOf(c, 102)}",
                StateOf(c, 100) == "백업 중" && StateOf(c, 101) == "실행 중 HA 오류" && StateOf(c, 102) == "최대 절전");
            c.Check("문제 목록의 HA", "101 db-01 — HA 오류", string.Join(" / ", main.Problems.Select(p => p.Text)),
                main.Problems.Count(p => p.Text.Contains("101 db-01") && p.Text.Contains("HA 오류")) == 1);

            main.SelectedGuest = main.VisibleGuests.First(g => g.VmId == 100);
            c.Pump(300);
            c.Shot("nav-locked-list");
            c.Check("상세의 잠긴 까닭과 HA", "백업 중 · … HA 실행 중", $"{Find<TextBlock>(c, "StateText").Text}{main.GuestIdentity}",
                Find<TextBlock>(c, "StateText").Text == "백업 중" && main.GuestIdentity.EndsWith("HA 실행 중", StringComparison.Ordinal));
            ClickAt(c, Find<Control>(c, "ShutdownSplit"));
            c.WaitFor(() => AppServices.Dialogs.Current is not null);
            c.Shot("nav-locked-confirm");
            var asked = AppServices.Dialogs.Current?.Message ?? "없음";
            c.Check("잠긴 게스트를 끌 때", "백업 중이라 거절될 수 있다고 알린다", asked.Split('\n')[^1], asked.Contains("백업 중 — 잠겨 있어"));
            AppServices.Dialogs.Current?.CancelCommand.Execute(null);

            main.SelectedGuest = main.VisibleGuests.First(g => g.VmId == 102);
            c.Pump(300);
            c.Shot("nav-hibernated");
            c.Check("최대 절전한 VM 의 시작 단추", "이어서 켜기", LabelOf(Find<Button>(c, "StartButton")), LabelOf(Find<Button>(c, "StartButton")) == "이어서 켜기");
        }
        else
        {
            c.Shot("nav-locked-cards");
            c.Check("카드의 상태", "백업 중 · 최대 절전 · HA 오류", string.Join(" · ", new[] { "백업 중", "최대 절전" }.Where(t => HasTextExact(c, t))
                    .Append(HasRun(c, "HA 오류") ? "HA 오류" : "HA 없음")),
                HasTextExact(c, "백업 중") && HasTextExact(c, "최대 절전") && HasRun(c, "HA 오류") && !HasRun(c, "HA 실행 중"));
            await c.Wait(AppServices.Navigator.PushAsync(new GuestDetailViewModel(c.Session, Guest(c, 100))));
            c.Pump(1200);
            c.Shot("nav-locked-detail");
            c.Check("상세의 상태", "백업 중 · HA 실행 중", string.Join(" · ", new[] { "백업 중", "HA 실행 중" }.Where(t => HasTextExact(c, t))),
                HasTextExact(c, "백업 중") && HasTextExact(c, "HA 실행 중"));
            await HomeAsync(c, home);
            await c.Wait(AppServices.Navigator.PushAsync(new GuestDetailViewModel(c.Session, Guest(c, 102))));
            c.Pump(1200);
            c.Shot("nav-hibernated");
        }

        await OpenAsync(c, 100, "summary");
        c.Pump(800);
        c.Shot("nav-locked-window");
        c.Check("관리 창의 상태", "백업 중", string.Join(" · ", new[] { "백업 중", "HA 실행 중" }.Where(t => HasTextExact(c, t))),
            HasTextExact(c, "백업 중") && (!c.Desktop || HasTextExact(c, "HA 실행 중")));
        await BackAsync(c);

        // 이어서 켜면 잠금도 풀린다
        ClickAt(c, Visible<Button>(c).First(b => LabelOf(b) == "이어서 켜기"));
        c.WaitFor(() => AppServices.Dialogs.Current is not null);
        c.Check("이어서 켤 때 묻는 말", "이어서 켤까요?", AppServices.Dialogs.Current?.Message ?? "없음",
            AppServices.Dialogs.Current?.Message.Contains("이어서 켤까요?") == true);
        Confirm(c);
        var guest = c.Main?.SelectedGuest ?? Guest(c, 102);
        c.WaitFor(() => guest.IsRunning && c.Session.Tasks.RunningFor(102) is null, 15000);
        c.Pump(300);
        c.Shot("nav-hibernated-started");
        c.Check("이어서 켠 뒤", "running · 잠금 없음", $"{guest.Status} · {guest.Lock ?? "잠금 없음"}", guest is { IsRunning: true, Lock: null });

        await HomeAsync(c, home);
        c.Fake("vmid=102&status=stopped", "guest");
        foreach (var vmid in new[] { 100, 101, 102 }) c.Fake($"vmid={vmid}", "main2");
        Reload(c);
    }

    /// <summary>저장하지 않은 것이 있는 화면을 떠날 때 — 한 번 묻고, 버리면 다시 묻지 않는다. 글 편집은 check:node 가 본다.</summary>
    private static async Task UnsavedAsync(CheckContext c, object? home)
    {
        var asked = new List<int>();
        foreach (var vmid in new[] { 100, 101, 200 })
        {
            await OpenQuickAsync(vmid);
            PressBack(c);
            if (AppServices.Dialogs.IsDialogOpen) asked.Add(vmid);
            await HomeAsync(c, home);
        }

        c.Check("고치지 않은 간편 설정", "뒤로 가도 묻지 않는다", asked.Count == 0 ? "묻지 않음" : $"물음 {string.Join(",", asked)}", asked.Count == 0);

        await EditMemoryAsync();
        if (c.Desktop) // 탭만 바꾸면 묻지 않는다
        {
            OpenTab(c, "GuestTab_Summary");
            OpenTab(c, "GuestTab_Hardware");
        }

        Click(c, "GuestHardware_All");
        Leave(L.T("GuestHardware_Quick"), () =>
        {
            Click(c, "GuestHardware_Quick");
            return Field(c, "CreateGuestWindow_09").Text;
        });
        await HomeAsync(c, home);

        var texts = new SubTabsView([("GuestTab_Summary", () => new TextBlock()),
            ("NodeTab_Hosts", () => new TextEditTab(() => Task.FromResult(("127.0.0.1", "")), (_, _) => Task.CompletedTask, "NodeHosts_Hint", "NodeTab_Hosts"))]);
        await c.Wait(AppServices.Navigator.PushViewAsync("하위 탭", texts));
        texts.Open("NodeTab_Hosts");
        c.Pump(500);
        Type(c, Visible<TextBox>(c).Single(), "9999");
        texts.Open("GuestTab_Summary");
        Leave("다른 하위 탭의 글", () => texts.HasUnsavedChanges ? "9999" : "없어짐");
        await HomeAsync(c, home);

        if (!c.Desktop) return;

        await EditMemoryAsync();
        Press(c, Key.Down, KeyModifiers.Alt);
        var askedOnce = AppServices.Dialogs.IsDialogOpen;
        Confirm(c);
        c.Pump(800);
        var moved = $"{Place(c)} · 다시 물음 {AppServices.Dialogs.IsDialogOpen}";
        Click(c, "GuestHardware_All"); // 고른 탭을 기억한다 — 다음 검사가 처음처럼 시작하게 되돌린다
        OpenTab(c, "GuestTab_Summary");
        PressBack(c);
        c.Check("버리고 다른 게스트로", "한 번 묻고 옮기며, 거기서 뒤로 갈 때는 묻지 않는다", $"물음 {askedOnce} · {moved} · 나감 {c.Nav.CurrentPage == home}",
            askedOnce && moved == "101 · db-01 hardware · 다시 물음 False" && c.Nav.CurrentPage == home);
        await HomeAsync(c, home);

        async Task OpenQuickAsync(int vmid)
        {
            await OpenAsync(c, vmid, "hardware");
            Click(c, "GuestHardware_Quick");
            c.WaitFor(() => FieldOrNull(c, "CreateGuestWindow_09") is { Text.Length: > 0 });
        }

        async Task EditMemoryAsync()
        {
            await OpenQuickAsync(100);
            Type(c, Field(c, "CreateGuestWindow_09"), "9999");
        }

        void Leave(string name, Func<string?> value)
        {
            var page = c.Nav.CurrentPage;
            PressBack(c);
            c.Shot("nav-unsaved");
            var question = AppServices.Dialogs.Current?.Message;
            AppServices.Dialogs.Current?.CancelCommand.Execute(null);
            c.Pump(500);
            var kept = c.Nav.CurrentPage == page ? value() : "나감";
            c.Window.RaiseEvent(new RoutedEventArgs(TopLevel.BackRequestedEvent)); // 이번에는 기기의 뒤로 가기로
            c.Pump(500);
            var again = AppServices.Dialogs.IsDialogOpen;
            if (again) Confirm(c);
            c.Pump(500);
            c.Check($"저장하지 않은 {name}", "뒤로 가면 묻고, 취소하면 그대로, 버리면 더 묻지 않고 나간다",
                $"{question ?? "묻지 않음"} · 취소 뒤 {kept} · 기기의 뒤로 물음 {again} · 나감 {c.Nav.CurrentPage != page} · 다시 물음 {AppServices.Dialogs.IsDialogOpen}",
                question == L.T("Nh_DiscardText") && kept == "9999" && again && c.Nav.CurrentPage != page && !AppServices.Dialogs.IsDialogOpen);
        }
    }

    /// <summary>기기의 뒤로 가기 — 메뉴나 목록이 펼쳐져 있으면 그것만 닫는다.</summary>
    private static async Task BackClosesMenusAsync(CheckContext c, object? home)
    {
        await OpenAsync(c, 100, "hardware");
        Click(c, "GuestHardware_All");
        c.WaitFor(() => Visible<Button>(c).Any(b => LabelOf(b) == L.T("Hw_AddMenu")));
        var add = Visible<Button>(c).First(b => LabelOf(b) == L.T("Hw_AddMenu"));
        ClickAt(c, add);
        Back("단추의 메뉴를", () => add.Flyout!.IsOpen);
        await HomeAsync(c, home);

        await c.Wait(AppServices.Navigator.PushViewAsync(L.T("MainWindow_04"), new AppSettingsPage(new AppSettings())));
        c.Pump(300);
        var choices = Visible<ComboBox>(c).First();
        ClickAt(c, choices);
        Back("고르는 칸의 목록을", () => choices.IsDropDownOpen);
        await HomeAsync(c, home);

        void Back(string name, Func<bool> isOpen)
        {
            var page = c.Nav.CurrentPage;
            c.Pump(300);
            var opened = isOpen();
            c.Window.RaiseEvent(new RoutedEventArgs(TopLevel.BackRequestedEvent));
            c.Pump(500);
            c.Check($"{name} 연 채 뒤로 가기", "그것만 닫히고 화면은 그대로", $"열림 {opened} → {isOpen()} · 화면 {c.Nav.CurrentPage == page}",
                opened && !isOpen() && c.Nav.CurrentPage == page);
        }
    }

    /// <summary>도는 작업과 실패를 메인 화면과 관리 창에서 알고, 그 자리에서 목록과 로그를 본다.</summary>
    private static async Task TasksAsync(CheckContext c, MainViewModel main, AppSettingsStore store)
    {
        c.Fake("running=100,200", "main2");
        Reload(c);
        c.Check("상태줄의 작업", "진행 중 2 · 실패 1", ChipText(c), ChipText(c) == "진행 중 2 · 실패 1");

        ClickAt(c, Find<TaskChip>(c, "TaskChip"));
        c.Pump(400);
        c.Shot("nav-task-dock");
        c.Check("본 실패", "목록을 펼쳐 보았으면 칩과 요약의 문제에서 빠진다", $"{ChipText(c)} · 문제 '{string.Join(" / ", main.Problems.Select(p => p.Text))}'",
            ChipText(c) == "진행 중 2" && main.Problems.All(p => p.Target is not null));
        var dock = Find<RecentTaskList>(c, "TaskDock");
        double Height() => c.Nav.CurrentPage!.GetVisualDescendants().OfType<Grid>().First(g => g.Name == "Layout").RowDefinitions[3].ActualHeight;
        c.Check("펼친 작업 목록", "200px", $"{Height():0}px", Height() == 200);

        var splitter = Visible<GridSplitter>(c).Last();
        var from = splitter.TranslatePoint(new Point(splitter.Bounds.Width / 2, splitter.Bounds.Height / 2), c.Window)!.Value;
        c.Window.MouseMove(from);
        c.Window.MouseDown(from, MouseButton.Left);
        c.Window.MouseMove(from - new Vector(0, 60));
        c.Window.MouseUp(from - new Vector(0, 60), MouseButton.Left);
        c.Pump(400);
        var kept = await Loaded(c, store.LoadAsync());
        c.Check("작업 목록의 높이", "260 · 펼친 채 저장", $"{Height():0} · 저장 {kept.TaskPanelHeight:0} · {kept.TaskPanelOpen}",
            Math.Abs(Height() - 260) < 2 && Math.Abs(kept.TaskPanelHeight - 260) < 2 && kept.TaskPanelOpen);
        c.Shot("nav-task-dock-tall");
        var texts = dock.GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text).ToHashSet();
        c.Check("작업 목록의 줄", "도는 백업과 실패한 까닭", $"{texts.Contains("백업 · 100 web-01")} · {texts.Any(t => t?.Contains("got timeout") == true)}",
            texts.Contains("백업 · 100 web-01") && texts.Any(t => t?.Contains("got timeout") == true));
        c.Fake("tasks_forbidden=1");
        Reload(c);
        c.Shot("nav-task-dock-forbidden");
        var error = c.Session.RecentTasks.Error;
        c.Check("작업을 읽지 못할 때", "목록 위에 까닭을 보이고 읽었던 줄은 그대로", $"{error ?? "없음"} · {HasTextExact(c, "백업 · 100 web-01")}",
            error is not null && HasTextExact(c, error) && HasTextExact(c, "백업 · 100 web-01"));
        c.Fake("tasks_forbidden=0");
        Reload(c);
        c.Window.Width = 900;
        c.Window.Height = 600;
        c.Pump(500);
        c.Shot("nav-task-dock-small");
        c.Check("작은 창의 작업 목록", "게스트 목록 자리를 남긴다", $"{Height():0}px · 목록 {Find<DataGrid>(c, "GuestGrid").Bounds.Height:0}px",
            Height() >= 120 && Find<DataGrid>(c, "GuestGrid").Bounds.Height > 100);
        c.Window.Width = 1280;
        c.Window.Height = 820;
        c.Pump(500);

        main.NavIndex = 3;
        c.Pump(300);
        c.Check("작업 탭", "아래 목록과 칩은 감춘다(같은 목록)", $"목록 {dock.IsEffectivelyVisible} · 칩 {Visible<TaskChip>(c).Any()}",
            !dock.IsEffectivelyVisible && !Visible<TaskChip>(c).Any());
        main.NavIndex = 0;
        ClickAt(c, Find<TaskChip>(c, "TaskChip"));
        c.Check("다시 누르면", "접힌다", $"{dock.IsEffectivelyVisible}", !dock.IsEffectivelyVisible);

        // 관리 창 — 메뉴 아래의 칩, 목록, 로그. 돌던 백업 둘이 실패로 끝났다
        c.Fake("running=100&result=job%20errors", "main2");
        await OpenAsync(c, 101, "summary");
        c.WaitFor(() => ChipText(c) == "진행 중 1 · 실패 2");
        c.Shot("nav-window-tasks");
        c.Check("관리 창의 작업", "본 것은 빼고 진행 중 1 · 실패 2", ChipText(c), ChipText(c) == "진행 중 1 · 실패 2");
        var window = c.Nav.CurrentPage;
        ClickAt(c, Visible<TaskChip>(c).First());
        c.Shot("nav-window-task-sheet");
        var failed = TextBlocks(c).First(t => t.Text == "VM 종료 · 101 db-01");
        if (PlatformInfo.IsTouch) ClickAt(c, failed);
        else DoubleClick(c, failed);
        c.WaitFor(() => c.Nav.CurrentPage?.DataContext is TaskLogViewModel);
        var opened = (c.Nav.CurrentPage?.DataContext as TaskLogViewModel)?.TaskItem.Type;
        c.Check("시트에서 작업을 열면", "그 작업의 로그", $"{opened ?? "안 열림"} · 시트 {AppServices.Dialogs.IsSheetOpen}",
            opened == "qmshutdown" && !AppServices.Dialogs.IsSheetOpen);
        await BackAsync(c);
        c.Check("로그에서 뒤로", "보던 관리 창, 목록에서 본 실패는 칩에서 빠짐", $"{c.Nav.CurrentPage == window} · {ChipText(c)}",
            c.Nav.CurrentPage == window && ChipText(c) == "진행 중 1");
        await BackAsync(c);
        c.Fake("running=", "main2");
        Reload(c);
    }

    /// <summary>관리 창에서 다른 게스트·노드로 바로 옮긴다 — 보던 탭 그대로, 화면은 쌓이지 않는다.</summary>
    private static async Task TargetsAsync(CheckContext c, MainViewModel main)
    {
        main.SelectedGuest = main.Guests.First(g => g.VmId == 100);
        c.Pump(300);
        CheckTabsStay(c, "메인 화면");
        await OpenAsync(c, 100, "hardware");
        CheckTabsStay(c, "관리 창");
        var first = c.Nav.CurrentPage!;
        c.Shot("nav-target");
        Visible<ListBoxItem>(c).First(i => i is { IsSelected: true, Tag: NavTab }).Focus();
        Press(c, Key.Tab);
        var next = c.Window.FocusManager!.GetFocusedElement() as Control;
        c.Check("메뉴에서 Tab", "제목 줄이 아니라 오른쪽 내용으로", next is null ? "없음" : LabelOf(next), next?.FindAncestorOfType<NavWindow>() is not null);
        Press(c, Key.Down, KeyModifiers.Alt);
        c.Check("Alt+↓", "101 db-01 의 하드웨어 · 앞 창은 사라짐", $"{Place(c)} · 붙어 있음 {first.IsAttachedToVisualTree()}",
            Place(c) == "101 · db-01 hardware" && !first.IsAttachedToVisualTree());

        // 저장하지 않은 값
        Click(c, "GuestHardware_Quick");
        c.WaitFor(() => FieldOrNull(c, "CreateGuestWindow_09") is { Text.Length: > 0 });
        Type(c, Field(c, "CreateGuestWindow_09"), "2222");
        Press(c, Key.Up, KeyModifiers.Alt);
        c.Shot("nav-target-unsaved");
        var asked = AppServices.Dialogs.Current?.Message;
        AppServices.Dialogs.Current?.CancelCommand.Execute(null);
        c.Pump(300);
        c.Check("고친 값이 있을 때", "버릴지 묻고, 취소하면 그대로", $"{asked ?? "묻지 않음"} · {Place(c)}", asked is not null && Place(c) == "101 · db-01 hardware");

        // 단추를 눌러 찾아 고른다
        Click(c, "Lk_OtherGuest");
        c.WaitFor(() => Picker(c) is not null);
        c.Shot("nav-target-list");
        c.Check("대상 목록", "게스트 5개 · 지금 것이 골라져 있다", $"{Picker(c)?.Count} · {Picker(c)?.Selected?.Title}",
            Picker(c) is { Count: 5, Selected.Title: "101 db-01" });
        c.Window.KeyTextInput("pve2 d");
        c.Pump(300);
        c.Shot("nav-target-found");
        Press(c, Key.Enter);
        if (AppServices.Dialogs.IsDialogOpen) Confirm(c);
        c.Pump(500);
        c.Shot("nav-target-ct");
        c.Check("찾아 고르면", "200 dns 의 같은 탭", Place(c), Place(c) == "200 · dns hardware");

        // 없는 탭이면 첫 탭
        OpenTab(c, "GuestTab_Dns");
        Press(c, Key.Up, KeyModifiers.Alt);
        c.Check("그 탭이 없는 대상", "102 win11-test 의 요약", Place(c), Place(c) == "102 · win11-test summary");

        await BackAsync(c);
        c.Check("뒤로 한 번", "메인 화면 · 마지막에 본 게스트가 골라져 있다", $"{c.Nav.CurrentPage is MainView} · {main.SelectedGuest?.Name}",
            c.Nav.CurrentPage is MainView && main.SelectedGuest?.VmId == 102);

        await OpenNodeAsync(c, "pve1", "NodeTab_Dns");
        Press(c, Key.Down, KeyModifiers.Alt);
        c.Shot("nav-target-node");
        c.Check("노드", "pve2 의 DNS", Place(c), Place(c).Contains("pve2") && Place(c).EndsWith(" dns", StringComparison.Ordinal));
        await BackAsync(c);

        await OpenStorageAsync(c, "local", "StorageContent_Iso");
        Press(c, Key.Down, KeyModifiers.Alt);
        c.Shot("nav-target-storage");
        c.Check("저장소", "같은 노드의 local-lvm", Place(c), Place(c).Contains("local-lvm"));
        await BackAsync(c);

        await OpenStorageAsync(c, "nas", "GuestTab_Summary");
        Press(c, Key.Down, KeyModifiers.Alt);
        var canSwitch = Visible<Button>(c).Any(b => LabelOf(b) == L.T("Lk_OtherStorage"));
        c.Check("그 노드에 하나뿐인 저장소", "그대로 — 고르는 단추도 없다", $"{Place(c)} · 단추 {canSwitch}", Place(c).Contains("nas") && !canSwitch);
        await BackAsync(c);
        main.SelectedGuest = null;
    }

    /// <summary>관리 창을 연 사이 다른 노드로 옮겨 간 게스트 — 그리로 옮겨 가도, 열어 둔 탭을 다시 읽어도 새 노드에 묻는다.</summary>
    private static async Task MovedAsync(CheckContext c, object? home)
    {
        await OpenAsync(c, 100, "tasks");
        c.Fake("vmid=101&node=pve2", "main2");
        c.Pump(5200); // 5초 안에 읽은 현황은 다시 읽지 않는다
        var asked = NewRequests(c, "/qemu/101/", "vmid=101");
        Press(c, Key.Down, KeyModifiers.Alt);
        c.WaitFor(() => asked().Any(path => path.Contains("/tasks")));
        c.Pump(500);
        c.Check("옮겨 간 게스트로 Alt+↓", "101 의 작업 기록까지 pve2 에만 묻는다", $"{Place(c)} · {string.Join(" ", asked())}",
            Place(c) == "101 · db-01 tasks" && asked().Any(path => path.Contains("/tasks")) && asked().All(path => path.StartsWith("/nodes/pve2/", StringComparison.Ordinal)));
        await HomeAsync(c, home);
        Move(c, 101, "pve1");

        await OpenAsync(c, 100, "firewall");
        c.WaitFor(() => Visible<DataGridRow>(c).Any());
        OpenTab(c, "DcTab_Replication");
        c.WaitFor(() => Visible<DataGridRow>(c).Any());
        c.Fake("vmid=100&node=pve2", "main2");
        ComeBack(c);
        asked = NewRequests(c, "/qemu/100/firewall/", "/replication?");
        foreach (var tab in new[] { "DcTab_Replication", "GuestTab_Firewall" })
        {
            OpenTab(c, tab);
            Press(c, Key.F5);
            c.WaitFor(() => Visible<DataGridRow>(c).Any());
        }

        var rows = Visible<DataGridRow>(c).Count();
        OpenTab(c, "DcTab_Replication");
        c.Check("창을 연 채 옮겨 간 게스트", "방화벽과 복제를 pve2 에만 묻고 줄이 그대로 있다",
            $"규칙 {rows}줄 · 복제 {Visible<DataGridRow>(c).Count()}줄 · {string.Join(" ", asked().Distinct())}",
            rows > 0 && Visible<DataGridRow>(c).Any() && asked().Any(path => path.Contains("firewall")) && asked().Any(path => path.Contains("replication"))
            && asked().All(path => path.Contains("/nodes/pve2/")));
        await HomeAsync(c, home);
        Move(c, 100, "pve1");
    }

    /// <summary>관리 창을 연 채 노드가 꺼진다 — 누른 것이 실패하면 까닭을 알리고, 머리글은 옛 상태로 남지 않는다.</summary>
    private static async Task OfflineNodeAsync(CheckContext c, object? home)
    {
        Move(c, 100, "pve2"); // pve1 은 접속한 노드
        FakeConfig(c, 100, "agent=0");
        c.Fake("guest_agent=0");
        await OpenAsync(c, 100, "summary");
        c.WaitFor(() => HasTextExact(c, L.T("Gs_TurnAgentOn")));
        var before = Header();
        c.Fake("offline=pve2", "phone");
        Click(c, "Gs_TurnAgentOn");
        c.WaitFor(() => AppServices.Dialogs.IsDialogOpen);
        var refused = AppServices.Dialogs.Current?.Message ?? "알리지 않음";
        if (AppServices.Dialogs.IsDialogOpen) Confirm(c);
        c.Check("꺼진 노드에 누른 링크", "까닭을 알린다", refused.ReplaceLineEndings(" "), refused.Contains("No route to host"));

        ComeBack(c);
        c.Shot("nav-offline-window");
        var offline = Header();
        var cpu = TextBlocks(c).Select(t => t.Text).FirstOrDefault(t => t?.Contains("% · ") == true || t?.StartsWith("0 ", StringComparison.Ordinal) == true);
        c.Check("꺼진 노드의 게스트 요약", "마지막 값도, 모르는 값의 0 도 보이지 않는다", cpu ?? "없음", cpu is null);
        c.Fake("online=pve2", "phone");
        ComeBack(c);
        c.Check("관리 창의 머리글", "노드가 꺼지면 '알 수 없음'이고 전원 단추가 없다, 켜지면 처음대로", $"{before} → {offline} → {Header()}",
            before.StartsWith("실행 중 · VM · pve2 [종료", StringComparison.Ordinal) && offline.StartsWith("알 수 없음 · VM · pve2", StringComparison.Ordinal)
            && !offline.Contains("종료") && !offline.Contains("정지") && Header() == before);

        await HomeAsync(c, home);
        FakeConfig(c, 100, "agent=1");
        c.Fake("guest_agent=1");
        Move(c, 100, "pve1");

        string Header()
        {
            var header = Visible<GuestHeader>(c).Single();
            return string.Join(" · ", header.GetVisualDescendants().OfType<TextBlock>()
                       .Where(t => t.IsEffectivelyVisible && t.Text?.Length > 0 && t.FindAncestorOfType<Button>() is null).Select(t => t.Text))
                   + $" [{string.Join(" ", header.GetVisualDescendants().OfType<Button>().Where(b => b.IsEffectivelyVisible).Select(LabelOf))}]";
        }
    }

    /// <summary>어느 화면에서나 단축키로 찾아 연다 — 게스트·노드·저장소·풀·메뉴, 콘솔과 전원까지.</summary>
    private static async Task FindAsync(CheckContext c, object? home)
    {
        c.Fake("pools=1", "main2");
        Reload(c);
        var grid = Find<DataGrid>(c, "GuestGrid");
        grid.Focus();
        Open(Key.K, KeyModifiers.Control);
        c.Shot("nav-find");
        c.Check("Ctrl+K", "게스트부터 20줄까지 · 첫 줄이 골라져 있다", $"{Picker(c)?.Count}줄 · {Picker(c)?.Selected?.Title}",
            Picker(c) is { Count: 20, Selected.Title: "100 web-01" });
        Press(c, Key.Escape);
        c.Check("Esc", "닫히고 보던 목록에 초점", $"{AppServices.Dialogs.IsSheetOpen} · {grid.IsKeyboardFocusWithin}",
            !AppServices.Dialogs.IsSheetOpen && grid.IsKeyboardFocusWithin);

        Open(Key.F, KeyModifiers.Control | KeyModifiers.Shift);
        Search("100");
        c.Shot("nav-find-guest");
        c.Check("번호로 찾기", "100 web-01", Titles(), Picker(c)?.Selected?.Title == "100 web-01");
        Press(c, Key.Enter);
        c.Check("Enter", "100 의 관리 창", Place(c), Place(c).StartsWith("100 · web-01", StringComparison.Ordinal));

        // 관리 창 안에서 — 같은 종류는 보던 탭 그대로 바꿔 끼우고, 다른 종류는 위에 쌓는다
        OpenTab(c, "GuestTab_Hardware");
        var depth = c.Nav.StackDepth;
        Open(Key.K, KeyModifiers.Control);
        Search("101");
        Press(c, Key.Enter);
        c.Check("관리 창에서 다른 게스트", $"101 db-01 의 하드웨어 · 화면 {depth}개 그대로", $"{Place(c)} · {c.Nav.StackDepth}개",
            Place(c) == "101 · db-01 hardware" && c.Nav.StackDepth == depth);

        Open(Key.K, KeyModifiers.Control);
        Search("na");
        c.Shot("nav-find-storage");
        c.Check("공유 저장소", "nas 는 한 줄", Titles(), Titles().Split(" / ").Count(t => t == "nas") == 1);
        Search("dns");
        c.Shot("nav-find-dns");
        c.Check("이름이 같은 것부터", "200 dns 다음에 노드의 DNS 메뉴", Titles(), Titles().StartsWith("200 dns / DNS", StringComparison.Ordinal));
        Search("pve1 dns");
        c.Check("두 낱말", "pve1 의 DNS 메뉴만", $"{Titles()} · {Picker(c)?.Selected?.Detail}",
            Picker(c) is { Count: 1, Selected.Title: "DNS" } list && list.Selected.Detail.Contains("pve1"));
        Press(c, Key.Enter);
        c.Check("메뉴 열기", "pve1 의 DNS", Place(c), Place(c).Contains("pve1") && Place(c).EndsWith(" dns", StringComparison.Ordinal));

        Open(Key.K, KeyModifiers.Control);
        Search(L.T("DcTab_Search"));
        Press(c, Key.Enter);
        c.Check("데이터센터 메뉴", "데이터센터의 검색", Place(c), Place(c).EndsWith(" search", StringComparison.Ordinal));

        Open(Key.K, KeyModifiers.Control);
        Search("prod");
        c.Shot("nav-find-pool");
        c.Check("풀 이름", "풀이 그 태그가 붙은 게스트보다 먼저", Titles(), Picker(c)?.Selected?.Title == "prod");
        Press(c, Key.Enter);
        c.WaitFor(() => HasTextExact(c, "web-01"));
        c.Shot("nav-find-pool-open");
        c.Check("풀 열기", "풀의 구성원", $"{HasTextExact(c, "web-01")} · {HasTextExact(c, "dns")}", HasTextExact(c, "web-01") && HasTextExact(c, "dns"));
        await HomeAsync(c, home);

        Open(Key.K, KeyModifiers.Control);
        Search("없는이름");
        c.Shot("nav-find-none");
        c.Check("찾는 것이 없을 때", "0줄 · Enter 를 눌러도 그대로", $"{Picker(c)?.Count}줄", Picker(c)?.Count == 0);
        Press(c, Key.Enter);
        c.Check("찾는 것이 없을 때 Enter", "창이 그대로", $"{AppServices.Dialogs.IsSheetOpen}", AppServices.Dialogs.IsSheetOpen);

        // 줄에서 바로 — 콘솔과 전원
        Search("100");
        Press(c, Key.Enter, KeyModifiers.Control);
        c.WaitFor(() => c.Nav.CurrentPage?.DataContext is ConsoleViewModel);
        c.Check("Ctrl+Enter", "100 의 콘솔", $"{c.Nav.CurrentPage?.DataContext?.GetType().Name}", c.Nav.CurrentPage?.DataContext is ConsoleViewModel);
        c.Pump(500);
        (AppServices.Dialogs.Sheet as IDismissible)?.Dismiss(); // 태블릿은 처음에 손짓 안내가 뜬다
        Press(c, Key.K, KeyModifiers.Control);
        c.Check("콘솔에서 Ctrl+K", "서버로 보낸다(찾기 창이 뜨지 않는다)", $"{AppServices.Dialogs.IsSheetOpen}", !AppServices.Dialogs.IsSheetOpen);
        await HomeAsync(c, home);

        if (!PlatformInfo.IsTouch)
        {
            ClearRequests(c);
            Open(Key.K, KeyModifiers.Control);
            Search("101");
            var actions = Visible<Button>(c).Where(b => b.DataContext is FindAction).Select(b => (Button: b, ((FindAction)b.DataContext!).Label)).ToList();
            c.Check("줄의 단추", "콘솔 · 종료", string.Join(" · ", actions.Select(a => a.Label)), actions.Select(a => a.Label).SequenceEqual(["콘솔", "종료"]));
            ClickAt(c, actions[^1].Button);
            c.WaitFor(() => AppServices.Dialogs.IsDialogOpen);
            c.Shot("nav-find-shutdown");
            Press(c, Key.K, KeyModifiers.Control);
            c.Check("확인 창 위에서 Ctrl+K", "뜨지 않는다", $"{AppServices.Dialogs.IsSheetOpen}", !AppServices.Dialogs.IsSheetOpen);
            Confirm(c);
            c.WaitFor(() => Requests(c).Count > 0);
            c.Check("종료", "묻고 나서 보낸다", string.Join(" / ", Requests(c).Select(Text)), Requests(c).Any(r => Text(r).Contains("/101/status/shutdown")));
            c.WaitFor(() => c.Session.Tasks.RunningFor(101) is null, 15000);
        }

        await HomeAsync(c, home);
        c.Fake("pools=0", "main2");
        Reload(c);

        void Open(Key key, KeyModifiers modifiers)
        {
            Press(c, key, modifiers);
            c.WaitFor(() => Picker(c) is { Count: > 0 });
        }

        void Search(string text)
        {
            Type(c, Visible<TextBox>(c).First(t => t.Name == "Query"), text);
            c.Pump(300);
        }

        string Titles() => string.Join(" / ", (Picker(c)?.GetVisualDescendants().OfType<ListBoxItem>() ?? []).Select(i => i.DataContext)
            .OfType<FindItem>().Select(i => i.Title).Take(8));
    }

    /// <summary>휴대폰은 첫 화면 위의 돋보기로 — 노드도 메뉴도 찾아 연다.</summary>
    private static async Task PhoneFindAsync(CheckContext c, object? home)
    {
        OpenPhoneFinder(c);
        c.Shot("nav-find");
        var shell = c.Window.GetVisualDescendants().OfType<AppShell>().First();
        shell.ApplyKeyboardInset(330);
        c.Pump(300);
        c.Shot("nav-find-keyboard");
        var bottom = Picker(c)!.TranslatePoint(new Point(0, Picker(c)!.Bounds.Height), c.Window)!.Value.Y;
        c.Check("키보드가 올라오면", "목록이 키보드 위에서 끝난다", $"{bottom:0} / {c.Window.Height - 330:0}", bottom <= c.Window.Height - 330);
        shell.ApplyKeyboardInset(0);
        Type(c, Visible<TextBox>(c).First(t => t.Name == "Query"), "pve2");
        c.Pump(300);
        c.Shot("nav-find-node");
        c.Check("노드 이름으로 찾기", "pve2", Picker(c)?.Selected?.Title ?? "없음", Picker(c)?.Selected?.Title == "pve2");
        ClickAt(c, TextBlocks(c).First(t => t.Text == "pve2"));
        c.WaitFor(() => c.Nav.CurrentPage?.DataContext is NodeDetailViewModel);
        c.Check("누르면", "그 노드의 상세", $"{(c.Nav.CurrentPage?.DataContext as NodeDetailViewModel)?.Node.Node}",
            (c.Nav.CurrentPage?.DataContext as NodeDetailViewModel)?.Node.Node == "pve2");
        await HomeAsync(c, home);

        OpenPhoneFinder(c);
        Type(c, Visible<TextBox>(c).First(t => t.Name == "Query"), "pve1 dns");
        c.Pump(300);
        ClickAt(c, TextBlocks(c).First(t => t.Text == "DNS"));
        c.Pump(500);
        c.Shot("nav-find-menu");
        c.Check("메뉴를 고르면", "메뉴 목록을 거치지 않고 그 화면", $"{(c.Nav.CurrentPage as ContentPage)?.Header}",
            (c.Nav.CurrentPage as ContentPage)?.Header as string == "DNS · pve1");
        await HomeAsync(c, home);
    }

    private static void OpenPhoneFinder(CheckContext c)
    {
        ClickAt(c, c.Window.GetVisualDescendants().OfType<Button>().First(b => b.IsEffectivelyVisible
            && ToolTip.GetTip(b) as string == L.T("Shell_Find")));
        c.WaitFor(() => Picker(c) is { Count: > 0 });
        c.Pump(300);
    }

    /// <summary>휴대폰에서 어디로 열든 목록의 그 게스트다 — 도는 작업과 즐겨찾기가 함께 보인다.</summary>
    private static async Task PhoneSameGuestAsync(CheckContext c, object? home)
    {
        c.Fake("running=200", "main2");
        Reload(c);
        c.WaitFor(() => Guest(c, 200).RunningTask is not null);
        GuestTasks.ToggleFavorite(c.Session, Guest(c, 200));

        var opened = new List<string>();
        OpenPhoneFinder(c);
        Type(c, Visible<TextBox>(c).First(t => t.Name == "Query"), "200");
        c.Pump(300);
        ClickAt(c, TextBlocks(c).First(t => t.Text == "200 dns"));
        Opened("찾기");
        c.Shot("nav-same-guest");
        ((GuestDetailViewModel)c.Nav.CurrentPage!.DataContext!).ToggleFavoriteCommand.Execute(null);
        var favorites = GuestListStore.Load(c.Session.Profile.Id).Favorites;
        c.Check("찾아 연 게스트의 즐겨찾기", "한 번 누르면 풀리고, 목록에서도 풀린다", $"저장된 것 {favorites.Count}개 · 목록 {Guest(c, 200).IsFavorite}",
            favorites.Count == 0 && !Guest(c, 200).IsFavorite);
        await HomeAsync(c, home);

        await OpenDatacenterAsync(c, "DcTab_Search");
        c.WaitFor(() => HasTextExact(c, "dns"));
        ClickAt(c, TextBlocks(c).First(t => t.Text == "dns"));
        Opened("데이터센터 검색");
        await HomeAsync(c, home);

        OpenPhoneFinder(c);
        Type(c, Visible<TextBox>(c).First(t => t.Name == "Query"), "pve2");
        c.Pump(300);
        ClickAt(c, TextBlocks(c).First(t => t.Text == "pve2"));
        c.WaitFor(() => c.Nav.CurrentPage?.DataContext is NodeDetailViewModel);
        var node = (NodeDetailViewModel)c.Nav.CurrentPage!.DataContext!;
        c.Fake("vmid=101&node=pve2", "main2");
        await c.Wait(node.ReloadCommand.ExecuteAsync(null));
        c.Pump(500);
        var moved = node.Guests.FirstOrDefault(g => g.VmId == 101);
        opened.Add($"노드에 새로 온 101 {(ReferenceEquals(moved, Guest(c, 101)) ? "같음" : "다름")}");
        node.OpenGuestCommand.Execute(node.Guests.First(g => g.VmId == 200));
        Opened("노드 상세");
        c.Check("찾기·검색·노드에서 연 게스트", "모두 목록의 그 게스트이고 도는 백업이 보인다", string.Join(" / ", opened),
            opened.SequenceEqual(["찾기 vzdump 같음", "데이터센터 검색 vzdump 같음", "노드에 새로 온 101 같음", "노드 상세 vzdump 같음"]));
        await HomeAsync(c, home);
        c.Fake("vmid=101&node=pve1", "main2");
        c.Fake("running=", "main2");
        Reload(c);

        void Opened(string from)
        {
            c.WaitFor(() => c.Nav.CurrentPage?.DataContext is GuestDetailViewModel);
            c.Pump(500);
            var guest = (c.Nav.CurrentPage?.DataContext as GuestDetailViewModel)?.Guest;
            opened.Add($"{from} {guest?.RunningTask?.Type ?? "작업 없음"} {(ReferenceEquals(guest, Guest(c, 200)) ? "같음" : "다름")}");
        }
    }

    /// <summary>목록의 오른쪽 클릭 메뉴에서 바로 스냅숏을 찍고 백업한다 — 목록은 그대로 있다.</summary>
    private static async Task QuickActionsAsync(CheckContext c, MainViewModel main, object? home)
    {
        c.Fake("no_snapshot=200");
        OpenRowMenu(c, 200);
        c.WaitFor(() => main.NoSnapshotReason is not null);
        c.Shot("nav-snapshot-locked");
        var item = MenuItemOf(c, "Shell_TakeSnapshot");
        c.Check("스냅숏이 안 되는 게스트", "메뉴가 잠기고 까닭이 도움 글로", $"{item.IsEffectivelyEnabled} · {ToolTip.GetTip(item)}",
            !item.IsEffectivelyEnabled && ToolTip.GetTip(item) as string == L.T("Gs_NoSnapshot"));
        Press(c, Key.Escape);

        ClearRequests(c);
        OpenRowMenu(c, 100);
        c.Pump(300);
        c.Shot("nav-row-menu");
        ClickAt(c, MenuItemOf(c, "Shell_TakeSnapshot"));
        c.WaitFor(() => AppServices.Dialogs.IsSheetOpen);
        c.Shot("nav-snapshot-form");
        Type(c, Field(c, "MainWindow_40"), "before-patch");
        Click(c, "Common_Ok");
        c.WaitFor(() => Requests(c).Count > 0);
        c.Check("스냅숏 찍기", "창에서 한 번 — 적은 이름으로 보내고 목록에 그대로 있다", $"{string.Join(" / ", Requests(c).Select(Text))} · {c.Nav.CurrentPage == home}",
            Requests(c) is [{ } sent] && sent["path"].EndsWith("/qemu/100/snapshot", StringComparison.Ordinal) && sent["snapname"] == "before-patch"
            && c.Nav.CurrentPage == home && !AppServices.Dialogs.IsSheetOpen);
        c.WaitFor(() => c.Session.Tasks.RunningFor(100) is null, 15000);

        ClearRequests(c);
        OpenRowMenu(c, 100);
        ClickAt(c, MenuItemOf(c, "Shell_BackupNow"));
        c.WaitFor(() => Combos(c).FirstOrDefault() is { SelectedIndex: >= 0 });
        c.Pump(500);
        c.Shot("nav-backup-window");
        if (!PlatformInfo.IsTouch) c.Check("백업 창", "맨 위 칸에 초점", $"{Combos(c)[0].IsFocused}", Combos(c)[0].IsFocused);
        Click(c, "BackupWindow_12");
        c.WaitFor(() => Requests(c).Count > 0);
        c.Check("지금 백업", "시작하면 창이 닫히고 목록에 그대로 있다", $"{string.Join(" / ", Requests(c).Select(Text))} · 창 {AppServices.Dialogs.IsSheetOpen}",
            Requests(c) is [{ } backup] && backup["path"].EndsWith("/vzdump", StringComparison.Ordinal) && backup["vmid"] == "100"
            && c.Nav.CurrentPage == home && !AppServices.Dialogs.IsSheetOpen);
        c.WaitFor(() => c.Session.Tasks.RunningFor(100) is null, 15000);

        await OpenAsync(c, 200, "snapshots");
        c.WaitFor(() => HasTextExact(c, L.T("Gs_NoSnapshot")));
        OpenTab(c, "GuestTab_Summary");
        OpenTab(c, "GuestTab_Snapshots");
        c.Pump(500);
        c.Shot("nav-snapshot-tab-locked");
        var create = Visible<Button>(c).First(b => LabelOf(b) == L.T("SnapshotDialog_08"));
        c.Check("스냅숏 탭", "[만들기]가 잠기고, 다녀와도 까닭이 남아 있다", $"{create.IsEffectivelyEnabled} · {HasTextExact(c, L.T("Gs_NoSnapshot"))}",
            !create.IsEffectivelyEnabled && HasTextExact(c, L.T("Gs_NoSnapshot")));
        main.SelectedGuest = null;
        await HomeAsync(c, home);
    }

    /// <summary>키보드가 붙은 태블릿 — 길게 눌러 연 메뉴에서 Esc 는 뒤의 상세가 아니라 메뉴를 닫는다.</summary>
    private static void HeldMenu(CheckContext c, MainViewModel main)
    {
        main.SelectedGuest = main.Guests.First(g => g.VmId == 100);
        c.Pump(600);
        var row = Visible<DataGridRow>(c).First(r => r.DataContext is PveResource { VmId: 100 });
        var at = row.TranslatePoint(new Point(300, row.Bounds.Height / 2), c.Window)!.Value;
        var finger = c.Window.TouchBegin(at, RawInputModifiers.None);
        c.WaitFor(() =>
        {
            Dispatcher.UIThread.Post(() => { }); // 화면 없는 환경은 할 일이 있을 때만 타이머(길게 누르기)를 돌린다
            return MenuShown();
        }, 3000);
        c.Window.TouchEnd(finger, at, RawInputModifiers.None);
        c.Pump(300);
        var shown = MenuShown();
        Press(c, Key.Escape);
        c.Check("길게 눌러 연 메뉴에서 Esc", "메뉴만 닫히고 상세는 그대로", $"메뉴 {shown} → {MenuShown()} · 상세 {main.SelectedGuest?.VmId}",
            shown && !MenuShown() && main.SelectedGuest?.VmId == 100);
        Press(c, Key.Escape);
        c.Check("한 번 더 Esc", "상세가 닫힌다", $"{main.HasSelectedGuest}", !main.HasSelectedGuest);

        bool MenuShown() => c.Window.GetVisualDescendants().OfType<MenuItem>().Any(m => m.IsEffectivelyVisible);
    }

    /// <summary>휴대폰은 목록의 ⋯ 와 상세에서.</summary>
    private static async Task PhoneQuickActionsAsync(CheckContext c, object? home)
    {
        c.Fake("no_snapshot=200");
        var sheet = GuestTasks.ShowMenuAsync(c.Session, Guest(c, 200));
        c.Pump(800);
        c.Shot("nav-snapshot-locked");
        var locked = Visible<Button>(c).First(b => LabelOf(b) == L.T("Shell_TakeSnapshot"));
        c.Check("스냅숏이 안 되는 게스트", "단추가 잠기고 까닭이 보인다", $"{locked.IsEffectivelyEnabled} · {HasTextExact(c, L.T("Gs_NoSnapshot"))}",
            !locked.IsEffectivelyEnabled && HasTextExact(c, L.T("Gs_NoSnapshot")));
        (AppServices.Dialogs.Sheet as IDismissible)?.Dismiss();
        await c.Wait(sheet);

        ClearRequests(c);
        sheet = GuestTasks.ShowMenuAsync(c.Session, Guest(c, 100));
        c.Pump(800);
        c.Shot("nav-row-menu");
        Click(c, "Shell_TakeSnapshot");
        c.WaitFor(() => FieldOrNull(c, "MainWindow_40") is not null);
        c.Shot("nav-snapshot-form");
        Type(c, Field(c, "MainWindow_40"), "before-patch");
        Click(c, "Common_Ok");
        c.WaitFor(() => Requests(c).Count > 0);
        c.Check("스냅숏 찍기", "적은 이름으로 보낸다", string.Join(" / ", Requests(c).Select(Text)), Requests(c) is [{ } sent] && sent["snapname"] == "before-patch");
        await c.Wait(sheet);
        c.WaitFor(() => Guest(c, 100).RunningTask is null, 15000);

        await c.Wait(AppServices.Navigator.PushAsync(new GuestDetailViewModel(c.Session, Guest(c, 200))));
        c.Pump(1000);
        c.Shot("nav-snapshot-detail");
        c.Check("상세의 스냅숏", "[만들기]가 잠기고 까닭이 보인다", $"{HasTextExact(c, L.T("Gs_NoSnapshot"))}",
            HasTextExact(c, L.T("Gs_NoSnapshot")) && !HasTextExact(c, L.T("Snapshot_None"))
            && !Visible<Button>(c).First(b => LabelOf(b) == L.T("Snapshot_Create")).IsEffectivelyEnabled);
        ClearRequests(c);
        ClickAt(c, Visible<Button>(c).First(b => LabelOf(b) == L.T("Shell_BackupNow")));
        c.WaitFor(() => Combos(c).FirstOrDefault() is { SelectedIndex: >= 0 });
        c.Pump(500);
        c.Shot("nav-backup-page");
        Click(c, "BackupWindow_12");
        c.WaitFor(() => Requests(c).Count > 0 && c.Nav.CurrentPage?.DataContext is GuestDetailViewModel);
        c.Pump(300);
        c.Shot("nav-backup-running");
        c.Check("지금 백업", "시작하면 상세로 돌아와 진행을 보인다", $"{string.Join(" / ", Requests(c).Select(Text))} · {Guest(c, 200).RunningTask?.Type}",
            Requests(c) is [{ } backup] && backup["vmid"] == "200" && c.Nav.CurrentPage?.DataContext is GuestDetailViewModel);
        c.WaitFor(() => Guest(c, 200).RunningTask is null, 15000);
        await HomeAsync(c, home);
    }

    /// <summary>콘솔·셸은 누르면 바로 열리고 보던 탭은 그대로다 — PC 는 대상마다 창 하나, 종류는 ▾ 에서 고른다.</summary>
    private static async Task DirectOpenAsync(CheckContext c, object? home)
    {
        if (c.Desktop && !PlatformInfo.IsTouch)
        {
            ConsoleWindows.IsEnabled = true;
            await OpenAsync(c, 100, "options");
            OpenTab(c, "GuestTab_Console");
            c.WaitFor(() => ConsoleWindows.All.Count > 0);
            OpenTab(c, "GuestTab_Console");
            c.Pump(500);
            c.Shot("nav-console-opened");
            c.Check("콘솔 메뉴", "두 번 눌러도 창 하나, 보던 탭은 그대로", $"창 {ConsoleWindows.All.Count} · {Place(c)}",
                ConsoleWindows.All.Count == 1 && Place(c).EndsWith(" options", StringComparison.Ordinal));

            ConsoleWindows.CloseAll();
            OpenTab(c, "GuestTab_Summary");
            Press(c, Key.Down);
            var passing = $"{Place(c)} 창 {ConsoleWindows.All.Count}";
            Press(c, Key.Down);
            var next = Place(c);
            Press(c, Key.Up);
            Press(c, Key.Enter);
            c.WaitFor(() => ConsoleWindows.All.Count > 0);
            c.Check("방향키로 콘솔을 지나가기", "지나갈 때는 열지 않고 Enter 를 누르면 연다", $"{passing} → {next} → 창 {ConsoleWindows.All.Count}",
                passing.EndsWith(" summary 창 0", StringComparison.Ordinal) && next.EndsWith(" hardware", StringComparison.Ordinal) && ConsoleWindows.All.Count == 1);
            ConsoleWindows.CloseAll();
            await HomeAsync(c, home);

            c.Fake("vmid=102", "rdp");
            await OpenAsync(c, 102, "options");
            ClickAt(c, Visible<Button>(c).First(b => ToolTip.GetTip(b) as string == L.T("Shell_OpenAs")));
            c.WaitFor(() => HasMenu(c, "Console_KindRdp"));
            c.Pump(300);
            c.Shot("nav-console-kinds");
            ClickAt(c, MenuItemOf(c, "Console_KindVnc"));
            c.WaitFor(() => ConsoleWindows.All.Count > 0);
            c.Check("콘솔 종류", "메뉴의 ▾ 에서 고른 방식으로 연다", string.Join(" / ", ConsoleWindows.All.Select(w => w.Target.Target)),
                ConsoleWindows.All is [{ Target.Target: "Vnc/102" }]);
            ConsoleWindows.CloseAll();
            await HomeAsync(c, home);

            await OpenNodeAsync(c, "pve1", "GuestTab_Summary");
            OpenTab(c, "NodeTab_Shell");
            c.WaitFor(() => ConsoleWindows.All.Count > 0);
            c.Pump(300);
            c.Check("셸 메뉴", "바로 열리고 보던 탭은 그대로", $"{string.Join(" / ", ConsoleWindows.All.Select(w => w.Target.Target))} · {Place(c)}",
                ConsoleWindows.All is [{ Target.Target: "node/pve1//" }] && Place(c).EndsWith(" summary", StringComparison.Ordinal));
            ConsoleWindows.CloseAll();
            ConsoleWindows.IsEnabled = false;
        }
        else
        {
            await OpenNodeAsync(c, "pve1", "NodeTab_Shell");
            c.WaitFor(() => c.Nav.CurrentPage is TerminalPage);
            c.Pump(500);
            c.Shot("nav-shell-page");
            c.Check("셸 메뉴", "누르면 바로 터미널", $"{c.Nav.CurrentPage?.GetType().Name}", c.Nav.CurrentPage is TerminalPage);
        }

        await HomeAsync(c, home);
    }

    /// <summary>보이는 탭 목록마다 고른 것을 Ctrl 과 함께 눌러 본다 — 풀리면 보일 내용이 없다.</summary>
    private static void CheckTabsStay(CheckContext c, string where)
    {
        var lists = Visible<TabList>(c).ToList();
        foreach (var list in lists) ClickAt(c, list.ContainerFromIndex(list.SelectedIndex)!, RawInputModifiers.Control);
        c.Check($"{where} — 고른 탭을 Ctrl 과 함께 누르기", "그대로 골라져 있음", $"탭 목록 {lists.Count}개 · [{string.Join(", ", lists.Select(list => list.SelectedIndex))}]",
            lists.Count > 0 && lists.TrueForAll(list => list.SelectedIndex >= 0));
    }

    /// <summary>앱 설정의 콘솔 탭 — 그 자리에서 고치고 [저장] 하나로 일반 설정과 함께 저장한다.</summary>
    private static async Task SettingsAsync(CheckContext c, object? home)
    {
        var (apps, consoles) = (new AppSettingsStore(), new ConsoleSettingsStore());
        var (app, console) = (await Loaded(c, apps.LoadAsync()), await Loaded(c, consoles.LoadAsync()));
        try
        {
            await c.Wait(AppServices.Navigator.PushViewAsync(L.T("MainWindow_04"), new AppSettingsPage(app)));
            c.Pump(300);
            var interval = Visible<TextBox>(c).First();
            Type(c, interval, "42");
            ClickAt(c, Visible<ListBoxItem>(c).First(i => i.Content as string == L.T("MainWindow_09")));
            c.WaitFor(() => HasTextExact(c, L.T("ConsoleSettingsWindow_03")));
            c.Pump(300);
            c.Shot("nav-settings-console");
            CheckTabsStay(c, "설정");
            var saves = Visible<Button>(c).Count(b => LabelOf(b) == L.T("AppSettingsWindow_12"));
            ClickAt(c, Visible<CheckBox>(c).First());
            Click(c, "AppSettingsWindow_12");
            c.WaitFor(() => c.Nav.CurrentPage == home);
            var (nowApp, nowConsole) = (await Loaded(c, apps.LoadAsync()), await Loaded(c, consoles.LoadAsync()));
            c.Check("설정의 콘솔 탭", "[저장] 하나로 일반과 콘솔을 함께 저장", $"단추 {saves}개 · {nowApp.RefreshIntervalSeconds}초 · 확장 키 {nowConsole.UseQemuExtendedKeys}",
                saves == 1 && nowApp.RefreshIntervalSeconds == 42 && nowConsole.UseQemuExtendedKeys != console.UseQemuExtendedKeys);
        }
        finally
        {
            await c.Wait(apps.SaveAsync(app));
            await c.Wait(consoles.SaveAsync(console));
            await HomeAsync(c, home);
        }
    }

    /// <summary>새 게스트는 보던 노드에 — 고른 게스트의 노드나 고른 노드. 꺼진 노드면 여유 메모리가 큰 노드.</summary>
    private static async Task CreateHereAsync(CheckContext c, MainViewModel main, object? home)
    {
        var chosen = new List<string>();
        foreach (var vmid in new[] { 100, 200 })
        {
            main.SelectedGuest = main.Guests.First(g => g.VmId == vmid);
            c.Pump(600);
            ClickAt(c, Find<Button>(c, "CreateButton"));
            c.Pump(300);
            ClickAt(c, MenuItemOf(c, "Wz_CreateVm"));
            chosen.Add(await NodeOfWizardAsync(c, home));
        }

        main.SelectedGuest = null;
        main.NavIndex = 1;
        FakeNode(c, "node=pve1&status=offline");
        main.SelectedNode = main.Nodes.First(n => n.Node == "pve1");
        await c.Wait(main.RunCreateAsync(FeatureRegistry.ClusterFeatures.First(f => f.Id == "create-ct")));
        chosen.Add(await NodeOfWizardAsync(c, home));
        FakeNode(c, "node=pve1&status=online");
        main.NavIndex = 0;
        c.Check("새 게스트의 노드", "고른 게스트의 노드, 꺼진 노드면 여유 메모리가 큰 노드", string.Join(" · ", chosen), chosen is ["pve1", "pve2", "pve2"]);
    }

    /// <summary>휴대폰은 노드 상세에서.</summary>
    private static async Task PhoneCreateAsync(CheckContext c, object? home)
    {
        await c.Wait(AppServices.Navigator.PushAsync(new NodeDetailViewModel(c.Session, c.Cluster.Nodes.First(n => n.Node == "pve1"), [])));
        c.Pump(800);
        c.Shot("nav-node-create");
        ClickAt(c, Visible<Button>(c).First(b => LabelOf(b) == L.T("Wz_CreateVm")));
        var node = await NodeOfWizardAsync(c, home);
        c.Check("노드 상세에서 VM 만들기", "그 노드", node, node == "pve1");
    }

    private static async Task<string> NodeOfWizardAsync(CheckContext c, object? home)
    {
        c.WaitFor(() => Visible<ComboBox>(c).Any());
        var node = (Combo(c, "Wz_Node").SelectedItem as ComboBoxItem)?.Tag as string ?? "없음";
        await HomeAsync(c, home);
        return node;
    }

    /// <summary>태그의 색·순서·모양은 데이터센터 설정을 따르고, 설정을 저장하면 바로 바뀐다.</summary>
    private static async Task TagsAsync(CheckContext c, object? home)
    {
        c.Fake("vmid=102&tags=web;dev;prod", "main2"); // dev 는 밝은 노랑
        Reload(c);
        c.WaitFor(() => ListedTags(c, 102) is not null);
        c.Pump(300);
        c.Shot("nav-tags");
        var dev = RowTags(c, 102)!.GetVisualDescendants().OfType<TextBlock>().First(t => t.Text == "dev");
        c.Check("태그", "정하지 않았으면 이름순, 밝은 색에는 검은 글자", $"{ListedTags(c, 102)} · dev {dev.Foreground}",
            ListedTags(c, 102) == "dev,prod,web" && dev.Foreground?.ToString() is "#ff000000" or "Black");

        await SetTagStyleAsync(c, "DcOpt_ShapeCircle", "DcOpt_OrderConfig", home);
        c.Shot("nav-tags-circle");
        var dots = RowTags(c, 102);
        c.Check("태그 모양 — 원", "목록은 색 점과 도움 글, 정한 순서대로", $"{ListedTags(c, 102)} · {ToolTip.GetTip(dots!.Child!)}",
            ListedTags(c, 102) == "점 3개" && ToolTip.GetTip(dots.Child!) as string == "web, dev, prod");
        var detail = await DetailTagsAsync(c, 102, home);
        c.Check("상세의 태그", "모양과 관계없이 이름까지", detail, detail == "web,dev,prod");

        await SetTagStyleAsync(c, "DcOpt_ShapeDense", "DcOpt_OrderConfig", home);
        c.Shot("nav-tags-dense");
        c.Check("태그 모양 — 막대", "가는 색 막대", $"{ListedTags(c, 102)}", ListedTags(c, 102) == "막대 3개");

        await SetTagStyleAsync(c, "DcOpt_ShapeNone", "DcOpt_OrderConfig", home);
        var listed = ListedTags(c, 102);
        detail = await DetailTagsAsync(c, 102, home);
        c.Check("태그 모양 — 숨김", "목록에서는 빠지고 상세에는 남는다", $"{listed ?? "없음"} · {detail}", listed is null && detail == "web,dev,prod");
        await SetTagStyleAsync(c, "DcOptions_Default", "DcOptions_Default", home);

        await OpenDatacenterAsync(c, "DcTab_Search");
        c.WaitFor(() => HasTextExact(c, "web-01"));
        c.Pump(500);
        c.Shot("nav-tags-search");
        if (c.Desktop)
        {
            var found = Visible<TagList>(c).Select(TagText).Where(t => t is not null).ToList();
            c.Check("데이터센터 검색의 태그", "같은 색 태그로", string.Join(" / ", found), found.Contains("dev,prod,web"));
        }

        c.Fake("vmid=102&tags=", "main2");
        await HomeAsync(c, home);
    }

    /// <summary>데이터센터 옵션에서 태그 모양을 고쳐 저장한다.</summary>
    private static async Task SetTagStyleAsync(CheckContext c, string shapeKey, string orderKey, object? home)
    {
        await OpenDatacenterAsync(c, "GuestTab_Options");
        c.WaitFor(() => HasTextExact(c, L.T("DcOptions_Keyboard")));
        Visible<TextBox>(c).First().Text = L.T("DcOptions_TagStyle"); // 뒤쪽 줄은 화면 밖이라 만들어지지 않았다
        c.WaitFor(() => !HasTextExact(c, L.T("DcOptions_Keyboard")) && HasTextExact(c, L.T("DcOptions_TagStyle")));
        SelectRow(c, L.T("DcOptions_TagStyle")); // 휴대폰은 누르면 바로 열린다
        if (c.Desktop) Click(c, "Action_Edit");
        c.WaitFor(() => HasTextExact(c, L.T("DcOpt_TagShape")));
        Combo(c, "DcOpt_TagShape").SelectedItem = L.T(shapeKey);
        Combo(c, "DcOpt_TagOrdering").SelectedItem = L.T(orderKey);
        Click(c, "Common_Ok");
        Confirm(c);
        c.WaitFor(() => !AppServices.Dialogs.IsSheetOpen);
        await HomeAsync(c, home);
        c.Pump(300);
    }

    private static async Task<string> DetailTagsAsync(CheckContext c, int vmid, object? home)
    {
        if (c.Main is not null) c.Main.SelectedGuest = c.Main.Guests.First(g => g.VmId == vmid);
        else await c.Wait(AppServices.Navigator.PushAsync(new GuestDetailViewModel(c.Session, Guest(c, vmid))));
        c.Pump(800);
        c.Shot("nav-tags-detail");
        var text = Visible<TagList>(c).Where(t => t is { IsCompact: false, IsVisible: true }).Select(TagText).FirstOrDefault() ?? "없음";
        if (c.Main is not null) c.Main.SelectedGuest = null;
        await HomeAsync(c, home);
        return text;
    }

    private static TagList? RowTags(CheckContext c, int vmid) => Visible<TagList>(c)
        .FirstOrDefault(t => t is { IsCompact: true, IsVisible: true, DataContext: PveResource guest } && guest.VmId == vmid);

    private static string? ListedTags(CheckContext c, int vmid) => RowTags(c, vmid) is { } tags ? TagText(tags) : null;

    private static string? TagText(TagList tags) => tags.Child is not Panel panel ? null
        : panel.Children.OfType<Ellipse>().Count() is > 0 and var dots ? $"점 {dots}개"
        : panel.Children.OfType<Rectangle>().Count() is > 0 and var bars ? $"막대 {bars}개"
        : string.Join(',', panel.GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text));

    /// <summary>노드에서 차지하는 몫 — 넓은 표는 열로, 좁으면 CPU·메모리 칸의 도움 글로.</summary>
    private static async Task NodeShareAsync(CheckContext c, MainViewModel main, object? home)
    {
        c.Fake("vmid=101&status=running", "guest");
        c.Fake("vmid=101&cpu=0.47", "main2");
        Reload(c);
        c.WaitFor(() => main.Guests.First(g => g.VmId == 101).NodeCpuPercent > 0);
        c.Pump(300);
        var grid = Find<DataGrid>(c, "GuestGrid");
        var db = Visible<DataGridRow>(c).First(r => (r.DataContext as PveResource)?.VmId == 101);
        var tips = string.Join(" · ", db.GetVisualDescendants().OfType<UsageMeter>().Select(m => ToolTip.GetTip(m) as string).Where(t => t is not null));
        c.Check("노드에서 차지하는 몫", "8코어의 47%는 16코어 노드의 24%, 메모리는 호스트가 내준 양으로", $"{tips} · 열 {NodeColumns()}",
            tips == $"{L.T("Shell_OfNode", "24%")} · {L.T("Shell_OfNode", "20%")}" && NodeColumns() == 0);

        c.Window.Width = 1760;
        c.Pump(500);
        var header = grid.GetVisualDescendants().OfType<DataGridColumnHeader>().First(h => h.IsEffectivelyVisible && LabelOf(h).Contains(L.T("Shell_NodeCpu")));
        ClickAt(c, header);
        ClickAt(c, header);
        c.Pump(300);
        c.Shot("nav-node-share");
        var order = string.Join(',', grid.CollectionView.Cast<PveResource>().Take(3).Select(g => g.VmId));
        c.Check("넓은 표", "노드 CPU 열로 정렬하면 많이 쓰는 게스트부터", $"열 {NodeColumns()} · {order}", NodeColumns() == 2 && order == "101,100,200");
        c.Window.Width = 1280;
        ClickAt(c, grid.GetVisualDescendants().OfType<DataGridColumnHeader>().First(h => h.IsEffectivelyVisible && LabelOf(h) == "VMID"));
        c.Pump(300);

        await OpenDatacenterAsync(c, "DcTab_Search");
        c.WaitFor(() => HasTextExact(c, "db-01"));
        c.Window.Width = 1760;
        c.Pump(500);
        c.Shot("nav-node-share-search");
        c.Check("데이터센터 검색", "노드 CPU·노드 메모리 열", HasTextExact(c, "23.5 %") ? "23.5 % · 20.0 %" : "없음",
            HasTextExact(c, "23.5 %") && HasTextExact(c, "20.0 %"));
        c.Window.Width = 1280;
        await HomeAsync(c, home);

        int NodeColumns() => grid.Columns.Count(x => x is { IsVisible: true, SortMemberPath: "NodeCpuPercent" or "NodeMemPercent" });
    }

    /// <summary>휴대폰 — 노드에서 차지하는 몫으로 정렬하면 카드에도 그 값이 보인다.</summary>
    private static async Task PhoneNodeShareAsync(CheckContext c, object? home)
    {
        c.Cluster.Options = c.Cluster.Options with { Sort = GuestSort.NodeCpu };
        c.Pump(500);
        c.Shot("nav-node-share");
        var order = string.Join(',', c.Cluster.Guests.Take(3).Select(g => g.VmId));
        c.Check("노드 CPU 순", "많이 쓰는 게스트부터, 카드에 그 값", $"{order} · {HasTextExact(c, L.T("Shell_OfNode", "24%"))}",
            order == "101,100,200" && HasTextExact(c, L.T("Shell_OfNode", "24%")));
        c.Cluster.Options = new GuestListOptions();
        c.Pump(300);
        c.Check("번호 순으로 되돌리기", "카드에는 다시 게스트 기준만", $"{HasTextExact(c, L.T("Shell_OfNode", "24%"))}", !HasTextExact(c, L.T("Shell_OfNode", "24%")));

        await c.Wait(AppServices.Navigator.PushAsync(new GuestDetailViewModel(c.Session, Guest(c, 101))));
        c.Pump(800);
        c.Shot("nav-node-share-detail");
        c.Check("상세", "CPU·메모리 옆에 노드에서 차지하는 몫", $"{HasTextExact(c, L.T("Shell_OfNode", "24%"))}",
            HasTextExact(c, L.T("Shell_OfNode", "24%")) && HasTextExact(c, L.T("Shell_OfNode", "20%")));
        await HomeAsync(c, home);
    }

    /// <summary>휴대폰 목록의 묶기와 풀 필터 — 정렬·필터 시트에서 고른다.</summary>
    private static void PhoneGroups(CheckContext c)
    {
        c.Fake("pools=1", "main2");
        Reload(c);
        c.WaitFor(() => Guest(c, 100).Pool == "prod");
        Pick("Shell_GroupBy", L.T("Phone_Node"), "nav-group-sheet");
        c.Shot("nav-group-node");
        var template = $"{L.T("MainWindow_43")} 1";
        c.Check("노드로 묶기", "제목 둘과 그 아래 게스트", Rows(),
            Rows() == $"[pve1 {Running(2, 2)} · {template}],100,101,9000,[pve2 {Running(1, 2)}],102,200");

        Button Title() => Visible<Button>(c).First(b => b.DataContext is GuestGroup { Title: "pve1" });
        Hold(c, Title());
        c.Check("묶음 제목을 길게 누르기", "메뉴 없이 접힌다", $"시트 {AppServices.Dialogs.IsSheetOpen} · {Rows()}", !AppServices.Dialogs.IsSheetOpen && !Rows().Contains("100"));
        ClickAt(c, Title());
        ClickAt(c, Title());
        Reload(c);
        c.Shot("nav-group-collapsed");
        c.Check("묶음 접기", "새로 읽어도 접힌 채로", Rows(), Rows() == $"[pve1 {Running(2, 2)} · {template}],[pve2 {Running(1, 2)}],102,200");
        c.Cluster.SearchText = "db-01";
        c.Pump(300);
        c.Check("찾는 동안", "접은 묶음도 펴서 보인다", Rows(), Rows() == $"[pve1 {Running(1, 1)}],101");
        c.Cluster.SearchText = "";

        Pick("Shell_GroupBy", L.T("Table_Pool"));
        Pick("Table_Pool", "prod");
        c.Shot("nav-pool-filter");
        c.Check("풀로 묶고 거르기", "prod 의 게스트만, 목록 위에 칩", $"{Rows()} · {string.Join(',', c.Cluster.FilterChips.Select(chip => chip.Text))}",
            Rows() == $"[prod {Running(2, 2)}],100,200" && c.Cluster.FilterChips is [{ } chip] && chip.Text == $"{L.T("Table_Pool")} prod");
        c.Cluster.Options = new GuestListOptions();
        c.Pump(300);
        c.Check("풀이 없는 게스트", "맨 아래", Rows(), Rows().EndsWith($"[{L.T("Shell_NoPool")} {Running(1, 1)} · {template}],101,9000"));
        c.Check("묶기를 기억", "서버마다 저장", $"{GuestListStore.Load(c.Session.Profile.Id).Grouping}", GuestListStore.Load(c.Session.Profile.Id).Grouping == GuestGrouping.Pool);

        Pick("Shell_GroupBy", L.T("Shell_GroupNone"));
        c.Fake("pools=0", "main2");
        Reload(c);
        c.Check("묶지 않음", "제목 없이 번호 순", Rows(), Rows() == "100,101,102,200,9000");

        string Running(int running, int total) => L.T("Shell_GroupRunning", running, total);
        string Rows() => string.Join(',', c.Cluster.GuestRows.Select(row => row is GuestGroup group ? $"[{group.Title} {group.Summary}]" : $"{((PveResource)row).VmId}"));
        void Pick(string section, string choice, string? shot = null)
        {
            c.Cluster.ShowFilterCommand.Execute(null);
            c.Pump(400);
            ClickAt(c, Visible<RadioButton>(c).First(r => r.GroupName == section && Equals(r.Content, choice)));
            if (shot is not null) c.Shot(shot);
            AppServices.Dialogs.HandleBack();
            c.Pump(300);
        }
    }

    /// <summary>게스트 목록을 노드·풀로 묶기 — 접힘과 고른 줄은 새로 읽어도 그대로다.</summary>
    private static void Groups(CheckContext c, MainViewModel main)
    {
        c.Fake("pools=1", "main2");
        c.Fake("vmid=101&status=running", "guest");
        c.Fake("vmid=102&status=stopped", "guest");
        Reload(c);
        c.WaitFor(() => Listed(100).Pool == "prod" && !Listed(102).IsRunning);
        var grid = Find<DataGrid>(c, "GuestGrid");
        var picker = Find<ComboBox>(c, "GroupPicker");

        picker.SelectedIndex = 1;
        c.Pump(400);
        c.Shot("nav-group-node");
        c.Check("노드로 묶기", "제목 둘에 실행 수, 줄은 묶음 안에", $"{Titles()} | {Rows()}",
            Titles() == $"pve1 {Running(2, 2)} · {L.T("MainWindow_43")} 1 / pve2 {Running(1, 2)}" && Rows() == "100,101,9000,102,200");

        ClickRowOf(102);
        ClickHeader("pve1");
        c.Pump(400);
        c.Shot("nav-group-collapsed");
        c.Check("묶음 접기", "제목은 남고, 고른 줄과 상세는 그대로", $"{Rows()} · 고른 {main.SelectedGuest?.VmId} · 표 {(grid.SelectedItem as PveResource)?.VmId}",
            Rows() == "102,200" && Titles().StartsWith("pve1") && main.SelectedGuest?.VmId == 102 && grid.SelectedItem is PveResource { VmId: 102 });

        c.Fake("vmid=101&status=stopped", "guest");
        c.Fake("vmid=200&node=pve1", "main2");
        Reload(c);
        c.WaitFor(() => Listed(200).Node == "pve1");
        c.Pump(300);
        c.Check("새로 읽은 뒤", "접힘은 그대로, 수와 옮겨 간 게스트는 새 값", $"{Titles()} | {Rows()} · 고른 {main.SelectedGuest?.VmId}",
            Titles() == $"pve1 {Running(2, 3)} · {L.T("MainWindow_43")} 1 / pve2 {Running(0, 1)}" && Rows() == "102" && main.SelectedGuest?.VmId == 102);

        main.GuestQuery = "web-01";
        c.Pump(300);
        c.Check("찾는 동안", "접은 묶음도 펴서 보인다", $"{Titles()} | {Rows()}", Titles() == $"pve1 {Running(1, 1)}" && Rows() == "100");
        main.GuestQuery = "";
        c.Pump(300);
        c.Check("찾기를 비우면", "다시 접힌다", Rows(), Rows() == "102");

        ClickHeader("pve1");
        c.Pump(400);
        c.Shot("nav-group-expanded");
        c.Check("묶음 펴기", "모두 다시 보인다", $"{Titles()} | {string.Join(',', main.VisibleGuests.Select(g => g.VmId))}",
            main.VisibleGuests.Count == 5);
        ClickRowOf(9000);
        Press(c, Key.Down);
        var below = main.SelectedGuest?.VmId;
        Press(c, Key.Up);
        c.Check("방향키", "제목 줄을 건너뛰어 다음 묶음의 게스트로", $"{Rows()} · {below} → {main.SelectedGuest?.VmId}", below == 102 && main.SelectedGuest?.VmId == 9000);
        c.Fake("vmid=200&node=pve2", "main2");

        c.Window.Width = 1560;
        picker.SelectedIndex = 2;
        main.SelectedGuest = null; // 줄이 모두 보이게
        Reload(c);
        c.Pump(400);
        c.Shot("nav-group-pool");
        c.Check("풀로 묶기", "풀이 없는 게스트는 맨 아래, 넓으면 풀 열도", $"{Titles()} | {Rows()}",
            Titles().StartsWith("dev ") && Titles().Contains($" / {L.T("Shell_NoPool")} ") && Rows() == "102,100,200,101,9000"
            && grid.Columns.First(x => x.SortMemberPath == "Pool").IsVisible);
        var cut = grid.GetVisualDescendants().OfType<CellPanel>().Where(p => p.IsEffectivelyVisible).SelectMany(p => p.Children.OfType<TextBlock>())
            .Where(t => t.Bounds.Width < t.DesiredSize.Deflate(t.Margin).Width).Select(t => t.Text).ToList();
        c.Check("줄이 다른 게스트로 바뀐 뒤", "이름과 상태 글이 앞 줄의 폭으로 잘리지 않는다", string.Join(',', cut), cut.Count == 0);
        c.Check("묶기를 기억", "서버마다 저장", $"{GuestListStore.Load(c.Session.Profile.Id).Grouping}", GuestListStore.Load(c.Session.Profile.Id).Grouping == GuestGrouping.Pool);

        GroupsInLongList(c, main, grid);
        picker.SelectedIndex = 0;
        c.Fake("pools=0", "main2");
        ClickRowOf(100);
        ClickAt(c, Visible<TagList>(c).First(t => t.Command is not null).GetVisualDescendants().OfType<Border>().First(b => LabelOf(b) == "prod"));
        c.Check("상세의 태그 누르기", "그 태그로 찾는다 — 보던 상세는 그대로", $"{main.GuestQuery} · 고른 {main.SelectedGuest?.VmId}",
            main.GuestQuery == "tag:prod" && main.SelectedGuest?.VmId == 100 && main.VisibleGuests.Count > 0 && main.VisibleGuests.All(g => g.Tags.Contains("prod")));
        main.GuestQuery = "";
        c.Fake("vmid=101&status=running", "guest");
        Reload(c);
        c.Pump(400);
        c.Window.Width = 1280;
        c.Pump(300);
        c.Check("묶지 않음", "제목이 없고 번호 순, 풀을 쓰지 않으면 풀 열도 없다", $"{Titles()} | {Rows()}",
            Titles() == "" && Rows() == "100,101,102,200,9000" && !grid.Columns.First(x => x.SortMemberPath == "Pool").IsVisible);
        main.SelectedGuest = null;

        PveResource Listed(int vmid) => main.Guests.First(g => g.VmId == vmid);
        string Running(int running, int total) => L.T("Shell_GroupRunning", running, total);
        IEnumerable<DataGridRowGroupHeader> Headers() => Visible<DataGridRowGroupHeader>(c).OrderBy(h => h.Bounds.Y);
        void ClickHeader(string title)
        {
            c.Window.MouseWheel(grid.TranslatePoint(new Point(60, 60), c.Window)!.Value, new Vector(0, 20)); // 목록이 낮으면 제목이 위로 밀려나 있다
            c.Pump(200);
            ClickAt(c, Headers().First(h => LabelOf(h).StartsWith(title)));
        }

        string Titles() => string.Join(" / ", Headers().Select(LabelOf));
        string Rows() => string.Join(',', Visible<DataGridRow>(c).OrderBy(r => r.Bounds.Y).Select(r => ((PveResource)r.DataContext!).VmId));
        void ClickRowOf(int vmid)
        {
            grid.ScrollIntoView(Listed(vmid), null); // 상세가 열려 있으면 화면 밖일 수 있다
            c.Pump(200);
            ClickAt(c, Visible<DataGridRow>(c).First(r => ((PveResource)r.DataContext!).VmId == vmid));
        }
    }

    /// <summary>끌어서 바꾼 열 너비 — 새로 고침과 창 크기 변경 뒤에도 그대로이고, 가로 스크롤이 생기지 않는다.</summary>
    private static async Task ColumnWidthsAsync(CheckContext c, object? home)
    {
        var grid = Find<DataGrid>(c, "GuestGrid");
        c.Window.Width = 1280 * TextScale.Current; // 표가 꽉 차 있으면 열을 넓힐 수 없다
        c.Pump(400); // 앞 검사에서 닫은 상세가 자리를 비운 뒤에 끈다
        var first = Actual();
        foreach (var width in new[] { 900, 1600, 1280 })
        {
            c.Window.Width = width * TextScale.Current;
            c.Pump(400);
        }

        var resized = Actual();
        foreach (var key in new[] { PhysicalKey.Equal, PhysicalKey.Equal, PhysicalKey.Digit0 })
        {
            c.Window.KeyPressQwerty(key, RawInputModifiers.Control);
            c.Window.KeyReleaseQwerty(key, RawInputModifiers.Control);
            c.Pump(500);
        }

        c.Check("창·글자 크기를 바꿨다 되돌리면", "열 너비도 처음대로", string.Join(" → ", new[] { first, resized, Actual() }.Select(x => string.Join(',', x))),
            resized.SequenceEqual(first) && Actual().SequenceEqual(first));

        var before = Widths("Status", "Name");
        Drag("MainWindow_42", 40); // 상태 — 정해진 폭
        Drag("MainWindow_40", -40); // 이름 — 나머지를 나누는 폭
        c.Shot("nav-column-widths");
        var dragged = Widths("Status", "Name");
        Reload(c);
        var reloaded = Widths("Status", "Name");
        foreach (var width in new[] { 940, 1700, 1280 })
        {
            c.Window.Width = width * TextScale.Current;
            c.Pump(400);
            c.Check($"열 너비를 바꾼 뒤 창 너비 {width}", "바꾼 상태 열은 그대로, 가로 스크롤 없음", $"{Widths("Status")[0]} · 가로 스크롤 {HasScrollBar()}",
                Widths("Status")[0] == dragged[0] && !HasScrollBar());
        }

        var kept = Widths("Status", "Name");
        c.Check("열 너비 끌기", "새로 고치거나 창 크기를 되돌려도 그대로", string.Join(" → ", new[] { before, dragged, reloaded, kept }.Select(x => string.Join(',', x))),
            dragged[0] == before[0] + 40 && dragged[1] <= before[1] - 40 && reloaded.SequenceEqual(dragged) && kept.SequenceEqual(dragged));
        c.Window.Width = 1280;

        // 하드웨어 전체 목록 — 끌어서 바꾼 이름 열은 지키고, 값이 남은 폭을 채운다
        await OpenAsync(c, 100, "hardware");
        Click(c, "GuestHardware_All");
        c.WaitFor(() => Visible<DataGrid>(c).FirstOrDefault()?.Columns.Count == 2);
        c.Pump(600);
        grid = Visible<DataGrid>(c).First();
        c.Shot("nav-hardware-table");
        var whole = Actual().Sum();
        Drag("MainWindow_40", 60);
        var hardware = Actual();
        c.Window.Width = 1000;
        c.Pump(400);
        var narrow = Actual();
        c.Window.Width = 1280;
        c.Pump(400);
        Press(c, Key.F5);
        c.Pump(800);
        c.Shot("nav-hardware-widths");
        c.Check("하드웨어 표의 열 너비 끌기", "창 크기·새로 고침 뒤에도 그대로", $"{string.Join(',', hardware)} → {string.Join(',', narrow)} → {string.Join(',', Actual())}",
            hardware[0] == 280 && Math.Abs(hardware.Sum() - whole) <= 1 && narrow[0] == 280 && Actual().SequenceEqual(hardware) && !HasScrollBar());
        await HomeAsync(c, home);

        double[] Actual() => grid.Columns.Select(x => Math.Round(x.ActualWidth)).ToArray();
        double[] Widths(params string[] paths) => paths.Select(path => Math.Round(grid.Columns.First(x => x.SortMemberPath == path).ActualWidth)).ToArray();
        bool HasScrollBar() => grid.GetVisualDescendants().OfType<ScrollBar>().Any(bar => bar is { Orientation: Orientation.Horizontal, IsVisible: true });
        void Drag(string headerKey, double by)
        {
            var header = Visible<DataGridColumnHeader>(c).First(h => Equals(h.Content, L.T(headerKey)));
            var edge = header.TranslatePoint(new Point(header.Bounds.Width - 2, header.Bounds.Height / 2), c.Window)!.Value;
            c.Window.MouseMove(edge);
            c.Window.MouseDown(edge, MouseButton.Left);
            for (var i = 1; i <= 5; i++)
            {
                c.Window.MouseMove(edge + new Vector(by * i / 5, 0));
                c.Pump(50);
            }

            c.Window.MouseUp(edge + new Vector(by, 0), MouseButton.Left);
            c.Pump(200);
        }
    }

    /// <summary>보던 탭·고른 게스트·관리 창의 메뉴를 서버마다 기억한다.</summary>
    private static async Task RemembersAsync(CheckContext c, MainViewModel main, object? home)
    {
        var server = c.Session.Profile.Id;
        var file = JsonSettingsStore<object>.InAppData("guest-list.json");
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(file)!);
        File.WriteAllText(file, $"{{\"{server}\":{{\"Favorites\":[101]}}}}");
        var old = GuestListStore.Load(server);
        c.Check("새 항목이 없는 예전 파일", "있던 것은 읽고 나머지는 처음 값", $"즐겨찾기 {string.Join(',', old.Favorites ?? [])} · 접은 묶음 {old.Collapsed?.Count} · 메뉴 {old.Tabs?.Count}",
            old is { Favorites: [101], Collapsed.Count: 0, Tabs.Count: 0 });

        await OpenGuestWindowAsync(100);
        OpenTab(c, "GuestTab_Hardware");
        await HomeAsync(c, home);
        await OpenGuestWindowAsync(102);
        c.Shot("nav-remembered-tab");
        c.Check("다른 VM 의 관리 창", "보던 메뉴(하드웨어)에서 시작", $"{TabOf()}", TabOf() == "hardware");
        await HomeAsync(c, home);
        var container = GuestListStore.Load(server).Tabs.GetValueOrDefault("lxc") ?? "summary";
        await OpenGuestWindowAsync(200);
        c.Check("CT 의 관리 창", "VM 과 따로 기억", $"{container} → {TabOf()}", TabOf() == container && container != "hardware");
        await HomeAsync(c, home);
        GuestListStore.Update(server, memory => memory with { Tabs = new Dictionary<string, string> { ["qemu"] = "no-such-tab" } });
        await OpenGuestWindowAsync(100);
        c.Check("없는 메뉴가 저장돼 있으면", "첫 메뉴", $"{TabOf()}", TabOf() == "summary");
        await HomeAsync(c, home);

        GuestListStore.Update(server, memory => memory with { Tabs = new Dictionary<string, string> { ["node"] = "syslog" } });
        await OpenWindowAsync(NodeNavigator.Create(c.Session, "pve1"));
        c.WaitFor(() => Visible<LogView>(c).FirstOrDefault()?.Text.Length > 0);
        c.Pump(500);
        c.Shot("nav-remembered-log");
        c.Check("시스템 로그에서 열리는 노드 창", "맨 아래(최신)부터 보인다", $"{TabOf()} · 따라가기 {Visible<LogView>(c).First().IsFollowingTail}",
            TabOf() == "syslog" && Visible<LogView>(c).First().IsFollowingTail);
        c.Window.Height = 600;
        c.Pump(500);
        c.Check("창을 줄여도", "계속 맨 아래", $"따라가기 {Visible<LogView>(c).First().IsFollowingTail}", Visible<LogView>(c).First().IsFollowingTail);
        c.Window.Height = 820;
        c.Pump(300);
        await HomeAsync(c, home);

        main.SelectedGuest = main.Guests.First(g => g.VmId == 102);
        main.NavIndex = 2;
        c.Pump(100); // 고른 것은 화면을 그린 뒤에 적는다
        GuestListStore.Update(server, memory => memory with { Guest = 999 });
        var other = new MainViewModel(c.Session);
        await c.Wait(other.RefreshDataAsync());
        c.Check("고른 게스트가 없어졌으면", "보던 탭으로, 고른 것은 없이", $"탭 {other.NavIndex} · 고른 {other.SelectedGuest?.VmId}", other is { NavIndex: 2, SelectedGuest: null });

        main.SelectedGuest = null;
        main.SelectedGuest = main.Guests.First(g => g.VmId == 102);
        main.NavIndex = 0;
        c.Pump(100);
        await c.Wait(AppServices.Navigator.PushAsync(new ClusterViewModel(c.Session)));
        var again = (MainViewModel)c.Nav.CurrentPage!.DataContext!;
        c.WaitFor(() => again.SelectedGuest is not null);
        c.Pump(800);
        c.Shot("nav-remembered");
        c.Check("앱을 다시 켠 것처럼", "고른 게스트와 그 상세", $"{again.SelectedGuest?.VmId} · 표 {(Visible<DataGrid>(c).First().SelectedItem as PveResource)?.VmId}",
            again is { SelectedGuest.VmId: 102, IsDetailOpen: true } && Visible<DataGrid>(c).First().SelectedItem is PveResource { VmId: 102 });

        var kept = GuestListStore.Load(server);
        GuestListStore.Remove(server);
        c.Check("서버를 지우면", "기억도 지운다", $"{kept.Guest} → {GuestListStore.Load(server).Guest}", kept.Guest == 102 && GuestListStore.Load(server).Guest is null);

        Task OpenGuestWindowAsync(int vmid) => OpenWindowAsync(GuestNavigator.Create(c.Session, main.Guests.First(g => g.VmId == vmid)));

        async Task OpenWindowAsync(Control window)
        {
            await c.Wait(AppServices.Navigator.PushViewAsync("", window));
            c.Pump(600);
        }

        string? TabOf() => (Visible<ListBox>(c).First(list => list.Classes.Contains("nav")).SelectedItem as ListBoxItem)?.Tag is NavTab tab ? tab.Id : null;
    }

    /// <summary>묶은 긴 목록 — 값이 바뀌어 다시 정렬해도 보던 자리와 고른 줄이 그대로다.</summary>
    private static void GroupsInLongList(CheckContext c, MainViewModel main, DataGrid grid)
    {
        c.Fake("extra_guests=60");
        main.GroupingIndex = 1;
        Reload(c);
        c.WaitFor(() => main.Guests.Count > 60);
        c.Pump(300);
        grid.ScrollIntoView(main.Guests.First(g => g.VmId == 5030), null);
        c.Pump(300);
        ClickAt(c, Visible<DataGridRow>(c).First(r => r.DataContext is PveResource { VmId: 5030 }));
        c.Pump(500);
        var top = Top();
        c.Fake("guest_cpu=5010:0.77");
        Reload(c);
        c.Pump(300);
        c.Check("묶은 긴 목록", "새로 읽어도 고른 줄과 맨 윗줄 그대로", $"{(grid.SelectedItem as PveResource)?.VmId} · {top} → {Top()}",
            grid.SelectedItem is PveResource { VmId: 5030 } && Top() == top);
        main.ShowTemplates = false;
        c.Fake("vmid=5003&node=pve2", "main2");
        Reload(c);
        c.Check("줄이 빠지고 옮겨 가도", "고른 줄은 그대로 보인다", $"{(grid.SelectedItem as PveResource)?.VmId} · {top} → {Top()}",
            grid.SelectedItem is PveResource { VmId: 5030 } && Visible<DataGridRow>(c).Any(r => r.DataContext is PveResource { VmId: 5030 }));
        main.ShowTemplates = true;

        foreach (var width in new[] { 1000, 820 })
        {
            c.Window.Width = width;
            c.Pump(400);
            c.Shot($"nav-group-{width}");
            var create = Find<Button>(c, "CreateButton");
            var right = create.TranslatePoint(new Point(create.Bounds.Width, 0), c.Window)!.Value.X;
            c.Check($"너비 {width}", "묶기는 남고 [새 게스트]가 잘리지 않음", $"오른쪽 끝 {right:F0} · 묶기 {Find<ComboBox>(c, "GroupPicker").IsVisible}", right <= width - 13);
        }

        c.Window.Width = 1280;
        main.SelectedGuest = null;
        c.Fake("bulk=0", "main2");
        Reload(c);
        c.WaitFor(() => main.Guests.Count < 10);

        int Top() => Visible<DataGridRow>(c).OrderBy(r => r.Bounds.Y).Where(r => r.Bounds.Y >= 0).Select(r => ((PveResource)r.DataContext!).VmId).First();
    }

    private static bool HasMenu(CheckContext c, string key) =>
        c.Window.GetVisualDescendants().OfType<MenuItem>().Any(m => m.IsEffectivelyVisible && m.Header as string == L.T(key));

    private static void OpenRowMenu(CheckContext c, int vmid)
    {
        c.Pump(600); // 앞 클릭과 묶이지 않게
        var row = Visible<DataGridRow>(c).First(r => r.DataContext is PveResource guest && guest.VmId == vmid);
        var at = row.TranslatePoint(new Point(300, row.Bounds.Height / 2), c.Window)!.Value;
        c.Window.MouseMove(at);
        c.Window.MouseDown(at, MouseButton.Right);
        c.Window.MouseUp(at, MouseButton.Right);
        c.Pump(400);
    }

    private static MenuItem MenuItemOf(CheckContext c, string key) => c.Window.GetVisualDescendants().OfType<MenuItem>()
        .First(m => m.IsEffectivelyVisible && m.Header as string == L.T(key));

    private static List<ComboBox> Combos(CheckContext c) => [.. Visible<ComboBox>(c)];

    private static FindList? Picker(CheckContext c) => c.Window.GetVisualDescendants().OfType<FindList>().FirstOrDefault(l => l.IsEffectivelyVisible);

    /// <summary>열린 관리 창의 대상과 탭.</summary>
    private static string Place(CheckContext c)
    {
        var tab = Visible<ListBox>(c).First(list => list.Classes.Contains("nav")).SelectedItem as ListBoxItem;
        return $"{c.Nav.CurrentPage?.Header} {(tab?.Tag as NavTab)?.Id}";
    }

    private static void Press(CheckContext c, Key key, KeyModifiers modifiers = KeyModifiers.None)
    {
        c.Window.KeyPress(key, (RawInputModifiers)modifiers, PhysicalKey.None, null);
        c.Window.KeyRelease(key, (RawInputModifiers)modifiers, PhysicalKey.None, null);
        c.Pump(500);
    }

    /// <summary>게스트가 다른 노드에 있는 것으로 — 목록까지 다시 읽는다.</summary>
    private static void Move(CheckContext c, int vmid, string node)
    {
        c.Fake($"vmid={vmid}&node={node}", "main2");
        Reload(c);
        var read = c.Cluster.RefreshAsync(false); // PC 의 검사는 이 목록에서 게스트를 연다
        c.WaitFor(() => read.IsCompleted);
    }

    private static void PressBack(CheckContext c)
    {
        c.Pump(500); // 화면이 넘어가는 동안에는 눌리지 않는다
        ClickAt(c, c.Window.GetVisualDescendants().OfType<Button>().First(b => b.Name == "PART_BackButton" && b.IsEffectivelyVisible));
    }

    /// <summary>앱으로 돌아온 것처럼 — 화면이 스스로 다시 읽는다(화면 없는 환경은 타이머가 돌지 않는다).</summary>
    private static void ComeBack(CheckContext c)
    {
        c.Pump(4200); // 막 읽은 게스트 상태는 다시 읽지 않는다
        var set = typeof(AppLifecycle).GetMethod("SetForeground", BindingFlags.NonPublic | BindingFlags.Static)!;
        set.Invoke(null, [false]);
        set.Invoke(null, [true]);
        c.Pump(1000);
    }

    /// <summary>지금부터 서버가 받은 요청 가운데 그 글이 든 경로.</summary>
    private static Func<List<string>> NewRequests(CheckContext c, params string[] parts)
    {
        var args = Environment.GetCommandLineArgs();
        var path = args[Array.IndexOf(args, "--serverlog") + 1];
        List<string> Read()
        {
            using var reader = new StreamReader(new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite));
            return [.. reader.ReadToEnd().Split('\n').Where(line => line.StartsWith("REQ", StringComparison.Ordinal) && parts.Any(line.Contains))
                .Select(line => line.Split(' ')[3].Replace("/api2/json", ""))];
        }

        var seen = Read().Count;
        return () => Read()[seen..];
    }

    /// <summary>보이는 작업 칩의 글 — "진행 중 2 · 실패 1".</summary>
    private static string ChipText(CheckContext c)
    {
        return string.Join(" · ", Visible<TaskChip>(c).First().GetVisualDescendants().OfType<TextBlock>().Where(t => t.IsEffectivelyVisible)
            .Select(t => t.Inlines is { Count: > 0 } runs ? string.Concat(runs.OfType<Run>().Select(r => r.Text)) : t.Text));
    }

    private static void DoubleClick(CheckContext c, Control target)
    {
        c.Pump(600); // 앞 클릭과 묶이지 않게
        var at = target.TranslatePoint(new Point(target.Bounds.Width / 2, target.Bounds.Height / 2), c.Window)!.Value;
        c.Window.MouseMove(at);
        for (var i = 0; i < 2; i++)
        {
            c.Window.MouseDown(at, MouseButton.Left);
            c.Window.MouseUp(at, MouseButton.Left);
        }

        c.Pump(400);
    }

    private static async Task<T> Loaded<T>(CheckContext c, Task<T> task)
    {
        await c.Wait(task);
        return task.Result;
    }

    /// <summary>PC 게스트 목록에서 그 줄의 상태 칸에 보이는 글.</summary>
    private static string StateOf(CheckContext c, int vmid)
    {
        var row = Visible<DataGridRow>(c).First(r => r.DataContext is PveResource guest && guest.VmId == vmid);
        var cell = row.GetVisualDescendants().OfType<Ellipse>().First(e => e.Classes.Contains("dot")).GetVisualParent()!;
        return string.Join(" ", cell.GetVisualChildren().OfType<TextBlock>().Select(t => t.Text).Where(t => !string.IsNullOrEmpty(t)));
    }

    /// <summary>한 줄에 이어 쓴 글(Run) 가운데 그 말이 있는지.</summary>
    private static bool HasRun(CheckContext c, string text)
    {
        return TextBlocks(c).Any(t => t.Inlines?.OfType<Run>().Any(r => r.Text == text) == true);
    }

    private static T Find<T>(CheckContext c, string name) where T : Control => Visible<T>(c).First(x => x.Name == name);

    /// <summary>바꾼 값을 화면에 옮긴다.</summary>
    private static void Reload(CheckContext c)
    {
        var read = c.Main?.RefreshDataAsync() ?? c.Cluster.RefreshAsync(false);
        c.WaitFor(() => read.IsCompleted, 15000);
        c.Pump(300);
    }

    private static string Usage(CheckContext c, string name)
    {
        return Visible<DataGridRow>(c).Select(r => r.DataContext).OfType<TableRow>().First(r => r["description"] == name)["diskusage"];
    }

    private static bool HasTextExact(CheckContext c, string text) => TextBlocks(c).Any(t => t.Text == text);
}
