using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using ProxmoxClient.Core.Models;
using ProxmoxClient.UI.Services;
using ProxmoxClient.UI.ViewModels;
using static UiSnapshot.Checks.Screen;

namespace UiSnapshot.Checks;

/// <summary>휴대폰 목록의 맨 위 — 당겨서 새로 고침, 길게 누르기, 누르기, 밀기가 서로 섞이지 않는다.</summary>
public static class PullChecks
{
    private static CheckContext _c = null!;
    private static int _refreshed;

    public static async Task RunAsync(CheckContext c)
    {
        if (c.Desktop) return;

        _c = c;
        c.Window.AddHandler(RefreshContainer.RefreshRequestedEvent, (_, _) => _refreshed++);
        c.Fake("extra_guests=30"); // 밀 수 있게 화면보다 길게
        await c.Wait(c.Cluster.RefreshAsync(false));
        c.Pump(500);

        Pull("게스트", Guest);
        c.Cluster.SectionIndex = 3;
        c.Pump(600);
        Pull("작업", () => Row<PveTask>());
        c.Cluster.SectionIndex = 0;
        c.Pump(600);

        Sideways();
        Hold("게스트", Guest);
        await SlipAsync();
        Scroll();
        SwipeBack();
        FindBox();

        await OpenDatacenterAsync(c, "ClusterLog_Tab");
        c.Pump(500);
        Pull("클러스터 로그(카드)", Card);
        Hold("클러스터 로그(카드)", Card);

        await BackAsync(c);
        c.Fake("down=" + Uri.EscapeDataString("GET /pools.*"));
        OpenTab(c, "DcTab_Pools");
        c.WaitFor(() => Shows(c, "HTTP 500"));
        Pull("읽지 못한 까닭", () => TextBlocks(c).First(t => t.Text?.Contains("HTTP 500") == true));
        c.Fake("down=");
    }

    private static Button Guest() => Row<PveResource>();

    private static Button Row<T>() => Visible<Button>(_c).First(b => b.Classes.Contains("row") && b.DataContext is T);

    private static ListBoxItem Card() => Visible<ListBoxItem>(_c).First(item => item.FindAncestorOfType<RefreshContainer>() is not null);

    /// <summary>손가락을 대고 차례로 옮긴 뒤 뗀다 — 걸음마다 타이머(길게 누르기)도 돈다. 뜬 메뉴(시트)는 닫는다.</summary>
    /// <returns>메뉴가 떼기 전에 떴는가, 뗀 뒤에 떠 있는가 — 카드는 그냥 눌러도 같은 시트가 열린다.</returns>
    private static (bool Held, bool Menu) Drag(Point at, params IEnumerable<Vector> steps)
    {
        var finger = _c.Window.TouchBegin(at, RawInputModifiers.None);
        foreach (var (i, step) in steps.Index())
        {
            at += step;
            _c.Window.TouchMove(finger, at, RawInputModifiers.None);
            if (i > 1) TablesChecks.RunTimers(_c, 30); // 처음부터 쉬면 느린 컴퓨터에서는 정말로 길게 누른 것이 된다
        }

        var held = AppServices.Dialogs.Sheet is not null;
        _c.Window.TouchEnd(finger, at, RawInputModifiers.None);
        TablesChecks.RunTimers(_c, 700); // 다음 누르기와 더블탭으로 묶이지 않게
        var menu = AppServices.Dialogs.Sheet is not null;
        if (menu) AppServices.Dialogs.HandleBack();
        _c.Pump(300);
        return (held, menu);
    }

    private static IEnumerable<Vector> Steps(double x, double y, int count) => Enumerable.Repeat(new Vector(x, y), count);

    /// <summary>천천히 끌어내린다 — 짧으면 아무 일도 없고, 길면 새로 고친다.</summary>
    private static void Pull(string list, Func<Control> row)
    {
        var before = _refreshed;
        var menu = Drag(CenterOf(_c, row()), Steps(0, 2, 25)).Menu;
        var afterShort = _refreshed - before;
        menu |= Drag(CenterOf(_c, row()), Steps(0, 2, 60)).Menu;
        _c.Check($"천천히 당기기 — {list}", "메뉴가 뜨지 않고, 길게 당겼을 때만 한 번 새로 고침", $"메뉴 {menu}, 새로 고침 {afterShort} → {_refreshed - before}번",
            !menu && afterShort == 0 && _refreshed - before == 1);
    }

