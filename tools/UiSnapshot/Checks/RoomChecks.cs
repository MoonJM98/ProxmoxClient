using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using ProxmoxClient.Presentation.Shared;
using ProxmoxClient.UI.Localization;
using ProxmoxClient.UI.Platform;
using ProxmoxClient.UI.Services;
using ProxmoxClient.UI.ViewModels;
using ProxmoxClient.UI.Views;
using ProxmoxClient.UI.Views.Controls;
using ProxmoxClient.UI.Views.Main;
using ProxmoxClient.UI.Views.Shared;
using static UiSnapshot.Checks.Screen;

namespace UiSnapshot.Checks;

/// <summary>눕힌 휴대폰과 큰 글자 — 낮거나 좁아도 목록이 보이고, 글과 단추가 잘리거나 겹치지 않으며, 누른 줄이 밀리지 않는다.</summary>
public static class RoomChecks
{
    public static async Task RunAsync(CheckContext c)
    {
        var home = c.Nav.CurrentPage!;
        c.WaitFor(() => Shows(c, "web-01"));
        c.Pump(500);
        await GrowAsync(c, home);
        if (!c.Desktop)
        {
            await LowAsync(c, home);
            await LowGuestAsync(c, home);
            await LowTaskLogAsync(c, home);
            await TypingAsync(c, home);
            await BigTextAsync(c, home);
        }
        else if (PlatformInfo.IsTouch)
        {
            await SearchingAsync(c, home);
            await RowsAsync(c, home);
            Tall(c);
        }
    }

    /// <summary>화면을 띄운 채 글자를 키운다 — 최소 크기인 단추는 바깥이 그대로라 안의 글만 다시 놓여야 한다.</summary>
    private static async Task GrowAsync(CheckContext c, Page home)
    {
        await OpenAsync(c, 100, "hardware");
        c.Pump(600);
        ClickAt(c, SubTabs(c).Last());
        c.WaitFor(() => Visible<DialogFooter>(c).Any());
        TextScale.UserPercent = 130;
        c.Pump(500);
        c.Shot("room-grown");
        var cut = Visible<Button>(c).SelectMany(b => b.GetVisualDescendants().OfType<TextBlock>()).Where(t => t.IsEffectivelyVisible)
            .Where(t => t.TextLayout.Width > t.Bounds.Width + 1 || t.TextLayout.Height > t.Bounds.Height + 1).Select(t => t.Text).ToList();
        TextScale.UserPercent = 100;
        c.Check("띄운 채 글자 키우기", "단추의 글이 잘리지 않음", cut.Count == 0 ? "없음" : string.Join(", ", cut), cut.Count == 0);
        await HomeAsync(c, home);
    }

    // ---- 눕힌 휴대폰

