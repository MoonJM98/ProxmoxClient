using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using ProxmoxClient.Core.Models;
using ProxmoxClient.UI.Localization;
using ProxmoxClient.UI.Platform;
using ProxmoxClient.UI.Services;
using ProxmoxClient.UI.Views;
using ProxmoxClient.UI.Views.Controls;
using static UiSnapshot.Checks.Screen;

namespace UiSnapshot.Checks;

/// <summary>손가락으로 누르고 끌기 — 누르려는 줄이 밀리지 않고, 화면 키보드가 함부로 뜨거나 내려가지 않으며, 시트는 끌어내려 닫는다.</summary>
public static class TouchChecks
{
    public static async Task RunAsync(CheckContext c)
    {
        if (!PlatformInfo.IsTouch) return;

        c.WaitFor(() => Shows(c, "web-01"));
        c.Pump(500);
        if (!c.Desktop)
        {
            ClearSearch(c, "첫 화면", "Cluster_SearchHint");
            DragSheets(c);
            await SettleAsync(c);
            await SlowAsync(c);
        }

        await OpenAsync(c, 100, "hardware");
        ClickAt(c, SubTabs(c).First());
        c.WaitFor(() => Visible<TextBox>(c).Any(b => b.PlaceholderText == L.T("TableTab_Filter")));
        ClearSearch(c, "표", "TableTab_Filter");
        await BackAsync(c);
        await DatesAsync(c);
        if (c.Desktop) return;

        TurnSheet(c);
        Band(c);
    }

    /// <summary>찾는 말을 ×로 지우면 이어서 적을 수 있다. 적던 중이 아니면 칸을 잡지 않는다 — 잡으면 키보드가 뜬다.</summary>
    private static void ClearSearch(CheckContext c, string name, string hint)
    {
        var box = Visible<TextBox>(c).First(b => b.PlaceholderText == L.T(hint));
        Tap(c, box);
        c.Window.KeyTextInput("web");
        Erase();
        c.Check($"찾는 말 지우기 — {name}", "글이 지워지고 적던 칸 그대로", $"'{box.Text}' · 초점 {box.IsFocused}", string.IsNullOrEmpty(box.Text) && box.IsFocused);
        c.Window.KeyTextInput("web");
        c.Window.FocusManager!.Focus(null);
        Erase();
        var typing = c.Window.FocusManager.GetFocusedElement() is TextBox;
        c.Check($"적지 않을 때 찾는 말 지우기 — {name}", "글만 지워짐", $"'{box.Text}' · 글 적기 {typing}", string.IsNullOrEmpty(box.Text) && !typing);
        c.Window.FocusManager.Focus(null);
        c.Pump(300);

        void Erase()
        {
            c.Pump(400);
            Tap(c, box.GetVisualDescendants().OfType<Button>().Last(b => b.IsEffectivelyVisible));
        }
    }

    /// <summary>손잡이가 있는 시트는 끌어내려 닫는다 — 조금이면 제자리로, 내용을 끌면 그대로.</summary>
    private static void DragSheets(CheckContext c)
    {
        Try("정렬·필터", () => Click(c, "Phone_Filter"), () => Visible<RadioButton>(c).First());
        Try("게스트 메뉴", () => Click(c, "Phone_Menu"), () => Visible<Button>(c).First());

        void Try(string name, Action open, Func<Control> inside)
        {
            open();
            c.Pump(400);
            var card = AppServices.Dialogs.Sheet!.FindAncestorOfType<Border>()!;
            var top = card.TranslatePoint(new Point(card.Bounds.Width / 2, 12), c.Window)!.Value;
            Drag(c, top, 30);
            var little = AppServices.Dialogs.IsSheetOpen && card.RenderTransform is null;
            Drag(c, CenterOf(c, inside()), 120);
            var content = AppServices.Dialogs.IsSheetOpen;
            if (!content) open();
            var aside = Aside(card, top) && Two(card, top, CenterOf(c, inside()));
            c.Check($"시트가 끌리지 않는 것 — {name}", "제목을 옆으로 쓸거나 함께 닿은 다른 손가락이 움직임", aside ? "그대로" : "끌리거나 닫힘", aside);
            if (!AppServices.Dialogs.IsSheetOpen) open();
            var finger = Down(c, top, 90);
            c.Shot($"touch-sheet-{name}");
            c.Window.TouchEnd(finger, top + new Vector(0, 90));
            c.Pump(600);
            var closed = !AppServices.Dialogs.IsSheetOpen;
            c.Check($"시트 끌어내리기 — {name}", "제목을 조금 끌거나 내용을 끌면 그대로, 제목을 길게 끌면 닫힘", $"조금 {little} · 내용 {content} · 닫힘 {closed}", little && content && closed);
            if (!closed) AppServices.Dialogs.HandleBack();
            c.Pump(300);
        }

        bool Aside(Border card, Point top)
        {
            var finger = c.Window.TouchBegin(top);
            for (var i = 1; i <= 20; i++) c.Window.TouchMove(finger, top + new Vector(-9 * i, 3 * i));
            return Stays(card, () => c.Window.TouchEnd(finger, top + new Vector(-180, 60)));
        }

        bool Two(Border card, Point top, Point inside)
        {
            var (other, finger) = (c.Window.TouchBegin(inside), c.Window.TouchBegin(top));
            for (var i = 1; i <= 20; i++) c.Window.TouchMove(other, inside + new Vector(4 * i, 0));
            return Stays(card, () =>
            {
                c.Window.TouchEnd(other, inside + new Vector(80, 0));
                c.Window.TouchEnd(finger, top);
            });
        }

        bool Stays(Border card, Action let)
        {
            var still = card.RenderTransform is null;
            let();
            c.Pump(400);
            return still && AppServices.Dialogs.IsSheetOpen;
        }
    }

