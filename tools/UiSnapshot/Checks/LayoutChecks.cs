using System.Reflection;
using System.Runtime.CompilerServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Shapes;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.VisualTree;
using ProxmoxClient.Core.Models;
using ProxmoxClient.Core.Settings;
using ProxmoxClient.Presentation.Guest;
using ProxmoxClient.UI.Localization;
using ProxmoxClient.UI.Platform;
using ProxmoxClient.UI.Services;
using ProxmoxClient.UI.ViewModels;
using ProxmoxClient.UI.Views;
using ProxmoxClient.UI.Views.Login;
using ProxmoxClient.UI.Views.Main;
using ProxmoxClient.UI.Views.Shared;
using static UiSnapshot.Checks.Screen;

namespace UiSnapshot.Checks;

/// <summary>
///     접고 펴는 기기 — 창 크기를 바꾸면 휴대폰·태블릿 배치가 오가고, 연결과 보던 것은 그대로인지. 어느 배치로 시작하든 접은 화면에서 출발한다.
///     PC 는 창을 좁혀도 그대로다.
/// </summary>
public static class LayoutChecks
{
    private static readonly List<WeakReference> Seen = []; // 지나간 첫 화면·홈과 그 뷰모델
    private static string _log = string.Empty;

    public static async Task RunAsync(CheckContext c)
    {
        var args = Environment.GetCommandLineArgs();
        _log = args[Array.IndexOf(args, "--serverlog") + 1];
        if (PlatformInfo.FormFactor == FormFactor.Desktop)
        {
            KeepsOnPc(c);
            return;
        }

        c.Nav.PropertyChanged += (_, e) =>
        {
            if (e.Property == Page.CurrentPageProperty) Remember(c);
        };
        Fold(c);
        await Shapes(c);
        Sizes(c);
        await BigText(c);
        Keeps(c);
        Filters(c);
        Narrow(c);
        await NarrowWindows(c);
        await NarrowMenu(c);
        await Detail(c);
        Sheets(c);
        await Console(c);
        Refused(c);
        await Interrupted(c);
        Refreshes(c);
        await FirstPage(c);
        Collected(c);
    }

    // ---- 언제 바뀌나

    private static void KeepsOnPc(CheckContext c)
    {
        var home = c.Nav.CurrentPage;
        Resize(c, 412, 860);
        c.Pump(600);
        c.Check("PC 창 좁히기", "창을 휴대폰만큼 좁혀도 PC 배치 그대로", $"{PlatformInfo.FormFactor}, 같은 화면 {c.Nav.CurrentPage == home}",
            PlatformInfo.FormFactor == FormFactor.Desktop && c.Nav.CurrentPage == home);
    }

    /// <summary>어느 배치로 켰든 지금 배치의 모양 — 가로로 든 휴대폰은 본문을 720 까지만 펴고, 편 화면의 설정은 태블릿 여백을 쓴다.</summary>
    private static async Task Shapes(CheckContext c)
    {
        Resize(c, 860, 412);
        c.WaitFor(() => Rows().Any());
        c.Pump(700);
        c.Shot("shape-phone-landscape");
        var line = Rows().First().Bounds.Width;
        Unfold(c);
        await c.Wait(Tablet(c).OpenAppSettingsCommand.ExecuteAsync(null));
        c.Pump(600);
        c.Shot("shape-tablet-settings");
        var side = Visible<DialogFooter>(c).Single().Padding.Left;
        await BackAsync(c);
        Fold(c);
        c.Check("켤 때와 다른 배치", "휴대폰 가로의 줄은 720 까지, 태블릿 설정의 단추 줄은 태블릿 여백", $"줄 {line:F0} · 여백 {side}",
            line <= 720 && side == 20);

        IEnumerable<Button> Rows() => Visible<Button>(c).Where(b => b.DataContext is PveResource && b.Classes.Contains("row"));
    }

    /// <summary>경계·회전·키보드, 그리고 크기가 잇달아 바뀔 때.</summary>
    private static void Sizes(CheckContext c)
    {
        var seen = new List<string>();
        foreach (var (width, height) in new[] { (860, 412), (412, 860), (580, 900), (599, 900), (600, 900), (900, 600), (580, 900), (560, 900), (559, 900) })
        {
            Resize(c, width, height);
            c.Pump(600);
            seen.Add($"{width}×{height} {PlatformInfo.FormFactor}");
        }

        c.Check("바뀌는 크기", "짧은 변 600 부터 태블릿, 560 미만 휴대폰, 그 사이와 회전은 그대로", string.Join(", ", seen),
            seen.Select(s => s.Split(' ')[1][0]).SequenceEqual("MMMMTTTTM"));

        var swaps = 0;
        void Count(object? sender, AvaloniaPropertyChangedEventArgs e)
        {
            if (e.Property == Page.CurrentPageProperty) swaps++;
        }

        c.Nav.PropertyChanged += Count;
        foreach (var width in new[] { 500, 620, 540, 700, 590, 884 })
        {
            Resize(c, width, 1104);
            c.Pump(120);
        }

        var during = swaps;
        c.Pump(600);
        c.Nav.PropertyChanged -= Count;
        c.Check("펴는 동안", "크기가 멈춘 뒤 한 번만 바뀜", $"바뀌는 동안 {during}번, 멈춘 뒤 {swaps}번", during == 0 && swaps == 1);

        // 키보드 — 창은 그대로이고 아래를 비우는 기기와, 창을 줄이는 기기(Android 14 이하)
        var shell = c.Window.GetVisualDescendants().OfType<AppShell>().First();
        shell.ApplyKeyboardInset(360);
        c.Pump(600);
        var padded = PlatformInfo.FormFactor;
        shell.ApplyKeyboardInset(0);
        PlatformInfo.ShortSide = 884;
        Resize(c, 1104, 884);
        c.Pump(600);
        var scale = TextScale.Current;
        Resize(c, 1104, 420);
        c.Pump(600);
        var shrunk = PlatformInfo.FormFactor;
        var sameText = Math.Abs(scale - TextScale.Current) < 0.001;
        PlatformInfo.ShortSide = null;
        Resize(c, 884, 1104);
        c.Pump(600);
        c.Check("키보드", "아래를 비워도, 창 높이를 줄여도 태블릿 그대로이고 글자 크기도 같음", $"{padded}·{shrunk}, 글자 {sameText}",
            padded == FormFactor.Tablet && shrunk == FormFactor.Tablet && sameText);
        Fold(c);
    }

