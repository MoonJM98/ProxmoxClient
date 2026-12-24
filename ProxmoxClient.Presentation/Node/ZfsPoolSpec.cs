using ProxmoxClient.Core.Models;
using ProxmoxClient.Presentation.Shared;

namespace ProxmoxClient.Presentation.Node;

/// <summary>ZFS 풀 하나의 상태 — Avalonia 는 카드와 장치 나무로, WPF 는 글로 보인다.</summary>
public sealed class ZfsPoolSpec(Func<Task<ZfsPool>> loadPool) : TextSpec(async () => (Text(await loadPool()), string.Empty), null, string.Empty)
{
    public Func<Task<ZfsPool>> LoadPool { get; } = loadPool;

    /// <summary>상태 아래에 보일 것 — 값이 빈 것은 뺀다.</summary>
    public static IEnumerable<(string LabelKey, string Value)> Lines(ZfsPool pool)
    {
        return new[]
        {
            ("Nd_ZfsScan", pool.Scan), ("Nd_ZfsStatus", pool.Status), ("Nd_ZfsAction", pool.Action), ("Nd_ZfsDataErrors", pool.Errors)
        }.Where(line => line.Item2.Length > 0);
    }

    /// <summary>풀과 디스크의 상태 이름 — 모르는 말은 그대로 보인다.</summary>
    public static string StateName(string state)
    {
        return state switch
        {
            "ONLINE" => UiText.T("Status_Online"),
            "OFFLINE" => UiText.T("Status_Offline"),
            "DEGRADED" => UiText.T("Tables_State_degraded"),
            "FAULTED" => UiText.T("Tables_State_faulted"),
            "UNAVAIL" => UiText.T("Tables_State_unavail"),
            "SUSPENDED" => UiText.T("Nd_ZfsSuspended"),
            "REMOVED" => UiText.T("Nd_ZfsRemoved"),
            "AVAIL" => UiText.T("Nd_ZfsSpare"),
            "INUSE" => UiText.T("Nd_ZfsSpareInUse"),
            _ => state
        };
    }

    /// <summary>"읽기 0 · 쓰기 0 · 체크섬 12" — 서버가 세지 않는 것(여분 디스크)이면 빈칸.</summary>
    public static string Counts(ZfsDevice device)
    {
        return device.Errors is [var read, var write, var checksum] ? UiText.T("Nd_ZfsCounts", read, write, checksum) : string.Empty;
    }

    internal static string Text(ZfsPool pool)
    {
        var lines = Lines(pool).Prepend(("Table_State", pool.State)).Select(line => $"{UiText.T(line.Item1)}: {line.Item2}");
        var devices = pool.Devices.Select(device => new string(' ', device.Depth * 2) +
            string.Join("  ", new[] { device.Name, device.State, Counts(device), device.Message }.Where(part => part.Length > 0)));
        return string.Join('\n', lines.Append(string.Empty).Concat(devices));
    }
}
