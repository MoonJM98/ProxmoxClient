using Avalonia;
using Avalonia.Controls;
using Avalonia.VisualTree;
using ProxmoxClient.UI.Services;
using ProxmoxClient.UI.ViewModels;
using ProxmoxClient.UI.Views.Main;

namespace UiSnapshot.Checks;

/// <summary>
///     화면 검사 하나가 쓰는 것들. 검사는 이 폴더에 <c>이름Checks</c> 클래스(정적 RunAsync(CheckContext))로 두고
///     <c>--target check:이름</c> 으로 부른다 — Program.cs 를 고칠 필요가 없다.
/// </summary>
public sealed class CheckContext
{
    public required Window Window { get; init; }

    public required NavigationPage Nav { get; init; }

    public required ServerSession Session { get; init; }

    /// <summary>PC·태블릿 메인 화면(휴대폰이면 null).</summary>
    public MainViewModel? Main { get; init; }

    /// <summary>휴대폰 메인 화면(PC 는 목록 데이터만 같은 세션으로 읽은 것).</summary>
    public required ClusterViewModel Cluster { get; init; }

    public required bool Desktop { get; init; }

    public required int Port { get; init; }

    /// <summary>지금 화면을 저장한다.</summary>
    public required Action<string> Save { get; init; }

    /// <summary>지금 화면을 저장하고, 표의 머리글과 칸이 어긋나지 않았는지 본다.</summary>
    public void Shot(string name)
    {
        Save(name);
        foreach (var grid in Window.GetVisualDescendants().OfType<DataGrid>().Where(g => g.IsEffectivelyVisible))
        {
            var (headers, cells) = (LeftsOf<DataGridColumnHeader>(grid), LeftsOf<DataGridCell>(grid));
            if (cells.Count > 0 && !cells.All(headers.Contains))
                Check($"{name} 의 표", "머리글과 칸의 왼쪽이 같다", $"머리글 {string.Join(" ", headers)} · 칸 {string.Join(" ", cells)}", false);
        }
    }

    /// <summary>첫 줄의 보이는 열마다 그 왼쪽.</summary>
    private static List<double> LeftsOf<T>(DataGrid grid) where T : Control
    {
        return grid.GetVisualDescendants().OfType<T>().Where(x => x is { IsEffectivelyVisible: true, Bounds.Width: > 0 })
            .Select(x => x.TranslatePoint(default, grid)!.Value).GroupBy(at => Math.Round(at.Y)).OrderBy(row => row.Key)
            .Select(row => row.Select(at => Math.Round(at.X)).Order().ToList()).FirstOrDefault() ?? [];
    }

    /// <summary>이름 · 기대 · 결과 · 통과 여부 — 실패하면 검사 전체가 실패다.</summary>
    public required Action<string, string, string, bool> Check { get; init; }

    /// <summary>화면을 돌리며 기다린다(ms).</summary>
    public required Action<int> Pump { get; init; }

    public required Func<Task, Task> Wait { get; init; }

    public void WaitFor(Func<bool> condition, int ms = 8000)
    {
        var end = DateTime.UtcNow.AddMilliseconds(ms);
        while (!condition() && DateTime.UtcNow < end) Pump(50);
    }

    /// <summary>가짜 서버 동작 바꾸기 — 예: "power_fail=100". 다른 경로(/__fake/…)면 <paramref name="action" /> 으로.</summary>
    public void Fake(string query, string action = "set")
    {
        using var http = new HttpClient(new HttpClientHandler
        {
            ServerCertificateCustomValidationCallback = (_, _, _, _) => true
        });
        http.GetAsync($"https://127.0.0.1:{Port}/__fake/{action}?{query}").GetAwaiter().GetResult().EnsureSuccessStatusCode();
    }
}