    /// <summary>작은 태블릿에서 글자를 키우면 옆 메뉴가 절반을 차지한다 — 휴대폰 배치로 바뀌고, 그 배치에서도 되돌릴 수 있다.</summary>
    private static async Task BigText(CheckContext c)
    {
        Resize(c, 600, 960);
        c.Pump(700);
        var home = c.Nav.CurrentPage;
        await c.Wait(Tablet(c).OpenAppSettingsCommand.ExecuteAsync(null));
        c.Pump(600);
        TextScale.UserPercent = 130; // 고르기만 하고 저장하지 않는다
        c.Pump(700);
        await BackAsync(c);
        c.Pump(700);
        var kept = c.Nav.CurrentPage == home;

        for (var i = 0; i < 3; i++) Press(Key.OemPlus);
        c.Pump(700);
        c.Shot("shape-big-text");
        var big = $"{TextScale.UserPercent}% {PlatformInfo.FormFactor}";
        Press(Key.D0);
        c.Pump(700);
        var back = $"{TextScale.UserPercent}% {PlatformInfo.FormFactor}";
        Resize(c, 884, 1104);
        for (var i = 0; i < 3; i++) Press(Key.OemPlus);
        c.Pump(700);
        var wide = $"{TextScale.UserPercent}% {PlatformInfo.FormFactor}";
        Press(Key.D0);
        c.Pump(700);
        c.Check("글자를 키운 태블릿", "저장하지 않고 나가면 그대로, 600 폭은 130%에서 휴대폰 배치이고 100%로 돌아오면 태블릿, 884 폭은 그대로",
            $"그대로 {kept}, 600: {big} → {back}, 884: {wide}", kept && (big, back, wide) == ("130% Mobile", "100% Tablet", "130% Tablet"));
        Fold(c);

        void Press(Key key)
        {
            c.Window.KeyPress(key, RawInputModifiers.Control, PhysicalKey.None, null);
            c.Window.KeyRelease(key, RawInputModifiers.Control, PhysicalKey.None, null);
            c.Pump(100);
        }
    }

    // ---- 그대로인 것

    /// <summary>검색·필터·즐겨찾기·도는 작업·알림을 만들어 두고 폈다가, 작업이 끝난 뒤 접는다.</summary>
    private static void Keeps(CheckContext c)
    {
        var phone = Phone(c);
        var session = phone.Session;
        Touch(c, Named(c, "Phone_Menu", Of(phone, 200)));
        Touch(c, Named(c, "Phone_Favorite"));
        c.Fake("power_fail=102&power_ms=300");
        RunOn(c, 102, "GuestPower_Start");
        c.WaitFor(() => AppServices.Dialogs.Notices.Count > 0);
        c.Fake("power_fail=&power_ms=3000");
        RunOn(c, 101, "GuestPower_Shutdown");
        c.WaitFor(() => session.Tasks.HasRunning);
        Touch(c, Visible<RadioButton>(c).First(b => b.Content as string == L.T("Cluster_FilterRunning")));
        Type(c, Visible<TextBox>(c).First(), "pve1");
        c.Pump(300);
        c.Shot("folded");

        Unfold(c);
        var tablet = Tablet(c);
        c.Shot("unfolded");
        var ids = Ids(tablet.VisibleGuests);
        c.Check("펼치면", "두 칸 화면, 같은 연결·검색어·필터, 종료 중 표시, 알림 하나",
            $"같은 연결 {tablet.Session == session && !session.IsClosed}, '{tablet.GuestQuery}' {tablet.GuestFilter} [{ids}], 101 {tablet.PowerActivity.GetValueOrDefault(101)}, 알림 {AppServices.Dialogs.Notices.Count}",
            tablet.Session == session && !session.IsClosed && tablet.GuestQuery == "pve1" && tablet.GuestFilter == GuestFilter.Running
            && ids == "100,101" && tablet.PowerActivity.GetValueOrDefault(101) == GuestPowerAction.Shutdown && AppServices.Dialogs.Notices.Count == 1
            && Visible<TextBox>(c).Any(b => b.Text == "pve1") && Shows(c, L.T("Cluster_FilterRunning")));

        c.WaitFor(() => !session.Tasks.HasRunning && tablet.PowerActivity.Count == 0);
        c.Pump(500);
        var after = Ids(tablet.VisibleGuests);
        Fold(c);
        phone = Phone(c);
        c.Shot("folded-again");
        var kept = phone is { SearchText: "pve1", Filter: GuestFilter.Running } && Ids(phone.Guests) == "100";
        Touch(c, Visible<RadioButton>(c).First(b => b.Content as string == L.T("Cluster_FilterAll")));
        Touch(c, Named(c, "Phone_ClearSearch"));
        var db = Of(phone, 101);
        c.Check("다시 접으면", "같은 연결·검색어·필터, 그사이 끝난 작업은 중지됨으로, 즐겨찾기가 맨 위",
            $"같은 연결 {phone.Session == session && !session.IsClosed}, 검색·필터 {kept}, 펼친 목록 [{after}], 101 {db.Status}·{db.RunningTask?.Type ?? "작업 없음"}, 맨 위 {phone.Guests[0].VmId}",
            phone.Session == session && !session.IsClosed && kept && after == "100" && db is { Status: "stopped", RunningTask: null }
            && phone.Guests[0].VmId == 200);

        AppServices.Dialogs.Notices[0].Close();
        c.Fake("power_ms=300");
        RunOn(c, 101, "GuestPower_Start");
        c.WaitFor(() => db is { IsRunning: true, RunningTask: null });
    }

