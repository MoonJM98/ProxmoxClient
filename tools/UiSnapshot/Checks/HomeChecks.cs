using Avalonia;
using Avalonia.Controls;
using Avalonia.VisualTree;
using ProxmoxClient.Core.Models;
using static UiSnapshot.Checks.Screen;

namespace UiSnapshot.Checks;

/// <summary>메인 목록과 클러스터 상태 — 긴 목록에서 보던 자리.</summary>
public static class HomeChecks
{
    private const int TasksSection = 3;
    private static CheckContext _c = null!;

    public static async Task RunAsync(CheckContext c)
    {
        _c = c;
        c.Fake("extra_guests=60");
        if (!c.Desktop)
        {
            await RefreshAsync();
            await ReturnsToPlaceAsync();
        }

        c.Fake("bulk=0", "main2");
    }

    private static async Task RefreshAsync()
    {
        await _c.Wait(_c.Cluster.RefreshAsync(false));
        _c.Pump(400);
    }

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

    /// <summary>보이는 탭의 목록.</summary>
    private static ScrollViewer List => Visible<ScrollViewer>(_c).First(s => s.FindAncestorOfType<RefreshContainer>() is not null);

    /// <summary>목록의 줄 — 위부터.</summary>
    private static IEnumerable<Button> Rows =>
        Visible<Button>(_c).Where(b => b.Classes.Contains("row") && b.DataContext is PveResource or PveTask).OrderBy(Top);

    private static double Top(Control control) => control.TranslatePoint(default, _c.Window)!.Value.Y;
}
