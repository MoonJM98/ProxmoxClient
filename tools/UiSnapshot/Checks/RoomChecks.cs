using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using ProxmoxClient.Presentation.Shared;
using ProxmoxClient.UI.Localization;
using ProxmoxClient.UI.Platform;
using ProxmoxClient.UI.Services;
using ProxmoxClient.UI.Views;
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
            await TypingAsync(c, home);
            await BigTextAsync(c, home);
        }
        else if (PlatformInfo.IsTouch) await RowsAsync(c, home);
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
        (c.Window.Width, c.Window.Height) = (740, 360);
        c.Pump(700);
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

        // 로그 — 조건을 다 펼쳐도 끝까지 볼 수 있고, 밀어 올리면 로그가 화면을 채운다
        async Task LogAsync()
        {
            (c.Window.Width, c.Window.Height) = (740, 360);
            await OpenNodeAsync(c, "pve1", "GuestTab_Firewall");
            c.WaitFor(() => SubTabs(c).Any());
            ClickAt(c, SubTabs(c).Last());
            c.WaitFor(() => Visible<LogView>(c).Any(v => v.Text.Length > 0));
            c.Pump(500);
            var log = Visible<LogView>(c).Single();
            var lines = log.GetVisualDescendants().OfType<ScrollViewer>().First(s => s.Bounds.Height > 0 && s.FindAncestorOfType<TextBox>() is null);
            ClickAt(c, Visible<Button>(c).First(b => LabelOf(b) == L.T("Tables_Conditions")));
            c.Pump(400);
            c.Shot("room-low-log");
            var page = log.FindAncestorOfType<ScrollViewer>()!;
            page.ScrollToEnd();
            c.Pump(400);
            c.Shot("room-low-log-scrolled");
            var top = lines.TranslatePoint(default, c.Window)!.Value.Y;
            var low = $"{lines.Bounds.Height:F0} · 화면 안 {top >= 0 && top + lines.Bounds.Height <= 360}";
            var fits = lines.Bounds.Height >= 130 && top >= 0 && top + lines.Bounds.Height <= 360;
            (c.Window.Width, c.Window.Height) = (412, 860);
            c.Pump(700);
            c.Shot("room-low-log-upright");
            var upright = log.FindAncestorOfType<ScrollViewer>() is null && lines.TranslatePoint(new Point(0, lines.Bounds.Height), c.Window)!.Value.Y <= 860;
            c.Check("눕힌 휴대폰의 로그", "조건을 펼친 채 밀어 올리면 로그가 화면을 채우고(130 이상), 세우면 처음 모양",
                $"{low} · 세움 {upright}", fits && upright);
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

    /// <summary>눕힌 채 키보드가 올라오면 한두 줄만 남는다 — 그래도 적는 칸은 다 보이고, 세우면 적은 글이 남아 있다.</summary>
    private static async Task TypingAsync(CheckContext c, Page home)
    {
        var shell = c.Window.GetVisualDescendants().OfType<AppShell>().First();
        var hidden = new List<string>();
        Turn(740, 360);
        var search = Box("Cluster_SearchHint");
        TypeInto("첫 화면", search, "web");
        Turn(412, 860);
        var rows = Visible<Button>(c).Count(b => b.Classes.Contains("row"));
        c.Check("찾다가 세우기", "찾던 글과 거른 줄이 그대로", $"'{search.Text}' · 줄 {rows}", search.Text == "web" && rows == 1);
        search.Clear();
        c.Pump(300);

        Turn(740, 360);
        await OpenAsync(c, 100, "hardware");
        ClickAt(c, SubTabs(c).First());
        c.WaitFor(() => Visible<ListBoxItem>(c).Any(x => x.DataContext is TableRow));
        TypeInto("표", Box("TableTab_Filter"), "net0");
        await HomeAsync(c, home);
        await OpenAsync(c, 100, "firewall");
        ClickAt(c, SubTabs(c).Last());
        c.WaitFor(() => Visible<LogView>(c).Any(v => v.Text.Length > 0));
        TypeInto("로그", Box("Tables_LogFind"), "없는 글"); // 찾으면 그 줄이 보이게 밀린다
        await HomeAsync(c, home);
        Turn(412, 860);
        c.Check("눕힌 채 적기", "키보드가 떠 있어도 적는 칸이 다 보임", hidden.Count == 0 ? "모두" : string.Join(", ", hidden), hidden.Count == 0);

        void Turn(double width, double height)
        {
            (c.Window.Width, c.Window.Height) = (width, height);
            c.Pump(700);
        }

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

    // ---- 태블릿의 줄

    /// <summary>고른 줄에 할 수 없는 작업의 까닭이 나와도 표가 밀리지 않는다 — 밀리면 두 번 두드릴 때 옆 줄이 열린다.</summary>
    private static async Task RowsAsync(CheckContext c, Page home)
    {
        await OpenNodeAsync(c, "pve1", "NodeTab_Services");
        c.WaitFor(() => Visible<DataGridRow>(c).Count() > 5);
        var grid = Visible<DataGrid>(c).First();
        var top = Top(grid);
        var moved = new List<string>();
        var reasons = new HashSet<string>();
        foreach (var row in Visible<DataGridRow>(c).Take(6).ToList())
        {
            Tap(c, row);
            c.Pump(300);
            if (Math.Abs(Top(grid) - top) > 1) moved.Add($"{Top(grid) - top:+0;-0}");
            reasons.UnionWith(TextBlocks(c).Select(t => t.Text ?? "").Where(t => t.Contains(L.T("Nh_ServiceNoStart"))));
        }

        c.Shot("room-rows");
        c.Check("줄 고르기", "까닭이 나와도 표는 제자리", $"까닭 {reasons.Count}가지, 밀린 것 {(moved.Count == 0 ? "없음" : string.Join(" ", moved))}", reasons.Count > 0 && moved.Count == 0);
        await HomeAsync(c, home);

        await OpenDatacenterAsync(c, "DcTab_Users");
        c.WaitFor(() => Visible<DataGridRow>(c).Count() > 2);
        var wrong = new List<string>();
        foreach (var name in Visible<DataGridRow>(c).Select(NameOf).Take(5).ToList())
        {
            var at = CenterOf(c, Visible<DataGridRow>(c).First(row => NameOf(row) == name));
            for (var tap = 0; tap < 2; tap++)
            {
                c.Window.TouchEnd(c.Window.TouchBegin(at, RawInputModifiers.None), at, RawInputModifiers.None);
                c.Pump(80);
            }

            c.WaitFor(() => AppServices.Dialogs.IsSheetOpen, 3000);
            if (!Shows(c, L.T("DcUsers_EditTitle", name))) wrong.Add(name);
            AppServices.Dialogs.HandleBack();
            c.Pump(400);
        }

        c.Check("두 번 두드리기", "두드린 사용자의 편집 창", wrong.Count == 0 ? "모두" : string.Join(", ", wrong), wrong.Count == 0);
        await HomeAsync(c, home);

        double Top(Control control) => control.TranslatePoint(default, c.Window)!.Value.Y;
        static string NameOf(DataGridRow row) => row.GetVisualDescendants().OfType<TextBlock>().First(t => !string.IsNullOrWhiteSpace(t.Text)).Text!;
    }
}