    /// <summary>시트에서 고른 필터는 태블릿에서 검색어가 된다. 묶기와 보던 탭도 그대로.</summary>
    private static void Filters(CheckContext c)
    {
        Touch(c, Named(c, "Phone_Filter"));
        Touch(c, Visible<RadioButton>(c).First(b => b.Content as string == L.T("Phone_Node")));
        Touch(c, Visible<RadioButton>(c).First(b => b.Content as string == "VM"));
        Touch(c, Visible<RadioButton>(c).Last(b => b.Content as string == "pve1"));
        Touch(c, Visible<Button>(c).First(b => LabelOf(b) == L.T("Common_Close")));
        var picked = Ids(Phone(c).Guests);
        Unfold(c);
        c.Shot("unfolded-filter");
        var (query, shown) = (Tablet(c).GuestQuery, Ids(Tablet(c).VisibleGuests));
        var grouped = Visible<DataGridRowGroupHeader>(c).Any();
        c.Check("필터·묶기", "VM·pve1 은 검색어로 옮겨 같은 줄이 보이고, 노드로 묶임",
            $"[{picked}] → '{query}' [{shown}], 묶음 {grouped}", picked == shown && query == "kind:VM node:pve1" && grouped);

        Tablet(c).ClearGuestSearchCommand.Execute(null);
        Tablet(c).GroupingIndex = 0;
        Touch(c, Visible<ListBoxItem>(c).First(x => LabelOf(x) == L.T("MainWindow_07")));
        Fold(c);
        var section = Phone(c).SectionIndex;
        Touch(c, c.Window.GetVisualDescendants().OfType<TabItem>().First(t => t.Header as string == L.T("Cluster_TabManage")));
        Unfold(c);
        var nav = Tablet(c).NavIndex;
        Fold(c);
        c.Check("보던 탭", "스토리지 탭은 그대로, 태블릿에 없는 관리 탭은 게스트로(접어도 게스트)", $"{section}, 관리 → {nav} → {Phone(c).SectionIndex}",
            section == 2 && nav == 0 && Phone(c).SectionIndex == 0);
    }

    /// <summary>세로로 편 폴더블과 반으로 나눈 창은 태블릿보다 좁다 — 잘리거나 가리는 것 없이 다 쓸 수 있는지.</summary>
    private static void Narrow(CheckContext c)
    {
        Unfold(c);
        var bad = new List<string>();
        foreach (var (name, open) in new (string, Action)[]
                 {
                     ("summary", () => { }), ("nodes", () => Tab("Tab_Nodes")), ("storage", () => Tab("MainWindow_07")), ("tasks", () => Tab("Tab_Tasks")),
                     ("detail", () =>
                     {
                         Tab("Tab_Guests");
                         Pick(c, "web-01");
                     }),
                     ("several", () =>
                     {
                         Touch(c, Visible<ToggleButton>(c).First(b => b.Name == "TapSelectButton"));
                         Pick(c, "db-01");
                     })
                 })
        {
            open();
            foreach (var (width, height) in new[] { (884, 1104), (720, 900), (690, 829), (674, 841), (640, 800), (600, 960) })
            {
                Resize(c, width, height);
                c.Pump(700);
                if (width is 690 or 600) c.Shot($"narrow-{width}-{name}");
                bad.AddRange(Cramped(c, width).Distinct().Select(b => $"{name} {width}: {b}"));
            }
        }

        // 켜 둔 채 기기의 글자 크기를 바꾼다
        Resize(c, 884, 1104);
        TextScale.Device = PlatformInfo.MaxDeviceText;
        c.Pump(700);
        c.Shot("narrow-884-big-text");
        bad.AddRange(Cramped(c, 884).Distinct().Select(b => $"큰 글자 884: {b}"));
        TextScale.Device = 1;
        c.Pump(400);

        c.Check("좁은 태블릿 화면", "창 밖으로 나가거나 옆 글자를 가린 단추, 가로로 밀어야 하는 표, 잘린 값이 없음",
            bad.Count == 0 ? "없음" : string.Join(", ", bad), bad.Count == 0);
        Touch(c, Visible<Button>(c).First(b => b.Name == "ClearButton"));
        Fold(c);

        void Tab(string key) => Touch(c, Visible<ListBoxItem>(c).First(x => LabelOf(x).StartsWith(L.T(key), StringComparison.Ordinal)));
    }

    /// <summary>관리 창 — 단추끼리 겹치거나, 단추 옆의 설명이 세로로 늘어서서 표가 화면 밖으로 밀리지 않는지.</summary>
    private static async Task NarrowWindows(CheckContext c)
    {
        var bad = new List<string>();
        foreach (var (button, tabs) in new (string, string?[])[] { ("Guest_Snapshots", [null, "GuestFiles_Toggle"]), ("MainWindow_Datacenter", ["DcTab_Ha"]) })
        {
            Unfold(c);
            if (button == "Guest_Snapshots") Pick(c, "web-01");
            Touch(c, Visible<Button>(c).First(b => LabelOf(b) == L.T(button)));
            c.WaitFor(() => c.Nav.CurrentPage?.DataContext is not MainViewModel);
            c.Pump(800);
            foreach (var tab in tabs)
            {
                if (tab is not null) OpenTab(c, tab);
                if (AppServices.Dialogs.IsDialogOpen) Confirm(c); // 파일은 게스트에 명령을 보낼지 묻는다
                c.WaitFor(() => Visible<DataGridRow>(c).Any());
                foreach (var (width, height) in new[] { (690, 829), (600, 960) })
                {
                    Resize(c, width, height);
                    c.Pump(700);
                    c.Shot($"narrow-{width}-{tab ?? button}");
                    bad.AddRange(Overlaps(c).Select(b => $"{tab ?? button} {width}: {b}"));
                    var table = Box(c, Visible<DataGrid>(c).First());
                    var seen = Math.Min(table.Bottom, height) - table.Y;
                    if (seen < 150) bad.Add($"{tab ?? button} {width}: 표가 {seen:F0} 만 보임");
                }
            }

            await BackAsync(c);
        }

        Fold(c);
        c.Check("좁은 관리 창", "스냅숏·파일·HA 화면의 단추가 겹치지 않고 표가 화면 안에 보임", bad.Count == 0 ? "없음" : string.Join(", ", bad), bad.Count == 0);
    }

