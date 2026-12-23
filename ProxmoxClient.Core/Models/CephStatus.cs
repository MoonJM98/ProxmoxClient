using System.Text.Json;

namespace ProxmoxClient.Core.Models;

/// <summary>Ceph 상태(ceph status) 가운데 화면에 보일 것.</summary>
public sealed record CephStatus
{
    /// <summary>HEALTH_OK · HEALTH_WARN · HEALTH_ERR.</summary>
    public string Health { get; private init; } = string.Empty;

    /// <summary>심각한 것부터. 음소거한 것도 들어 있다.</summary>
    public IReadOnlyList<CephCheck> Checks { get; private init; } = [];

    /// <summary>음소거하지 않은 경고의 문장.</summary>
    public IReadOnlyList<string> Warnings => [.. Checks.Where(check => !check.Muted).Select(check => check.Message)];

    public int Monitors { get; private init; }

    public int MonitorsInQuorum { get; private init; }

    public CephDaemons Managers { get; private init; }

    public CephDaemons MetadataServers { get; private init; }

    public int Osds { get; private init; }

    public int OsdsUp { get; private init; }

    public int OsdsIn { get; private init; }

    public long UsedBytes { get; private init; }

    public long TotalBytes { get; private init; }

    public int Pgs { get; private init; }

    /// <summary>상태 묶음마다 PG 수 — 나쁜 것부터, 없는 묶음은 뺀다.</summary>
    public IReadOnlyList<(CephPgLevel Level, int Count)> PgLevels { get; private init; } = [];

    /// <summary>1초에 읽고 쓰는 양과 횟수 — 서버는 아무 일도 없으면 보내지 않는다(0).</summary>
    public (long ReadBytes, long WriteBytes, long Reads, long Writes) Speed { get; private init; }

    public CephRecovery Recovery { get; private init; }

    public static CephStatus Parse(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        return new CephStatus
        {
            Health = Text(root, "health", "status"),
            Checks = ParseChecks(root),
            Monitors = Math.Max(Items(root, "monmap", "mons").Count, (int)Number("monmap", "num_mons")),
            MonitorsInQuorum = Items(root, "quorum_names").Count,
            Managers = new CephDaemons(
                Text(root, "mgrmap", "active_name").Length > 0 || IsOn(Find(root, "mgrmap", "available")) ? 1 : 0,
                Math.Max(Items(root, "mgrmap", "standbys").Count, (int)Number("mgrmap", "num_standbys"))),
            MetadataServers = new CephDaemons(
                Items(root, "fsmap", "by_rank").Count(mds => Text(mds, "status").StartsWith("up:active", StringComparison.Ordinal)),
                (int)Number("fsmap", "up:standby")),
            Osds = (int)Number("osdmap", "num_osds"),
            OsdsUp = (int)Number("osdmap", "num_up_osds"),
            OsdsIn = (int)Number("osdmap", "num_in_osds"),
            UsedBytes = Number("pgmap", "bytes_used"),
            TotalBytes = Number("pgmap", "bytes_total"),
            Pgs = (int)Number("pgmap", "num_pgs"),
            PgLevels =
            [
                .. Items(root, "pgmap", "pgs_by_state")
                    .GroupBy(state => PgLevelOf(Text(state, "state_name")), state => (int)NumberOf(Find(state, "count")))
                    .Select(group => (group.Key, group.Sum())).OrderByDescending(group => group.Key)
            ],
            Speed = (Number("pgmap", "read_bytes_sec"), Number("pgmap", "write_bytes_sec"),
                Number("pgmap", "read_op_per_sec"), Number("pgmap", "write_op_per_sec")),
            Recovery = new CephRecovery(Number("pgmap", "degraded_objects"), Number("pgmap", "misplaced_objects"),
                Number("pgmap", "unfound_objects"),
                new[] { "misplaced_total", "unfound_total", "degraded_total" }.Max(total => Number("pgmap", total)),
                Number("pgmap", "recovering_bytes_per_sec"))
        };

        long Number(params string[] path)
        {
            return NumberOf(Find(root, path));
        }
    }