    private static async Task LowAsync(CheckContext c, Page home)
    {
        var bad = new List<string>();
        var cut = new List<string>();
        foreach (var (width, height) in new[] { (568, 320), (860, 412), (740, 360) })
        {
            Turn(c, width, height);
            c.Shot($"room-low-guests-{width}");
            var chips = Visible<RadioButton>(c).Where(b => b.Classes.Contains("chip")).ToList();
            var search = Visible<TextBox>(c).First(b => b.PlaceholderText == L.T("Cluster_SearchHint"));
            if (!chips.All(IsWhole) || chips.Any(b => Top(b) != Top(search)) || search.Bounds.Width < 180) cut.Add($"{width}: 찾기 줄");
            if (height >= 360 && !IsWhole(Visible<Button>(c).First(b => b.Classes.Contains("row")))) cut.Add($"{width}: 첫 게스트");
        }

        c.Check("눕힌 첫 화면", "알릴 문제가 있어도 찾기와 칩은 한 줄이고 게스트 한 대가 다 보임", $"{c.Cluster.ProblemText} · 잘린 것 {(cut.Count == 0 ? "없음" : string.Join(", ", cut))}",
            c.Cluster.HasProblems && cut.Count == 0);
        Look("첫 화면", Visible<ScrollViewer>(c).First(s => s.IsVisualAncestorOf(Visible<Button>(c).First(b => b.Classes.Contains("row")))),
            () => Visible<Button>(c).Where(b => b.Classes.Contains("row")));
        await PageAsync("hardware", OpenHardwareAsync);
        await PageAsync("ha", () => OpenDatacenterAsync(c, "DcTab_Ha"));
        await PageAsync("tasks", () => OpenDatacenterAsync(c, "GuestTab_Tasks"));
        c.Check("눕힌 휴대폰의 목록", "단추와 안내가 목록과 함께 밀려 올라가고 줄이 둘 넘게 보임", bad.Count == 0 ? "모두" : string.Join(", ", bad), bad.Count == 0);

        // 눕힌 채 거른 것은 세워도 그대로이고, 단추는 다시 목록 위에 남는다
        await OpenHardwareAsync();
        c.WaitFor(() => Visible<ListBoxItem>(c).Any(x => x.DataContext is TableRow));
        var filter = Visible<TextBox>(c).First(b => b.PlaceholderText == L.T("TableTab_Filter"));
        Type(c, filter, "net0");
        (c.Window.Width, c.Window.Height) = (412, 860);
        c.Pump(700);
        c.Shot("room-low-upright");
        var rows = Visible<ListBoxItem>(c).Count(x => x.DataContext is TableRow);
        var outside = filter.IsEffectivelyVisible && filter.FindAncestorOfType<ListBox>() is null;
        c.Check("다시 세우기", "찾던 글과 거른 줄이 그대로이고 단추는 목록 밖에", $"'{filter.Text}' · 줄 {rows} · 밖 {outside}", filter.Text == "net0" && rows == 1 && outside);
        await HomeAsync(c, home);
        await LogAsync();

        // 로그 — 조건과 찾기가 한 줄이라 최신 줄까지 다 보이고, 돌려도 읽던 줄이 그대로다
        async Task LogAsync()
        {
            Turn(c, 740, 360);
            await NodeChecks.SetVersionAsync(c, "9.3.1"); // 조건이 가장 많다
            await OpenNodeAsync(c, "pve1", "NodeTab_Syslog");
            var log = LogOf(c);
            c.Shot("room-low-log");
            var last = Lines(log).Last();
            var room = View(log).Bounds.Height;
            ClickAt(c, Visible<Button>(c).First(b => LabelOf(b) == L.T("Tables_Conditions")));
            c.Pump(400);
            c.Shot("room-low-log-conditions");
            var fields = log.GetVisualDescendants().OfType<FieldFlow>().First();
            var shown = fields.Children.Where(x => x.IsVisible).ToList();
            var open = View(log).Bounds.Height;
            c.Check("눕힌 휴대폰의 로그", "조건·찾기와 함께 최신 줄까지 보이고(200 이상), 조건을 펼쳐도 다 보이며 로그가 남음",
                $"높이 {room:F0} · 마지막 줄 {last} · 펼친 칸 {shown.Count(IsWhole)}/{shown.Count} · 남은 높이 {open:F0}",
                room >= 200 && last == Count(log) - 1 && shown.Count == 4 && shown.All(IsWhole) && open >= 80);

            var shell = c.Window.GetVisualDescendants().OfType<AppShell>().First();
            Visible<ComboBox>(c).First(fields.IsVisualAncestorOf).SelectedIndex = 3; // 기간 고르기 — 날짜 칸이 더 나온다
            var program = Visible<TextBox>(c).First(b => b.PlaceholderText == L.T("Nh_LogProgram"));
            program.Focus();
            shell.ApplyKeyboardInset(200);
            c.Pump(500);
            c.Shot("room-low-log-program");
            var typing = IsWhole(program);
            shell.ApplyKeyboardInset(0);
            c.Pump(300);
            c.Shot("room-low-log-dates");
            c.Check("펼친 조건에 적기", "키보드가 떠도 적는 칸이 보임", $"{typing}", typing);
            await HomeAsync(c, home);
            await NodeChecks.SetVersionAsync(c, "9.0.10");

            await OpenNodeAsync(c, "pve1", "NodeTab_Syslog");
            log = LogOf(c);
            Turn(c, 412, 860);
            var follows = Lines(log).Last() == Count(log) - 1;
            View(log).Offset -= new Vector(0, 2500);
            c.Pump(500);
            var reading = Lines(log).First();
            Turn(c, 740, 360);
            var turned = Lines(log).First();
            c.Shot("room-low-log-reading");
            var button = Visible<Button>(c).First(b => LabelOf(b) == L.T("Tables_LogToEnd"));
            var whole = IsWhole(button);
            ClickAt(c, button);
            c.Pump(800);
            var end = Lines(log).Last() == Count(log) - 1;
            Turn(c, 412, 860);
            c.Check("로그를 보다가 돌리기", "맨 아래를 보면 계속 맨 아래, 위를 읽으면 그 줄 그대로, [맨 아래로]가 보이고 들음",
                $"따라감 {follows} · 읽던 줄 {reading} → {turned} · 단추 {whole} · 끝 {end}", follows && Math.Abs(reading - turned) <= 1 && whole && end);
            await HomeAsync(c, home);
        }

        async Task OpenHardwareAsync()
        {
            await OpenAsync(c, 100, "hardware");
            ClickAt(c, SubTabs(c).First()); // 앞에서 본 탭을 기억한다
        }

        async Task PageAsync(string name, Func<Task> open)
        {
            await open();
            c.WaitFor(() => Visible<ListBoxItem>(c).Any(x => x.DataContext is TableRow));
            c.Pump(400);
            var row = Visible<ListBoxItem>(c).First(x => x.DataContext is TableRow);
            Look(name, row.FindAncestorOfType<ScrollViewer>()!, () => Visible<ListBoxItem>(c).Where(x => x.DataContext is TableRow));
            await HomeAsync(c, home);
        }

        double Top(Control control) => control.TranslatePoint(default, c.Window)!.Value.Y;

        void Look(string name, ScrollViewer scroller, Func<IEnumerable<Control>> rows)
        {
            c.Shot($"room-low-{name}");
            scroller.Offset = new Vector(0, rows().First().TranslatePoint(default, scroller)!.Value.Y + scroller.Offset.Y);
            c.Pump(300);
            c.Shot($"room-low-{name}-scrolled");
            var whole = rows().Count(row => row.TranslatePoint(default, scroller)!.Value.Y >= -1
                                            && row.TranslatePoint(new Point(0, row.Bounds.Height), scroller)!.Value.Y <= scroller.Bounds.Height + 1);
            if (whole < 2) bad.Add($"{name}: 다 보이는 줄 {whole}, 목록 높이 {scroller.Bounds.Height:F0}");
        }
    }