    /// <summary>
    ///     좁은 태블릿의 관리 창 — 메뉴는 접어 두고 보던 메뉴의 이름이 적힌 단추로 연다. 표는 덜 급한 열을 빼서 볼 열이 화면 안에 들어오고,
    ///     뺀 값은 길게 눌러 여는 메뉴의 [자세히]에 있다.
    /// </summary>
    private static async Task NarrowMenu(CheckContext c)
    {
        Unfold(c);
        Touch(c, Visible<Button>(c).First(b => LabelOf(b) == L.T("MainWindow_Datacenter")));
        c.WaitFor(() => c.Nav.CurrentPage?.DataContext is not MainViewModel);
        c.Pump(800);
        var page = c.Nav.CurrentPage;
        OpenTab(c, "GuestTab_Tasks");
        var states = new List<string>();
        Press(() => c.Window.RaiseEvent(new RoutedEventArgs(TopLevel.BackRequestedEvent)));
        Press(() =>
        {
            var beside = new Point(700, 900);
            c.Window.TouchEnd(c.Window.TouchBegin(beside, RawInputModifiers.None), beside, RawInputModifiers.None);
        });
        Press(() => Touch(c, MenuItemOf("GuestTab_Tasks")));
        Press(() => Touch(c, MenuItemOf("DcTab_Permissions")));
        c.Check("접은 메뉴", "단추로 열고, 뒤로 가기·바깥·보던 메뉴·다른 메뉴를 누르면 닫힘 · 관리 창은 그대로",
            $"{string.Join(", ", states)} · 같은 화면 {c.Nav.CurrentPage == page}",
            states.SequenceEqual(["작업 기록 열림", "작업 기록 닫힘", "작업 기록 열림", "작업 기록 닫힘", "작업 기록 열림", "작업 기록 닫힘", "작업 기록 열림", "권한 닫힘"])
            && c.Nav.CurrentPage == page);

        var bad = new List<string>();
        foreach (var (tab, column) in new[]
                 {
                     ("DcTab_Permissions", "Table_Role"), ("GuestTab_Tasks", "MainWindow_TaskStart"), ("DcTab_Search", "Table_Name"), ("DcTab_Users", "Table_Email")
                 })
        {
            Resize(c, 800, 1280);
            c.Pump(500);
            OpenTab(c, tab);
            c.WaitFor(() => Visible<DataGridRow>(c).Any());
            foreach (var (width, height) in new[] { (800, 1280), (690, 829) })
            {
                Resize(c, width, height);
                c.Pump(700);
                c.Shot($"narrow-{width}-{tab}");
                if (Seen(column) is { } why) bad.Add($"{tab} {width}: {why}");
            }
        }

        c.Check("좁은 관리 창의 표", "볼 열이 화면 안에 다 들어오고 옆으로 밀지 않음", bad.Count == 0 ? "없음" : string.Join(", ", bad), bad.Count == 0);

        // 뺀 값
        OpenTab(c, "GuestTab_Tasks");
        c.WaitFor(() => Visible<DataGridRow>(c).Any());
        var note = TextBlocks(c).FirstOrDefault(t => t.Text?.StartsWith(L.T("Tables_DroppedColumns", "|").Split('|')[0], StringComparison.Ordinal) == true)?.Text;
        Hold(c, Visible<DataGridRow>(c).First());
        c.Shot("narrow-row-menu");
        Tap(c, c.Window.GetVisualDescendants().OfType<MenuItem>().First(m => m.IsEffectivelyVisible && m.Header as string == L.T("Dialog_Details")));
        c.WaitFor(() => AppServices.Dialogs.IsSheetOpen);
        c.Pump(400);
        c.Shot("narrow-row-details");
        var values = TextBlocks(c).Select(t => t.Text).ToList();
        c.Check("뺀 열의 값", "표 아래에 뺀 열의 이름, [자세히]에 그 값", $"{note} · {string.Join(" | ", values)}",
            note?.Contains(L.T("MainWindow_60")) == true && values.Contains(L.T("MainWindow_60")) && values.Contains("root@pam"));
        AppServices.Dialogs.HandleBack();
        c.Pump(400);

        // 눕히면 메뉴가 늘 보인다
        Resize(c, 1280, 800);
        c.Pump(700);
        var wide = $"단추 {FoldedMenu(c) is not null}, 메뉴 {Visible<ListBox>(c).Any(l => l.Classes.Contains("nav"))}";
        c.Check("눕힌 태블릿의 메뉴", "늘 보이고 여는 단추는 없음", wide, wide == "단추 False, 메뉴 True");
        await BackAsync(c);

        // 메뉴 위의 단추로 떠났다 온다
        Unfold(c);
        Pick(c, "dns");
        Touch(c, Visible<Button>(c).First(b => LabelOf(b) == L.T("Guest_Snapshots")));
        c.WaitFor(() => c.Nav.CurrentPage?.DataContext is not MainViewModel);
        c.Pump(800);
        page = c.Nav.CurrentPage;
        Touch(c, FoldedMenu(c)!);
        c.Shot("narrow-guest-menu");
        Touch(c, Visible<Button>(c).First(b => LabelOf(b) == L.T("GuestTab_Console")));
        c.WaitFor(() => c.Nav.CurrentPage?.DataContext is ConsoleViewModelBase { IsConnected: true });
        if (AppServices.Dialogs.IsSheetOpen) Touch(c, Visible<Button>(c).First(b => LabelOf(b) == L.T("Common_Close"))); // 처음 연 화면의 조작 안내
        await BackAsync(c);
        c.WaitFor(() => c.Nav.CurrentPage == page);
        c.Check("메뉴에서 콘솔에 다녀오기", "돌아오면 메뉴는 닫혀 있음", State(), State() == "스냅숏 닫힘");
        await BackAsync(c);
        Fold(c);

        void Press(Action close)
        {
            Touch(c, FoldedMenu(c)!);
            c.Shot("narrow-menu");
            states.Add(State());
            close();
            c.Pump(500);
            states.Add(State());
        }

        string State() => $"{LabelOf(FoldedMenu(c)!)} {(Visible<ListBox>(c).Any(l => l.Classes.Contains("nav")) ? "열림" : "닫힘")}";

        ListBoxItem MenuItemOf(string key)
        {
            var menu = Visible<ListBox>(c).First(l => l.Classes.Contains("nav"));
            var item = menu.Items.OfType<ListBoxItem>().First(i => i.Tag is NavTab tab && tab.LabelKey == key);
            menu.ScrollIntoView(item); // 화면 밖 항목은 아직 만들어지지 않았다
            c.Pump(100);
            return item;
        }

        string? Seen(string header)
        {
            var grid = Visible<DataGrid>(c).First();
            if (grid.GetVisualDescendants().OfType<ScrollBar>().Any(b => b is { Orientation: Orientation.Horizontal, IsVisible: true })) return "옆으로 밀어야 함";
            var title = Visible<DataGridColumnHeader>(c).FirstOrDefault(h => h.Content as string == L.T(header));
            return title is null ? $"{L.T(header)} 열 없음" : Box(c, title).Right > Box(c, grid).Right ? $"{L.T(header)} 열이 밖" : null;
        }
    }

