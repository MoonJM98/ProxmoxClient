using System.Globalization;
using ProxmoxClient.Core.Models;

namespace ProxmoxClient.Presentation.Shared;

public enum GraphValueUnit
{
    Percent,
    Bytes,
    BytesPerSecond
}

/// <summary>그래프의 선 하나 — 값이 없는 때는 null 이라 선이 끊긴다.</summary>
/// <param name="IsLimit">전체 용량처럼 견주어 보는 선이라 눈에 덜 띄게 그린다.</param>
public sealed record UsageLine(string Name, IReadOnlyList<double?> Values, bool IsLimit = false);

/// <summary>사용량 그래프 한 장 — 단위가 같은 선만 담아 축은 하나다.</summary>
public sealed record UsageGraph(string Title, GraphValueUnit Unit, IReadOnlyList<UsageLine> Lines);

/// <summary>한 기간의 사용량 기록(rrddata) — 단위마다 그래프 한 장으로 나눈다.</summary>
public sealed class UsageHistory
{
    /// <summary>게스트·노드 — CPU · 메모리 · 네트워크 · 디스크.</summary>
    public UsageHistory(string timeframe, IReadOnlyList<RrdSample> samples)
        : this(timeframe, samples.Select(s => s.TimeUnix), MachineGraphs(samples))
    {
    }

    /// <summary>저장소 — 쓴 용량과 전체 용량.</summary>
    /// <param name="rows">time·used·total(바이트)</param>
    public UsageHistory(string timeframe, IReadOnlyList<IReadOnlyDictionary<string, string>> rows)
        : this(timeframe, rows.Select(row => (long)(Number(row, "time") ?? 0)),
        [
            new UsageGraph(UiText.T("St_CapacityHistory"), GraphValueUnit.Bytes,
            [
                new UsageLine(UiText.T("Gs_GraphUsed"), rows.Select(row => Number(row, "used")).ToList()),
                new UsageLine(UiText.T("Gs_GraphTotal"), rows.Select(row => Number(row, "total")).ToList(), IsLimit: true)
            ])
        ])
    {
    }

    private UsageHistory(string timeframe, IEnumerable<long> unixTimes, IEnumerable<UsageGraph> graphs)
    {
        Graphs = graphs.Where(graph => graph.Lines.Any(line => line.Values.Any(value => value is not null))).ToList();
        Times = unixTimes.Select(time => time > 0 ? DateTimeOffset.FromUnixTimeSeconds(time).LocalDateTime : (DateTime?)null).ToList();
        var known = Times.OfType<DateTime>().ToList();
        var format = timeframe switch { "hour" or "day" => "HH:mm", "year" => "yy/MM", _ => "MM/dd" };
        TimeLabels = known.Count < 2
            ? []
            : new[] { known[0], known[known.Count / 2], known[^1] }.Select(t => t.ToString(format, CultureInfo.InvariantCulture)).ToList();
    }

    private static UsageGraph[] MachineGraphs(IReadOnlyList<RrdSample> samples)
    {
        return
        [
            new("CPU", GraphValueUnit.Percent, [Line("CPU", s => s.Cpu * 100)]),
            new(UiText.T("MainWindow_19"), GraphValueUnit.Bytes,
            [
                Line(UiText.T("Gs_GraphUsed"), s => s.Mem),
                // 꺼져 있던 때는 전체 용량만 남아 있다 — 쓴 값이 있을 때만 함께 그린다
                Line(UiText.T("Gs_GraphTotal"), s => s.Mem is null ? null : s.MaxMem, isLimit: true)
            ]),
            new(UiText.T("Graph_Network"), GraphValueUnit.BytesPerSecond,
                [Line(UiText.T("Gs_GraphReceived"), s => s.NetIn), Line(UiText.T("Gs_GraphSent"), s => s.NetOut)]),
            new(UiText.T("Graph_DiskIo"), GraphValueUnit.BytesPerSecond,
                [Line(UiText.T("Gs_GraphRead"), s => s.DiskRead), Line(UiText.T("Gs_GraphWritten"), s => s.DiskWrite)])
        ];

        UsageLine Line(string name, Func<RrdSample, double?> value, bool isLimit = false) =>
            new(name, samples.Select(value).ToList(), isLimit);
    }

    private static double? Number(IReadOnlyDictionary<string, string> row, string key)
    {
        return double.TryParse(row.GetValueOrDefault(key), NumberStyles.Float, CultureInfo.InvariantCulture, out var value) ? value : null;
    }

    /// <summary>값이 있는 그래프만 — 노드에는 디스크 IO 가 없다.</summary>
    public IReadOnlyList<UsageGraph> Graphs { get; }

    public IReadOnlyList<DateTime?> Times { get; }

    /// <summary>가로축의 처음 · 가운데 · 끝.</summary>
    public IReadOnlyList<string> TimeLabels { get; }
}