    /// <summary>눕혀서 연 게스트 — 단추가 요약 카드 옆에 있어 밀지 않아도 누를 수 있고, 세우면 카드 아래로 간다.</summary>
    private static async Task LowGuestAsync(CheckContext c, Page home)
    {
        var bad = new List<string>();
        foreach (var vmid in new[] { 100, 200 })
        {
            Turn(c, 860, 412);
            await c.Wait(c.Cluster.OpenGuestCommand.ExecuteAsync(Guest(c, vmid)));
            c.WaitFor(() => Shows(c, "↓") && Visible<Button>(c).Any(b => b.Classes.Contains("copy")));
            foreach (var (width, height) in new[] { (860, 412), (740, 360), (412, 860) })
            {
                Turn(c, width, height);
                c.Shot($"room-low-guest-{vmid}-{width}");
                bad.AddRange(Visible<Button>(c).Where(b => b.Classes.Contains("tile") || LabelOf(b) == L.T("Console_Open")).Where(b => !IsWhole(b))
                    .Select(b => $"{vmid} {width}: {LabelOf(b)}"));
            }

            await HomeAsync(c, home);
        }

        c.Check("눕혀 연 게스트", "전원·콘솔 단추가 첫 화면에 다 보임", bad.Count == 0 ? "모두" : "안 보임 " + string.Join(", ", bad), bad.Count == 0);
    }