    private static IEnumerable<string> Overlaps(CheckContext c)
    {
        // 휴대폰의 게스트 줄(row)은 통째로 단추이고 그 위에 ⋯ 를 얹었다
        var buttons = Visible<Button>(c).Where(b => b.FindAncestorOfType<ScrollBar>() is null && !b.Classes.Contains("row")).ToList();
        return buttons.SelectMany((a, i) => buttons.Skip(i + 1)
            .Where(b => !a.IsVisualAncestorOf(b) && !b.IsVisualAncestorOf(a) && Box(c, a).Deflate(1).Intersects(Box(c, b)))
            .Select(b => $"{LabelOf(a)}·{LabelOf(b)} 겹침"));
    }

    internal static IEnumerable<string> Cramped(CheckContext c, double width)
    {
        var buttons = Visible<Button>(c).ToList();
        foreach (var button in buttons.Where(b => Box(c, b).Right > width)) yield return $"{LabelOf(button)} 밖";
        foreach (var box in Visible<TextBox>(c).Where(b => Box(c, b).Right > width)) yield return $"입력 칸 {box.Name} 밖";
        foreach (var overlap in Overlaps(c)) yield return overlap;
        foreach (var item in Visible<ListBoxItem>(c).Where(x => Box(c, x).Right > Box(c, x.FindAncestorOfType<ListBox>()!).Right + 1))
            yield return $"{LabelOf(item)} 잘림";

        foreach (var bar in Visible<Panel>(c).Where(p => p.Name == "Header" || p.Children.OfType<AccountButton>().Any()))
        {
            var others = bar.GetVisualDescendants().OfType<Control>().Where(x => x is TextBlock or Ellipse && x.IsEffectivelyVisible
                && x.Bounds.Width > 0 && x.FindAncestorOfType<Button>() is null && x.FindAncestorOfType<TextBox>() is null).Select(x => Box(c, x)).ToList();
            foreach (var button in buttons.Where(b => bar.IsVisualAncestorOf(b) && others.Any(Box(c, b).Intersects))) yield return $"{LabelOf(button)} 가림";
        }

        foreach (var grid in Visible<DataGrid>(c))
        {
            if (grid.GetVisualDescendants().OfType<ScrollBar>().Any(b => b is { Orientation: Orientation.Horizontal, IsVisible: true }))
                yield return "표를 옆으로 밀어야 함";
            // 비율 열(이름·까닭)은 줄여 적어도 되지만 폭이 정해진 열은 값이 다 보여야 한다
            foreach (var column in grid.Columns.Where(x => x.IsVisible && x.Width.IsAbsolute))
                if (Visible<DataGridRow>(c).Any(row => column.GetCellContent(row) is { } cell && Texts(cell).Any(t => !Fits(t))))
                    yield return $"{column.Header} 열 잘림";
        }

        foreach (var text in TextBlocks(c).Where(t => t.FindAncestorOfType<DataGrid>() is null && t.FindAncestorOfType<TextBox>() is null
                                                      && t.FindAncestorOfType<TagList>() is null))
            if (text.Classes.Contains("figure") ? !Fits(text) : text.TextTrimming == TextTrimming.None && text.TextLayout.Width > text.Bounds.Width + 1)
                yield return $"'{text.Text}' 다 안 보임";

        IEnumerable<TextBlock> Texts(Control cell) => cell.GetVisualDescendants().Prepend(cell).OfType<TextBlock>().Where(t => t.IsEffectivelyVisible);

        bool Fits(TextBlock text) => !text.TextLayout.TextLines.Any(line => line.HasCollapsed)
            && (text.FindAncestorOfType<DataGridCell>() is not { } cell || Box(c, text).X + text.TextLayout.Width <= Box(c, cell).Right + 1);
    }

    // ---- 홈이 아닌 화면

    /// <summary>상세를 보다가 펴면 그대로 두고, 돌아오면 그 게스트가 골라진 두 칸 화면이다. 관리 창에서 접는 것도 같다.</summary>
    private static async Task Detail(CheckContext c)
    {
        Touch(c, Row(c, 101));
        c.WaitFor(() => c.Nav.CurrentPage?.DataContext is GuestDetailViewModel);
        c.Pump(500);
        var detail = c.Nav.CurrentPage;
        Resize(c, 884, 1104);
        c.Pump(800);
        c.Shot("detail-unfolded");
        var stayed = c.Nav.CurrentPage == detail && PlatformInfo.FormFactor == FormFactor.Mobile;
        var shown = new List<string>();
        TouchOnly(c, c.Window.GetVisualDescendants().OfType<Button>().First(b => b.Name == "PART_BackButton"));
        for (var i = 0; i < 80; i++)
        {
            c.Pump(10);
            var page = c.Nav.CurrentPage?.DataContext?.GetType().Name ?? "-";
            if (shown.LastOrDefault() != page) shown.Add(page);
        }

        var tablet = Tablet(c);
        c.Pump(700);
        c.Shot("detail-back");
        var row = Visible<DataGrid>(c).First().SelectedItem as PveResource;
        c.Check("상세를 보다가 펴기", "상세는 그대로, 돌아오면 바로 두 칸 화면에 그 게스트가 골라짐",
            $"상세 그대로 {stayed}, 지나간 화면 {string.Join("→", shown)}, 고른 것 {tablet.SelectedGuest?.VmId}·표 {row?.VmId}",
            stayed && shown is [.., nameof(MainViewModel)] && !shown.Contains(nameof(ClusterViewModel)) && tablet.SelectedGuest?.VmId == 101 && row?.VmId == 101);

        Touch(c, Visible<Button>(c).First(b => LabelOf(b) == L.T("MainWindow_Datacenter")));
        c.WaitFor(() => c.Nav.CurrentPage?.DataContext is not MainViewModel);
        var window = c.Nav.CurrentPage;
        Resize(c, 412, 860);
        c.Pump(800);
        c.Shot("manage-folded");
        stayed = c.Nav.CurrentPage == window && PlatformInfo.FormFactor == FormFactor.Tablet;
        await BackAsync(c);
        var home = c.Nav.CurrentPage?.DataContext;
        c.Check("관리 창에서 접기", "관리 창은 그대로, 돌아오면 휴대폰 목록", $"그대로 {stayed}, {home?.GetType().Name}",
            stayed && home is ClusterViewModel);
    }