    /// <summary>옆으로 움직이는 손가락도 길게 누르는 것이 아니다.</summary>
    private static void Sideways()
    {
        var menu = Drag(CenterOf(_c, Guest()), Steps(-2, 0.2, 40)).Menu;
        _c.Check("옆으로 끌기", "메뉴가 뜨지 않음", $"메뉴 {menu}", !menu);
    }

    /// <summary>길게 누르는 손가락은 조금 흔들린다.</summary>
    private static void Hold(string list, Func<Control> row)
    {
        var page = _c.Nav.CurrentPage;
        var before = _refreshed;
        var (held, menu) = Drag(CenterOf(_c, row()), [new Vector(0, 2), new Vector(1, -1), .. Steps(0, 0, 25)]);
        _c.Check($"흔들리며 길게 누르기 — {list}", "메뉴가 열리고, 떼도 다른 일은 없음", $"메뉴 {held} → {menu}, 같은 화면 {_c.Nav.CurrentPage == page}, 새로 고침 {_refreshed - before}번",
            held && menu && _c.Nav.CurrentPage == page && _refreshed == before);
    }

    /// <summary>누르다 조금 미끄러져도 누른 것이다.</summary>
    private static async Task SlipAsync()
    {
        Drag(CenterOf(_c, Guest()), new Vector(0, 2));
        var opened = _c.Nav.CurrentPage?.DataContext is GuestDetailViewModel;
        _c.Check("2px 미끄러진 누르기", "게스트 상세가 열림", $"{_c.Nav.CurrentPage?.DataContext?.GetType().Name}", opened);
        if (opened) await BackAsync(_c);
    }

    /// <summary>살짝 내려갔다 위로 미는 손가락은 목록을 움직인다.</summary>
    private static void Scroll()
    {
        var list = Guest().FindAncestorOfType<ScrollViewer>()!;
        var menu = Drag(CenterOf(_c, Guest()) + new Vector(0, 200), [new Vector(0, 2), .. Steps(0, -10, 25)]).Menu;
        var offset = list.Offset.Y;
        list.Offset = default;
        _c.Pump(500);
        _c.Check("살짝 내려갔다 위로 밀기", "메뉴가 뜨지 않고 목록이 움직임", $"메뉴 {menu}, {offset:0}px", !menu && offset > 100);
    }

    private static void SwipeBack()
    {
        Drag(new Point(5, CenterOf(_c, Guest()).Y), Steps(12, 0, 12));
        var asked = AppServices.Dialogs.Current is not null;
        if (asked) AppServices.Dialogs.HandleBack();
        _c.Pump(500);
        _c.Check("왼쪽 끝에서 밀기", "뒤로 가기 — 로그아웃할지 물음", $"물음 {asked}", asked);
    }

    /// <summary>눕힌 화면에서는 검색 칸도 목록 안에 있다 — 빨리 당겨도 글자 칸이 손가락을 붙들지 않는다.</summary>
    private static void FindBox()
    {
        (_c.Window.Width, _c.Window.Height) = (860, 412);
        _c.Pump(700);
        var box = Visible<TextBox>(_c).First(x => x.FindAncestorOfType<RefreshContainer>() is not null);
        var before = _refreshed;
        Drag(CenterOf(_c, box), [new Vector(0, 6), new Vector(0, 16), .. Steps(0, 8, 18)]);
        _c.Check("눕힌 화면의 검색 칸에서 빨리 당기기", "한 번 새로 고치고, 적기 시작하지 않음", $"새로 고침 {_refreshed - before}번, 초점 {box.IsFocused}",
            _refreshed - before == 1 && !box.IsFocused);
        (_c.Window.Width, _c.Window.Height) = (412, 860);
        _c.Pump(700);
    }
}