    /// <summary>눕혀 보는 작업 로그 — 상태가 로그 옆에 있어, [자세히]를 펼치거나 찾는 동안에도 로그가 남는다. 세우면 다시 로그 위다.</summary>
    private static async Task LowTaskLogAsync(CheckContext c, Page home)
    {
        var shell = c.Window.GetVisualDescendants().OfType<AppShell>().First();
        var task = c.Cluster.Tasks.First(t => t.IsFailed);
        var seen = new List<string>();
        var ok = true;
        c.Fake("tasklog_lines=60");
        foreach (var (width, height) in new[] { (860, 412), (740, 360) })
        {
            Turn(c, width, height);
            await c.Wait(AppServices.Navigator.PushAsync(new TaskLogViewModel(c.Session.Api, task)));
            var log = LogOf(c);
            c.Shot($"room-low-task-{width}");
            var room = View(log).Bounds.Height;
            ok &= room >= 200 && Lines(log).LastOrDefault() == Count(log) - 1;

            ClickAt(c, Visible<Button>(c).First(b => b.Name == "DetailsButton"));
            c.Pump(300);
            var number = TextBlocks(c).First(t => t.Text == task.Upid);
            number.BringIntoView();
            c.Pump(300);
            c.Shot($"room-low-task-details-{width}");
            var opened = View(log).Bounds.Height;
            ok &= opened >= 200 && IsWhole(number);

            var find = Visible<TextBox>(c).First(b => b.PlaceholderText == L.T("Tables_LogFind"));
            find.Focus();
            shell.ApplyKeyboardInset(200);
            c.Pump(500);
            Type(c, find, "line");
            c.Shot($"room-low-task-find-{width}");
            ok &= IsWhole(find) && Lines(log).Count >= 2;
            seen.Add($"{width}: {room:F0}, 펼치면 {opened:F0}, 찾는 동안 {Lines(log).Count}줄");
            shell.ApplyKeyboardInset(0);
            await HomeAsync(c, home);
        }

        c.Check("눕혀 보는 작업 로그", "로그가 200 이상이고 마지막 줄까지, [자세히]를 펼쳐도 그대로, 키보드가 떠도 찾기 칸과 두 줄 넘게",
            string.Join(" · ", seen), ok);

        await c.Wait(AppServices.Navigator.PushAsync(new TaskLogViewModel(c.Session.Api, task)));
        var turned = LogOf(c);
        Turn(c, 412, 860);
        c.Shot("room-low-task-upright");
        var status = TextBlocks(c).First(t => t.Text == StatusNames.Task(task.Status));
        var above = turned.TranslatePoint(default, status)!.Value.Y;
        c.Check("작업 로그를 세우기", "상태가 로그 위에, 로그는 폭을 채움", $"로그가 상태보다 {above:F0} 아래, 폭 {turned.Bounds.Width:F0}",
            above > 0 && turned.Bounds.Width > 380);
        c.Fake("tasklog_lines=3");
        await HomeAsync(c, home);
    }

    private static void Turn(CheckContext c, double width, double height)
    {
        (c.Window.Width, c.Window.Height) = (width, height);
        c.Pump(700);
    }

    private static LogView LogOf(CheckContext c)
    {
        c.WaitFor(() => Visible<LogView>(c).Any(v => v.Text.Length > 0));
        c.Pump(500);
        return Visible<LogView>(c).Single();
    }

    private static ScrollViewer View(LogView log) => log.GetVisualDescendants().OfType<ScrollViewer>().First(s => s.Content is ItemsControl);

    /// <summary>화면에 다 보이는 줄 번호.</summary>
    private static List<int> Lines(LogView log) =>
        log.GetVisualDescendants().OfType<LogLine>().Where(l => l.IsEffectivelyVisible && IsWhole(l)).Select(l => l.Index).Order().ToList();

    private static int Count(LogView log) => ((ItemsControl)View(log).Content!).ItemCount;