    /// <summary>시트나 확인 창이 떠 있으면 닫힐 때까지 기다린다.</summary>
    private static void Sheets(CheckContext c)
    {
        Touch(c, Named(c, "Phone_Filter"));
        Resize(c, 884, 1104);
        c.Pump(800);
        c.Shot("sheet-unfolded");
        var sheet = c.Nav.CurrentPage?.DataContext is ClusterViewModel && AppServices.Dialogs.IsSheetOpen;
        Touch(c, Visible<Button>(c).First(b => LabelOf(b) == L.T("Common_Close")));
        c.Pump(500);
        var afterSheet = c.Nav.CurrentPage?.DataContext;

        SelectRow(c, "web-01");
        Touch(c, Visible<SplitButton>(c).First(b => b.Name == "ShutdownSplit").GetVisualDescendants().OfType<Button>().First());
        c.WaitFor(() => AppServices.Dialogs.IsDialogOpen);
        Resize(c, 412, 860);
        c.Pump(800);
        var dialog = c.Nav.CurrentPage?.DataContext is MainViewModel && AppServices.Dialogs.IsDialogOpen;
        AppServices.Dialogs.HandleBack();
        c.Pump(600);
        var afterDialog = c.Nav.CurrentPage?.DataContext;
        c.Check("시트·확인 창", "떠 있는 동안 그대로, 닫으면 바뀜",
            $"시트 {sheet} → {afterSheet?.GetType().Name}, 확인 창 {dialog} → {afterDialog?.GetType().Name}",
            sheet && afterSheet is MainViewModel && dialog && afterDialog is ClusterViewModel);
    }

    /// <summary>콘솔을 연 채 폈다 접어도 연결이 끊기지 않는다 — CT 터미널과 VM 화면.</summary>
    private static async Task Console(CheckContext c)
    {
        foreach (var vmid in new[] { 200, 100 })
        {
            Touch(c, Named(c, "Phone_Menu", Of(Phone(c), vmid)));
            Touch(c, Named(c, "Console_Open"));
            if (AppServices.Dialogs.IsSheetOpen) Touch(c, Named(c, "Console_KindVnc")); // VM 은 여는 방식을 묻는다
            c.WaitFor(() => c.Nav.CurrentPage?.DataContext is ConsoleViewModelBase { IsConnected: true });
            var console = c.Nav.CurrentPage?.DataContext as ConsoleViewModelBase;
            Resize(c, 884, 1104);
            c.Pump(800);
            if (AppServices.Dialogs.IsSheetOpen) Touch(c, Visible<Button>(c).First(b => LabelOf(b) == L.T("Common_Close"))); // 처음 연 화면의 조작 안내
            c.Shot($"console-{vmid}-unfolded");
            var connected = c.Nav.CurrentPage?.DataContext == console && console is { IsConnected: true };
            await BackAsync(c);
            var home = c.Nav.CurrentPage?.DataContext;
            c.Check($"{vmid} 콘솔을 연 채 펴기", "콘솔은 그대로 연결, 돌아오면 두 칸 화면", $"{console?.GetType().Name} 연결 {connected}, {home?.GetType().Name}",
                connected && home is MainViewModel);
            Fold(c);
        }
    }

    // ---- 옛 홈에 남은 일

    /// <summary>펼친 화면에서 보낸 요청을 접은 뒤에 서버가 거절해도 알린다.</summary>
    private static void Refused(CheckContext c)
    {
        Unfold(c);
        c.Fake("power_refuse=100&power_refuse_ms=1500");
        SelectRow(c, "web-01");
        Touch(c, Visible<SplitButton>(c).First(b => b.Name == "ShutdownSplit").GetVisualDescendants().OfType<Button>().First());
        c.WaitFor(() => AppServices.Dialogs.IsDialogOpen);
        Resize(c, 412, 860);
        c.Pump(600);
        AppServices.Dialogs.Current!.ConfirmCommand.Execute(null);
        c.WaitFor(() => c.Nav.CurrentPage?.DataContext is ClusterViewModel, 1200);
        var folded = c.Nav.CurrentPage?.DataContext is ClusterViewModel && !AppServices.Dialogs.IsDialogOpen;
        c.WaitFor(() => AppServices.Dialogs.IsDialogOpen, 4000);
        var message = AppServices.Dialogs.Current?.Message ?? "알림 없음";
        c.Check("접은 뒤 온 거절", "먼저 휴대폰 배치로 바뀌고, 거절되면 까닭을 알림", $"바뀜 {folded}, {message}",
            folded && message.Contains("locked"));
        c.Fake("power_refuse=");
        AppServices.Dialogs.HandleBack();
        c.Pump(400);
    }

    /// <summary>누르고 있거나 길게 눌러 메뉴를 연 채 접고 펴도 멈추지 않는다.</summary>
    private static async Task Interrupted(CheckContext c)
    {
        var at = Center(c, Row(c, 100));
        var finger = c.Window.TouchBegin(at, RawInputModifiers.None);
        c.Window.TouchMove(finger, at - new Point(0, 30), RawInputModifiers.None);
        Unfold(c);
        c.Window.TouchEnd(finger, at, RawInputModifiers.None);
        c.Pump(300);
        var pressed = c.Nav.CurrentPage?.DataContext is MainViewModel;

        var grid = Visible<DataGrid>(c).First();
        var row = Center(c, grid.GetVisualDescendants().OfType<TextBlock>().First(t => t.Text == "web-01"));
        c.Window.MouseDown(row, MouseButton.Right);
        c.Window.MouseUp(row, MouseButton.Right);
        c.Pump(400);
        var menu = grid.ContextMenu!;
        var opened = menu.IsOpen;
        Fold(c);
        c.Check("누른 채·메뉴를 연 채", "펴지고, 접으면 메뉴가 닫힘", $"누른 채 {pressed}, 메뉴 열림 {opened} → {menu.IsOpen}",
            pressed && opened && !menu.IsOpen && c.Nav.CurrentPage?.DataContext is ClusterViewModel);
        Touch(c, Row(c, 100)); // 접은 화면이 여전히 눌린다
        c.Pump(400);
        c.Check("바뀐 뒤 누르기", "줄을 누르면 상세", $"{c.Nav.CurrentPage?.DataContext?.GetType().Name}", c.Nav.CurrentPage?.DataContext is GuestDetailViewModel);
        await BackAsync(c);
    }

