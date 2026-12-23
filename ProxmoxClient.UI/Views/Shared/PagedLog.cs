namespace ProxmoxClient.UI.Views.Shared;

/// <summary>줄 번호로 나눠 주는 로그(방화벽·서비스) — 이어 읽을 자리도 줄 번호다.</summary>
internal static class PagedLog
{
    private const int PageLines = 500;
    private const int FilteredPageLines = 5000; // 걸러 보면 남는 줄이 적다 — 서버는 청할 때마다 파일을 처음부터 센다

    /// <param name="lines">몇째 줄(0부터)에서 몇 줄 — 그 줄과 전체 줄 수를 돌려준다.</param>
    /// <param name="shows">보일 줄. 없으면 모두.</param>
    public static async Task<LogPage> ReadAsync(LogQuery query, Func<int, int, Task<(IReadOnlyList<string> Lines, int Total)>> lines,
        Func<string, bool>? shows = null)
    {
        if (query.Before is { } before)
        {
            var end = int.Parse(before);
            var from = Math.Max(0, end - (shows is null ? PageLines : FilteredPageLines));
            return Page((await lines(from, end - from)).Lines, from, null);
        }

        if (query.After is { } after)
        {
            var from = int.Parse(after);
            var (added, count) = await lines(from, PageLines);
            if (count >= from) return Page(added, 0, from + added.Count);
        }

        // 처음이거나, 로그 파일을 돌려 써 줄이 줄었다
        var start = Math.Max(0, (await lines(0, 1)).Total - PageLines);
        var (latest, _) = await lines(start, PageLines + 100); // 그 사이 늘어난 줄까지
        return Page(latest, start, start + latest.Count) with { Restarted = query.After is not null };

        LogPage Page(IReadOnlyList<string> read, int from, int? next) => new(
            read.Where(line => shows?.Invoke(line) ?? true).Select(line => new LogText(line)).ToList(),
            from > 0 ? from.ToString() : null, next?.ToString());
    }
}