    /// <summary>눕힌 채 키보드가 올라오면 한두 줄만 남는다 — 그래도 적는 칸은 다 보이고, 세우면 적은 글이 남아 있다.</summary>
    private static async Task TypingAsync(CheckContext c, Page home)
    {
        var shell = c.Window.GetVisualDescendants().OfType<AppShell>().First();
        var hidden = new List<string>();
        var found = 0.0;
        var status = new Thickness(0, 24, 0, 0); // 상태 막대
        c.Nav.SafeAreaPadding = status;
        shell.ApplySafeArea(status);
        Turn(c, 740, 360);
        var search = Box("Cluster_SearchHint");
        TypeInto("첫 화면", search, "we");
        search.Focus();
        search.CaretIndex = 2;
        Turn(c, 412, 860);
        c.Window.KeyTextInput("b"); // 칸을 다시 누르지 않고 이어 적는다
        c.Pump(500);
        var rows = Visible<Button>(c).Count(b => b.Classes.Contains("row"));
        c.Check("찾다가 세우기", "이어 적은 글과 거른 줄", $"'{search.Text}' · 줄 {rows}", search.Text == "web" && rows == 1);
        search.Clear();
        c.Pump(300);

        Turn(c, 740, 360);
        await OpenAsync(c, 100, "hardware");
        ClickAt(c, SubTabs(c).First());
        c.WaitFor(() => Visible<ListBoxItem>(c).Any(x => x.DataContext is TableRow));
        TypeInto("표", Box("TableTab_Filter"), "net0");
        var filter = Box("TableTab_Filter");
        filter.Focus();
        c.Window.KeyPressQwerty(PhysicalKey.ArrowDown, RawInputModifiers.None);
        c.Pump(400);
        var opened = AppServices.Dialogs.IsSheetOpen;
        var stops = Enumerable.Range(0, 5).Select(_ =>
        {
            c.Window.KeyPressQwerty(PhysicalKey.Tab, RawInputModifiers.None);
            c.Pump(50);
            return c.Window.FocusManager!.GetFocusedElement()!.GetType().Name;
        }).ToList();
        c.Check("눕힌 표에서 Tab", "단추를 지나 목록의 줄까지", string.Join(" → ", stops), stops.Contains(nameof(ListBoxItem)));
        filter.Focus();
        Turn(c, 412, 860);
        var upright = filter.IsFocused;
        Turn(c, 740, 360);
        c.Check("표를 거르다가", "화살표에 줄이 열리지 않고, 돌려도 적던 칸 그대로", $"열림 {opened} · 세움 {upright} · 다시 눕힘 {filter.IsFocused}",
            !opened && upright && filter.IsFocused);
        await HomeAsync(c, home);
        await OpenAsync(c, 100, "firewall");
        ClickAt(c, SubTabs(c).Last());
        c.WaitFor(() => Visible<LogView>(c).Any(v => v.Text.Length > 0));
        TypeInto("로그", Box("Tables_LogFind"), "없는 글"); // 찾으면 그 줄이 보이게 밀린다
        await HomeAsync(c, home);
        Turn(c, 412, 860);
        c.Nav.SafeAreaPadding = default;
        shell.ApplySafeArea(default);
        c.Check("눕힌 채 적기", "키보드가 떠 있어도 적는 칸이 다 보이고 상태 막대에 가리지 않음", hidden.Count == 0 ? "모두" : string.Join(", ", hidden), hidden.Count == 0);
        c.Check("눕힌 채 찾기", "첫 화면에서 찾은 게스트의 이름이 키보드 위로 보임(40 이상)", $"{found:0}", found >= 40);

        TextBox Box(string key) => Visible<TextBox>(c).First(b => b.PlaceholderText == L.T(key));

        void TypeInto(string name, TextBox box, string text)
        {
            box.Focus();
            shell.ApplyKeyboardInset(200);
            c.Pump(500);
            Type(c, box, text);
            c.Pump(300);
            c.Shot($"room-typing-{name}");
            if (!IsWhole(box)) hidden.Add(name);
            var top = Visible<Control>(c).Where(x => x is TextBox or Button or TextBlock).Min(x => x.TranslatePoint(default, c.Window)!.Value.Y);
            if (top < status.Top) hidden.Add($"{name}의 맨 위 {top:0}");
            if (Visible<Button>(c).FirstOrDefault(b => b.Classes.Contains("row")) is { } row) found = c.Window.Height - 200 - row.TranslatePoint(default, c.Window)!.Value.Y;
            shell.ApplyKeyboardInset(0);
            c.Pump(300);
        }
    }