    /// <summary>여러 번 바꾼 뒤에도 새로 고침은 지금 홈 하나만 한다 — 앱이 돌아올 때 살아 있는 화면마다 한 번씩 읽는다.</summary>
    private static void Refreshes(CheckContext c)
    {
        var set = typeof(AppLifecycle).GetMethod("SetForeground", BindingFlags.NonPublic | BindingFlags.Static)!;
        int Return(Task reading) // 읽는 중이면 겹쳐 읽지 않으므로 끝난 뒤에 잰다
        {
            c.WaitFor(() => reading.IsCompleted);
            var before = Reads();
            set.Invoke(null, [false]);
            set.Invoke(null, [true]);
            c.Pump(800);
            return Reads() - before;
        }

        var phone = Return(Phone(c).RefreshAsync(false));
        Unfold(c);
        var tablet = Return(Tablet(c).RefreshDataAsync());
        Fold(c);
        c.Check("새로 고침 한 번씩", "휴대폰 1·태블릿 1", $"휴대폰 {phone}·태블릿 {tablet}", phone == 1 && tablet == 1);
    }

    // ---- 첫 화면

    /// <summary>서버 목록과 로그인 화면도 크기를 따른다. 로그인하는 동안은 기다린다.</summary>
    private static async Task FirstPage(CheckContext c)
    {
        var session = Phone(c).Session;
        LogOut(c);
        var list = c.Nav.CurrentPage is ProfilesPage && session.IsClosed;
        Unfold(c);
        c.WaitFor(() => First(c).Realms.Count > 0);
        c.Shot("login-unfolded");
        var login = c.Nav.CurrentPage is LoginPage && First(c).SelectedServer is not null;
        await ServerForms(c);
        Fold(c);
        c.Shot("login-folded");
        var back = c.Nav.CurrentPage is ProfilesPage && First(c).Profiles.Count == 1;
        c.Check("첫 화면", "로그아웃하면 연결을 닫고 서버 목록, 펴면 로그인 화면(서버가 골라짐), 접으면 다시 목록",
            $"목록·닫힘 {list}, 로그인 화면 {login}, 다시 목록 {back}", list && login && back);

        // 휴대폰에서 로그인하다 펴기
        c.Fake("ticket_delay_ms=1500");
        Touch(c, Visible<Button>(c).First(b => b.Classes.Contains("row")));
        Unfold(c);
        var phoneWaits = c.Nav.CurrentPage is ProfilesPage && AppServices.Dialogs.IsBusyVisible;
        c.WaitFor(() => c.Nav.CurrentPage?.DataContext is ClusterViewModel or MainViewModel);
        c.Pump(500);
        var tablet = c.Nav.CurrentPage?.DataContext;

        // 태블릿에서 적다가 접었다 펴기
        LogOut(c);
        c.WaitFor(() => First(c).Realms.Count > 0);
        Type(c, Visible<TextBox>(c).First(b => b.Name == "SecretBox"), "wrong");
        Fold(c);
        var kept = c.Nav.CurrentPage is LoginPage && First(c).LoginPassword == "wrong";
        Unfold(c);
        c.Check("로그인 화면에 적다가 접기", "적던 비밀번호가 그대로", $"접음 {kept}, 폄 {First(c).LoginPassword == "wrong"}", kept && First(c).LoginPassword == "wrong");

        // 태블릿에서 틀린 비밀번호로 로그인하다 접기 — 까닭이 보이고, 고쳐 넣으면 들어간다
        Touch(c, Visible<Button>(c).First(b => b.Name == "SignInButton"));
        Fold(c);
        var tabletWaits = c.Nav.CurrentPage is LoginPage && First(c).IsSigningIn;
        c.WaitFor(() => !First(c).IsSigningIn);
        c.Pump(500);
        c.Shot("login-failed-folded");
        var shown = First(c).Status.Length > 0 && Shows(c, First(c).Status);
        var cut = Visible<Control>(c).Where(x => x is Button or TextBox or ComboBox).Where(x => x.TranslatePoint(default, c.Window)!.Value.X < 0
            || x.TranslatePoint(new Point(x.Bounds.Width, 0), c.Window)!.Value.X > 412).Select(x => x.Name ?? LabelOf(x)).ToList();
        Type(c, Visible<TextBox>(c).First(b => b.Name == "SecretBox"), "secret");
        Touch(c, Visible<Button>(c).First(b => b.Name == "SignInButton"));
        c.WaitFor(() => c.Nav.CurrentPage?.DataContext is ClusterViewModel or MainViewModel);
        c.Fake("ticket_delay_ms=");
        c.Pump(500);
        var phone = c.Nav.CurrentPage?.DataContext;
        c.Check("로그인하다 펴고 접기", "끝날 때까지 그대로, 들어가면 맞는 배치. 실패하면 까닭이 보이고 잘린 칸이 없음",
            $"기다림 {phoneWaits}·{tabletWaits}, 펴기 → {tablet?.GetType().Name}, 까닭 {shown}, 잘림 [{string.Join(",", cut)}], 접기 → {phone?.GetType().Name}",
            phoneWaits && tabletWaits && tablet is MainViewModel && shown && cut.Count == 0 && phone is ClusterViewModel);
        c.Check("새로 고침 한계", "휴대폰은 2초부터·기본 5초",
            $"{AppSettings.MinRefreshIntervalSeconds}·{AppSettings.DefaultRefreshIntervalSeconds}",
            AppSettings.MinRefreshIntervalSeconds == 2 && AppSettings.DefaultRefreshIntervalSeconds == 5);
    }