    /// <summary>게스트 상세의 메모·스냅숏은 늦게 온다 — 그 아래 줄은 처음 나온 자리에서 움직이지 않는다.</summary>
    private static async Task SettleAsync(CheckContext c)
    {
        var bad = new List<string>();
        foreach (var vmid in new[] { 100, 101, 200, 100 })
        {
            if (vmid == 200) c.Fake("guest_agent=many&guest_agent_ms=800"); // 마지막은 주소가 셋이고 조금 늦게 온다
            Hold(c, "GET /nodes/.*/(config|pending|snapshot)");
            Tap(c, Row(c, vmid));
            var places = new List<double>();
            for (var i = 0; i < 40; i++)
            {
                c.Pump(40);
                if (Graph(c) is { } y && (places.Count == 0 || Math.Abs(places[^1] - y) > 1)) places.Add(y);
                if (i == 10) Hold(c, string.Empty);
            }

            if (places.Count != 1) bad.Add($"{vmid}: {string.Join(" → ", places.Select(y => $"{y:0}"))}");
            await BackAsync(c);
        }

        c.Fake("guest_agent=on&guest_agent_ms=0");
        c.Check("게스트 상세의 [사용량 그래프] 줄", "처음 나온 자리에 그대로", bad.Count == 0 ? "그대로" : string.Join(", ", bad), bad.Count == 0);
    }

    /// <summary>서버가 답하지 않아도 아래쪽이 끝내 나온다.</summary>
    private static async Task SlowAsync(CheckContext c)
    {
        Hold(c, "GET /nodes/.*/snapshot");
        Tap(c, Row(c, 100));
        c.Pump(600);
        var early = Graph(c);
        c.Shot("touch-detail-waiting");
        c.WaitFor(() => Graph(c) is not null, 4000);
        c.Check("답이 늦는 게스트 상세", "읽는 동안은 감추고, 답이 없어도 2초쯤 뒤에는 보임", $"처음 {early is not null} → 나중 {Graph(c) is not null}", early is null && Graph(c) is not null);
        Hold(c, string.Empty);
        await BackAsync(c);
    }

    /// <summary>서버가 그 요청에 답하지 않고 붙들고 있다 — 비우면 답한다.</summary>
    private static void Hold(CheckContext c, string asked) => c.Fake("hold=" + Uri.EscapeDataString(asked));

    /// <summary>날짜 칸은 어디를 눌러도 달력이 열린다.</summary>
    private static async Task DatesAsync(CheckContext c)
    {
        await OpenAsync(c, 100, "tasks");
        if (!c.Desktop) Click(c, "Tables_Conditions");
        var period = Visible<ComboBox>(c).Last();
        period.SelectedIndex = period.ItemCount - 1;
        c.Pump(500);
        var date = Visible<CalendarDatePicker>(c).First();
        var at = date.TranslatePoint(new Point(date.Bounds.Width / 3, date.Bounds.Height / 2), c.Window)!.Value;
        c.Window.TouchEnd(c.Window.TouchBegin(at), at);
        c.Pump(500);
        c.Shot("touch-dates");
        var typing = c.Window.FocusManager!.GetFocusedElement() is TextBox;
        c.Check("날짜 칸 누르기", "키보드 대신 달력이 열림", $"달력 {date.IsDropDownOpen} · 글 적기 {typing}", date.IsDropDownOpen && !typing);
        Tap(c, c.Window.GetVisualDescendants().OfType<CalendarDayButton>().First(b => b.DataContext is DateTime day && day == DateTime.Today));
        c.Shot("touch-date-picked");
        typing = c.Window.FocusManager!.GetFocusedElement() is TextBox;
        c.Check("달력에서 날짜 고르기", "고른 날짜가 들어가고 키보드는 뜨지 않음", $"{date.SelectedDate?.ToString("d") ?? "빈칸"} · 글 적기 {typing}", date.SelectedDate == DateTime.Today && !typing);
        c.Window.TouchEnd(c.Window.TouchBegin(at), at);
        c.Pump(500);
        var calendar = c.Window.GetVisualDescendants().OfType<Calendar>().FirstOrDefault();
        var below = calendar?.TranslatePoint(default, date) ?? default;
        var arrow = date.GetVisualDescendants().OfType<Button>().Count(b => b.IsEffectivelyVisible);
        c.Shot("touch-date-again");
        c.Check("고른 날짜 바꾸기", "화살표 자리에 ×가 있어도 칸을 누르면 바로 아래에 달력이 열림", $"달력 {date.IsDropDownOpen} · 칸에서 {below.X:0},{below.Y:0}(칸 높이 {date.Bounds.Height:0}) · 화살표 {arrow}",
            date.IsDropDownOpen && Math.Abs(below.X) <= 8 && below.Y >= date.Bounds.Height - 1 && below.Y < date.Bounds.Height + 16 && arrow == 0);
        date.IsDropDownOpen = false;
        c.Pump(300);
        BusyPick(c, date);
        Tap(c, ((Panel)date.Parent!).Children.OfType<Button>().Single());
        c.Check("고른 날짜를 ×로 지우기", "그 날짜만 비고 달력은 닫힌 채", $"{date.SelectedDate?.ToString("d") ?? "빈칸"} · 달력 {date.IsDropDownOpen}", date.SelectedDate is null && !date.IsDropDownOpen);
        await BackAsync(c);
    }