    // ---- 좁은 휴대폰과 큰 글자

    private static async Task BigTextAsync(CheckContext c, Page home)
    {
        var bad = new List<string>();
        (c.Window.Width, c.Window.Height) = (360, 740);
        TextScale.Device = PlatformInfo.MaxDeviceText;
        c.Pump(700);
        Look("첫 화면");
        foreach (var vmid in new[] { 100, 200 })
        {
            await c.Wait(c.Cluster.OpenGuestCommand.ExecuteAsync(Guest(c, vmid)));
            c.WaitFor(() => Shows(c, "↓"));
            c.Pump(800);
            Look($"상세 {vmid}");
            await HomeAsync(c, home);
        }

        await OpenAsync(c, 100, "summary");
        c.WaitFor(() => Shows(c, "2001:db8::21"));
        Look("요약");
        await HomeAsync(c, home);
        foreach (var (name, tab) in new[] { ("노드 요약", "GuestTab_Summary"), ("시간", "NodeTab_Time") })
        {
            await OpenNodeAsync(c, "pve1", tab);
            c.Pump(1000);
            Look(name);
            await HomeAsync(c, home);
        }

        TextScale.Device = 1;
        (c.Window.Width, c.Window.Height) = (412, 860);
        c.Pump(500);
        c.Check("360 폭에 큰 글자", "겹치거나 밖으로 나간 단추, 다 보이지 않는 글이 없음", bad.Count == 0 ? "없음" : string.Join(", ", bad), bad.Count == 0);

        void Look(string name)
        {
            c.Shot($"room-big-{name}");
            bad.AddRange(LayoutChecks.Cramped(c, 360).Distinct().Select(b => $"{name}: {b}"));
        }
    }

    // ---- 태블릿

    /// <summary>키보드가 뜬 태블릿 — 요약·상세를 접어 찾기 칸 아래에 결과가 보인다. 결과를 누르면 키보드가 내려간 뒤에 상세가 열린다.</summary>
    private static async Task SearchingAsync(CheckContext c, Page home)
    {
        var (width, height) = (c.Window.Width, c.Window.Height);
        var shell = c.Window.GetVisualDescendants().OfType<AppShell>().First();
        var guest = c.Main!.Guests.First(g => g.VmId == 100);
        var bad = new List<string>();
        foreach (var (w, h, keyboard) in new[] { (960, 600, 300), (1005, 600, 300), (1280, 800, 350), (690, 829, 330) })
        foreach (var selected in new[] { null, guest })
        {
            Turn(c, w, h);
            c.Main.SelectedGuest = selected;
            c.Pump(500);
            var grid = Visible<DataGrid>(c).First();
            var rows = RowsOver(keyboard);
            c.Shot($"room-tablet-{w}{(selected is null ? "" : "-detail")}");
            var top = TopOf(c, grid);
            Tap(c, Visible<DataGridRow>(c).MinBy(x => TopOf(c, x))!);
            var moved = TopOf(c, grid) - top;
            shell.ApplyKeyboardInset(0);
            c.Pump(500);
            var opened = Visible<GuestDetailPane>(c).Any();
            if (rows < 3 || moved != 0 || !opened) bad.Add($"{w}x{h}{(selected is null ? "" : " 상세")} {rows}줄, 누르면 {moved:0} 밀림, 내려가면 상세 {opened}");
        }

        c.Check("키보드가 뜬 태블릿에서 게스트 찾기", "찾기 칸과 결과 세 줄, 눌러도 밀리지 않고 키보드가 내려가면 상세", bad.Count == 0 ? "모두" : string.Join(" · ", bad), bad.Count == 0);

        Turn(c, 960, 600);
        var found = new List<int>();
        foreach (var tab in new[] { "NodeTab_Services", "GuestTab_Tasks" })
        {
            await OpenNodeAsync(c, "pve1", tab);
            c.WaitFor(() => Visible<DataGridRow>(c).Any());
            found.Add(RowsOver(300));
            c.Shot($"room-tablet-{tab}");
            shell.ApplyKeyboardInset(0);
            await HomeAsync(c, home);
        }

        c.Check("키보드가 뜬 작은 태블릿의 노드 창", "서비스와 작업 기록이 한 줄은 보임", string.Join(" · ", found), found.All(rows => rows > 0));
        c.Main.SelectedGuest = null;
        Turn(c, width, height);

        // 첫 칸(찾기·거르기)에 적는 동안 키보드 위로 다 보이는 줄
        int RowsOver(double keyboard)
        {
            var box = Visible<TextBox>(c).First();
            box.Focus();
            shell.ApplyKeyboardInset(keyboard);
            c.Pump(500);
            return IsOver(box) ? Visible<DataGridRow>(c).Count(IsOver) : 0;

            bool IsOver(Control control) => control.GetTransformedBounds() is { } shown && shown.Clip.Y <= TopOf(c, control) + 1
                && TopOf(c, control) + control.Bounds.Height <= Math.Min(shown.Clip.Bottom, c.Window.Height - keyboard) + 1;
        }
    }