    /// <summary>서버 관리·등록·수정 화면도 반으로 나눈 창에 다 들어온다.</summary>
    private static async Task ServerForms(CheckContext c)
    {
        var bad = new List<string>();
        Resize(c, 600, 960);
        Look("login");
        Touch(c, Visible<Button>(c).First(b => LabelOf(b) == L.T("Login_ServerManager")));
        Look("server-manager");
        foreach (var form in new[] { "ServerManagerWindow_02", "ServerManagerWindow_03" })
        {
            Touch(c, Visible<Button>(c).First(b => LabelOf(b) == L.T(form)));
            Look(form);
            await BackAsync(c);
        }

        await BackAsync(c);
        c.Check("좁은 서버 화면", "로그인·관리·등록·수정 화면이 창 안에 다 들어옴", bad.Count == 0 ? "없음" : string.Join(", ", bad), bad.Count == 0);

        void Look(string name)
        {
            c.Pump(700);
            c.Shot("narrow-600-" + name);
            bad.AddRange(Cramped(c, 600).Distinct().Select(b => $"{name}: {b}"));
        }
    }

    /// <summary>
    ///     지나간 화면은 버려진다 — 구독이나 타이머가 붙잡고 있지 않다. 마지막 포커스와, Avalonia 의 Grid 들이 돌려 쓰는 배열이
    ///     잡고 있는 것은 다음 것이 생길 때 놓는다.
    /// </summary>
    private static void Collected(CheckContext c)
    {
        for (var i = 0; i < 5; i++)
        {
            c.Pump(200);
            GC.Collect();
            GC.WaitForPendingFinalizers();
        }

        var alive = Alive(c);
        c.Check("버려진 화면", "종류마다 많아야 하나만 남음", $"지나간 화면·뷰모델 {Seen.Count}개, 남은 것 {(alive.Count == 0 ? "없음" : string.Join(",", alive))}",
            alive.Distinct().Count() == alive.Count);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static List<string> Alive(CheckContext c) =>
        [.. Seen.Select(r => r.Target).OfType<object>().Where(o => o != c.Nav.CurrentPage && o != c.Nav.CurrentPage!.DataContext && o != c.Cluster
            && !c.Nav.NavigationStack.Any(p => p == o || p.DataContext == o)).Select(o => o.GetType().Name)];

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void Remember(CheckContext c)
    {
        if (c.Nav.CurrentPage is not { DataContext: ClusterViewModel or MainViewModel or ProfilesViewModel } page) return;

        Seen.Add(new WeakReference(page));
        Seen.Add(new WeakReference(page.DataContext));
    }

    // ---- 도우미

    private static ClusterViewModel Phone(CheckContext c) => (ClusterViewModel)c.Nav.CurrentPage!.DataContext!;

    private static MainViewModel Tablet(CheckContext c) => (MainViewModel)c.Nav.CurrentPage!.DataContext!;

    private static ProfilesViewModel First(CheckContext c) => (ProfilesViewModel)c.Nav.CurrentPage!.DataContext!;

    private static PveResource Of(ClusterViewModel phone, int vmid) => phone.Guests.First(g => g.VmId == vmid);

    private static string Ids(IEnumerable<PveResource> guests) => string.Join(",", guests.Select(g => g.VmId));

    private static void Resize(CheckContext c, double width, double height)
    {
        c.Window.Width = width;
        c.Window.Height = height;
    }

    private static void Fold(CheckContext c)
    {
        Resize(c, 412, 860);
        c.Pump(700);
    }

    private static void Unfold(CheckContext c)
    {
        Resize(c, 884, 1104);
        c.Pump(700);
    }

    /// <summary>휴대폰은 뒤로 가서 확인하고, 태블릿은 [서버 전환].</summary>
    private static void LogOut(CheckContext c)
    {
        if (c.Nav.CurrentPage?.DataContext is MainViewModel) Touch(c, Visible<Button>(c).First(b => LabelOf(b) == L.T("MainWindow_01")));
        else
        {
            Touch(c, c.Window.GetVisualDescendants().OfType<Button>().First(b => b.Name == "PART_BackButton"));
            Confirm(c);
        }

        c.WaitFor(() => c.Nav.CurrentPage?.DataContext is ProfilesViewModel);
        c.Pump(500);
    }

    /// <summary>클러스터 현황을 읽은 횟수 — 홈이 새로 고칠 때마다 한 번이다.</summary>
    private static int Reads()
    {
        using var file = new StreamReader(new FileStream(_log, FileMode.Open, FileAccess.Read, FileShare.ReadWrite));
        return file.ReadToEnd().Split("/cluster/resources").Length - 1;
    }

    /// <summary>태블릿 표의 줄을 누른다.</summary>
    private static void Pick(CheckContext c, string name) =>
        Touch(c, TextBlocks(c).First(t => t.Text == name && t.FindAncestorOfType<DataGridRow>() is not null));

    /// <summary>휴대폰 목록의 줄.</summary>
    private static Button Row(CheckContext c, int vmid) =>
        Visible<Button>(c).First(b => b.Classes.Contains("row") && b.DataContext is PveResource guest && guest.VmId == vmid);

    /// <summary>이름이나 글자로 찾은 단추 — 시트가 떠 있으면 그 안에서.</summary>
    private static Button Named(CheckContext c, string key, object? item = null) =>
        Visible<Button>(c).First(b => (item is null || b.DataContext == item) && (LabelOf(b).Contains(L.T(key)) || ToolTip.GetTip(b) as string == L.T(key)));

    /// <summary>휴대폰 목록의 줄 메뉴에서 전원 작업을 고르고 확인한다.</summary>
    private static void RunOn(CheckContext c, int vmid, string action)
    {
        Touch(c, Named(c, "Phone_Menu", Of(Phone(c), vmid)));
        Touch(c, Named(c, action));
        c.WaitFor(() => AppServices.Dialogs.IsDialogOpen);
        AppServices.Dialogs.Current!.ConfirmCommand.Execute(null);
        c.Pump(300);
    }

    private static Rect Box(CheckContext c, Control target) => new(target.TranslatePoint(default, c.Window)!.Value, target.Bounds.Size);

    private static Point Center(CheckContext c, Control target)
    {
        target.BringIntoView();
        c.Pump(150);
        return target.TranslatePoint(new Point(target.Bounds.Width / 2, target.Bounds.Height / 2), c.Window)!.Value;
    }

    private static void TouchOnly(CheckContext c, Control target)
    {
        var at = Center(c, target);
        c.Window.TouchEnd(c.Window.TouchBegin(at, RawInputModifiers.None), at, RawInputModifiers.None);
    }

    private static void Touch(CheckContext c, Control target)
    {
        TouchOnly(c, target);
        c.Pump(400);
    }
}