    private static List<CephCheck> ParseChecks(JsonElement root)
    {
        if (Find(root, "health", "checks") is not { ValueKind: JsonValueKind.Object } checks) return [];

        return checks.EnumerateObject().Select(check => new CephCheck(check.Name, Text(check.Value, "severity"),
                Text(check.Value, "summary", "message") is { Length: > 0 } message ? message : check.Name,
                string.Join('\n', Items(check.Value, "detail").Select(line => Text(line, "message"))),
                IsOn(Find(check.Value, "muted")), BlockedBy(check.Value)))
            .OrderBy(check => check.Severity == "HEALTH_ERR" ? 0 : 1).ToList();
    }

    private static string BlockedBy(JsonElement check)
    {
        return Find(check, "blocks-restart") is { ValueKind: JsonValueKind.Object } types
            ? string.Join(',', types.EnumerateObject().Where(type => IsOn(type.Value)).Select(type => type.Name))
            : string.Empty;
    }

    /// <summary>PG 상태("active+clean+scrubbing")는 든 말 가운데 가장 나쁜 것으로 본다.</summary>
    private static CephPgLevel PgLevelOf(string state)
    {
        return state.Split('+').Max(part => part switch
        {
            "active" or "clean" => CephPgLevel.Clean,
            "degraded" or "undersized" => CephPgLevel.Warning,
            "down" or "incomplete" or "inconsistent" or "stale" or "backfill_toofull" or "backfill_unfound"
                or "recovery_toofull" or "recovery_unfound" or "snaptrim_error" => CephPgLevel.Critical,
            "activating" or "backfill_wait" or "backfilling" or "creating" or "deep" or "forced_backfill"
                or "forced_recovery" or "peered" or "peering" or "recovering" or "recovery_wait" or "remapped"
                or "repair" or "scrubbing" or "snaptrim" or "snaptrim_wait" => CephPgLevel.Busy,
            _ => CephPgLevel.Unknown
        });
    }

    private static JsonElement? Find(JsonElement element, params string[] path)
    {
        foreach (var name in path)
            if (element.ValueKind != JsonValueKind.Object || !element.TryGetProperty(name, out element))
                return null;
        return element;
    }

    private static List<JsonElement> Items(JsonElement element, params string[] path)
    {
        return Find(element, path) is { ValueKind: JsonValueKind.Array } items ? [.. items.EnumerateArray()] : [];
    }

    private static string Text(JsonElement element, params string[] path)
    {
        return Find(element, path) is { ValueKind: JsonValueKind.String } text ? text.GetString()! : string.Empty;
    }

    private static long NumberOf(JsonElement? value)
    {
        return value is { ValueKind: JsonValueKind.Number } number ? (long)number.GetDouble() : 0;
    }

    /// <summary>서버는 버전에 따라 true 나 1 을 준다.</summary>
    private static bool IsOn(JsonElement? value)
    {
        return value is { ValueKind: JsonValueKind.True } || NumberOf(value) != 0;
    }
}

/// <summary>Ceph 의 경고 하나.</summary>
/// <param name="Code">OSD_DOWN 같은 경고 이름.</param>
/// <param name="Severity">HEALTH_WARN · HEALTH_ERR.</param>
/// <param name="Details">어느 데몬·풀인지 한 줄에 하나씩.</param>
/// <param name="Muted">음소거한 경고 — 전체 상태에 들어가지 않는다.</param>
/// <param name="Blocks">이 경고가 있으면 서버가 순차 재시작을 거절하는 데몬 종류를 쉼표로(osd,mon,mgr,mds — 9.2+).</param>
public sealed record CephCheck(string Code, string Severity, string Message, string Details, bool Muted, string Blocks);

/// <summary>일하는 데몬과 대신할 준비가 된 데몬의 수.</summary>
public readonly record struct CephDaemons(int Active, int Standby);

/// <summary>데이터 묶음(PG)의 상태 — 뒤로 갈수록 나쁘다.</summary>
public enum CephPgLevel
{
    Unknown,
    Clean,
    Busy,
    Warning,
    Critical
}

/// <summary>복구 — 복제본이 모자라거나(Degraded) 옮겨야 하거나(Misplaced) 찾지 못한(Unfound) 객체의 수.</summary>
/// <param name="Total">복구가 끝나야 하는 객체 전체.</param>
public readonly record struct CephRecovery(long Degraded, long Misplaced, long Unfound, long Total, long BytesPerSecond)
{
    public bool IsNeeded => Degraded + Misplaced + Unfound > 0;

    /// <summary>끝난 비율(0~100).</summary>
    public double Percent => Total > 0 ? Math.Clamp(100.0 * (Total - Degraded - Misplaced - Unfound) / Total, 0, 100) : 0;
}