    /// <summary>세로로 편 태블릿 — 목록 아래에 남는 자리를 그래프에 쓰고, 끌어서 정한 높이는 돌렸다 와도 그대로다.</summary>
    private static void Tall(CheckContext c)
    {
        Turn(c, 800, 1280);
        var datacenter = Visible<Button>(c).First(b => LabelOf(b) == L.T("MainWindow_Datacenter"));
        var named = datacenter.GetVisualDescendants().OfType<TextBlock>().Any(t => t.IsEffectivelyVisible && IsWhole(t));
        var same = Visible<IconLabel>(c).Where(tab => tab.Icon == IconAssist.GetIcon(datacenter)).Select(tab => tab.Text).ToList();
        c.Check("세로로 편 태블릿의 데이터센터 단추", "글자가 남고, 아래 탭과 그림이 다름",
            $"글자 {named} · 같은 그림 {(same.Count == 0 ? "없음" : string.Join(", ", same))}", named && same.Count == 0);

        var top = TopOf(c, Visible<DataGrid>(c).First());
        c.Main!.SelectedGuest = c.Main.Guests.First(g => g.VmId == 100);
        c.WaitFor(() => Visible<GraphLine>(c).Count() == 4);
        c.Pump(500);
        c.Shot("room-tall");
        var graphs = Visible<GraphLine>(c).Count(IsWhole);
        var rows = Visible<DataGridRow>(c).Count(IsWhole);
        var moved = TopOf(c, Visible<DataGrid>(c).First()) - top;

        var pane = Visible<GuestDetailPane>(c).Single();
        var handle = CenterOf(c, Visible<GridSplitter>(c).Single());
        c.Window.MouseDown(handle, MouseButton.Left);
        c.Window.MouseMove(handle - new Vector(0, 200));
        c.Window.MouseUp(handle - new Vector(0, 200), MouseButton.Left);
        c.Pump(300);
        var dragged = pane.Bounds.Height;
        Turn(c, 1280, 800);
        Turn(c, 800, 1280);
        c.Shot("room-tall-dragged");
        c.Check("세로로 편 태블릿의 상세", "그래프 네 장과 게스트가 모두 보이고 목록은 제자리, 끌어서 정한 높이는 그대로",
            $"그래프 {graphs} · 줄 {rows} · 밀림 {moved:0} · 끌어서 {dragged:0} → {pane.Bounds.Height:0}",
            graphs == 4 && rows == c.Main.Guests.Count && moved == 0 && Math.Abs(pane.Bounds.Height - dragged) < 2);
    }

    private static double TopOf(CheckContext c, Control control) => control.TranslatePoint(default, c.Window)!.Value.Y;