    /// <summary>앱이 바쁘면 달력을 누르고 떼는 것이 한꺼번에 온다 — 그래도 고른 날짜가 남는다.</summary>
    private static void BusyPick(CheckContext c, CalendarDatePicker date)
    {
        var day = DateTime.Today.AddDays(-1);
        date.IsDropDownOpen = true;
        c.Pump(300);
        c.Window.GetVisualDescendants().OfType<Calendar>().First().SelectedDate = day;
        date.Focus();
        date.IsDropDownOpen = false;
        c.Pump(400);
        c.Check("바쁠 때 날짜 고르기", "고른 날짜가 남음", $"'{date.Text}' · {date.SelectedDate?.ToString("d") ?? "빈칸"}", date.SelectedDate == day);
    }

    /// <summary>눕힌 채 연 시트는 세우면 그만큼 높아진다.</summary>
    private static void TurnSheet(CheckContext c)
    {
        Turn(c, 860, 412);
        Click(c, "Phone_Filter");
        c.Pump(400);
        Turn(c, 412, 860);
        c.Shot("touch-sheet-turned");
        var scroll = Visible<ScrollViewer>(c).First();
        c.Check("시트를 연 채 세우기", "내용이 다 보임", $"{scroll.Viewport.Height:0} / {scroll.Extent.Height:0}", scroll.Viewport.Height >= scroll.Extent.Height - 1);
        AppServices.Dialogs.HandleBack();
        c.Pump(400);
    }

    /// <summary>눕히면 카메라 구멍을 피해 옆을 비운다 — 그 자리도 본문과 같은 색이다.</summary>
    private static void Band(CheckContext c)
    {
        var shell = c.Window.GetVisualDescendants().OfType<AppShell>().First();
        Turn(c, 860, 412);
        Inset(new Thickness(42, 24, 0, 16));
        c.Shot("touch-band");
        using var frame = c.Window.CaptureRenderedFrame()!;
        var (band, page) = (DisplayAudit.Background(frame, new Rect(4, 150, 30, 100)), DisplayAudit.Background(frame, new Rect(46, 150, 8, 100)));
        c.Check("눕힌 화면의 옆 띠", "본문과 같은 색", $"{band} · {page}", band == page);
        Inset(default);
        Turn(c, 412, 860);

        void Inset(Thickness safe)
        {
            c.Nav.SafeAreaPadding = safe;
            shell.ApplySafeArea(safe);
            c.Pump(500);
        }
    }

    private static Button Row(CheckContext c, int vmid) => Visible<Button>(c).First(b => b.Classes.Contains("row") && b.DataContext is PveResource guest && guest.VmId == vmid);

    private static double? Graph(CheckContext c) =>
        Visible<Button>(c).FirstOrDefault(b => LabelOf(b).Contains(L.T("Phone_UsageGraph")))?.TranslatePoint(default, c.Window)?.Y;

    private static void Turn(CheckContext c, double width, double height)
    {
        (c.Window.Width, c.Window.Height) = (width, height);
        c.Pump(700);
    }

    /// <summary>누른 채 아래로 끈다.</summary>
    private static IHeadlessTouchPointer Down(CheckContext c, Point at, double distance)
    {
        var finger = c.Window.TouchBegin(at);
        for (var y = 5d; y <= distance; y += 5)
        {
            c.Window.TouchMove(finger, at + new Vector(0, y));
            c.Pump(10);
        }

        return finger;
    }

    private static void Drag(CheckContext c, Point at, double distance)
    {
        var finger = Down(c, at, distance);
        c.Window.TouchEnd(finger, at + new Vector(0, distance));
        c.Pump(600);
    }
}