    /// <summary>고른 줄에 할 수 없는 작업의 까닭이 나와도 표가 밀리지 않는다 — 밀리면 두 번 두드릴 때 옆 줄이 열린다.</summary>
    private static async Task RowsAsync(CheckContext c, Page home)
    {
        await OpenNodeAsync(c, "pve1", "NodeTab_Services");
        c.WaitFor(() => Visible<DataGridRow>(c).Count() > 5);
        var grid = Visible<DataGrid>(c).First();
        var top = TopOf(c, grid);
        var moved = new List<string>();
        var reasons = new HashSet<string>();
        foreach (var row in Visible<DataGridRow>(c).Take(6).ToList())
        {
            Tap(c, row);
            c.Pump(700);
            if (Math.Abs(TopOf(c, grid) - top) > 1) moved.Add($"{TopOf(c, grid) - top:+0;-0}");
            reasons.UnionWith(TextBlocks(c).Select(t => t.Text ?? "").Where(t => t.Contains(L.T("Nh_ServiceNoStart"))));
        }

        c.Shot("room-rows");
        await LastRowAsync(grid);
        c.Check("줄 고르기", "까닭이 나와도 표는 제자리", $"까닭 {reasons.Count}가지, 밀린 것 {(moved.Count == 0 ? "없음" : string.Join(" ", moved))}", reasons.Count > 0 && moved.Count == 0);
        await HomeAsync(c, home);

        await OpenDatacenterAsync(c, "DcTab_Users");
        c.WaitFor(() => Visible<DataGridRow>(c).Count() > 2);
        var wrong = new List<string>();
        foreach (var name in Visible<DataGridRow>(c).Select(NameOf).Take(5).ToList())
        {
            DoubleTap(CenterOf(c, Visible<DataGridRow>(c).First(row => NameOf(row) == name)));
            c.WaitFor(() => AppServices.Dialogs.IsSheetOpen, 3000);
            if (!Shows(c, L.T("DcUsers_EditTitle", name))) wrong.Add(name);
            AppServices.Dialogs.HandleBack();
            c.Pump(400);
        }

        c.Check("두 번 두드리기", "두드린 사용자의 편집 창", wrong.Count == 0 ? "모두" : string.Join(", ", wrong), wrong.Count == 0);
        await HomeAsync(c, home);

        // 맨 아래 줄 — 까닭이 나오면 표가 줄지만, 두 번 두드리는 동안은 그대로 있고 그 뒤에도 보인다
        async Task LastRowAsync(DataGrid table)
        {
            var (width, height) = (c.Window.Width, c.Window.Height);
            Turn(c, 960, 600);
            var row = Last();
            var service = NameOf(row);
            DoubleTap(CenterOf(c, row));
            c.WaitFor(() => Visible<LogView>(c).Any(), 3000);
            var opened = Visible<LogView>(c).Any() && Shows(c, service);
            await BackAsync(c);

            row = Last();
            service = NameOf(row);
            var full = table.Bounds.Height;
            Tap(c, row);
            c.Pump(700);
            c.Shot("room-rows-last");
            var shrunk = full - table.Bounds.Height;
            var stays = Visible<DataGridRow>(c).Any(x => NameOf(x) == service && IsWhole(x));
            c.Check("맨 아래 줄", "두 번 두드리면 그 서비스의 로그가 열리고, 한 번 누르면 까닭이 나와도 그 줄이 보임",
                $"로그 {opened} · 표가 {shrunk:0} 줄어듦 · {service} 보임 {stays}", opened && shrunk > 0 && stays);
            Turn(c, width, height);

            DataGridRow Last()
            {
                table.SelectedItem = null;
                c.Pump(700);
                return Visible<DataGridRow>(c).Where(x => CenterOf(c, x).Y < TopOf(c, table) + table.Bounds.Height - 4).MaxBy(x => TopOf(c, x))!;
            }
        }

        void DoubleTap(Point at)
        {
            for (var tap = 0; tap < 2; tap++)
            {
                c.Window.TouchEnd(c.Window.TouchBegin(at, RawInputModifiers.None), at, RawInputModifiers.None);
                c.Pump(80);
            }
        }

        static string NameOf(DataGridRow row) => row.GetVisualDescendants().OfType<TextBlock>().First(t => !string.IsNullOrWhiteSpace(t.Text)).Text!;
    }
}
