namespace ProxmoxClient.Core.Models;

/// <summary>노드 작업 목록의 조건 — 서버가 거른다. 비워 둔 조건은 보지 않는다.</summary>
public sealed record TaskQuery
{
    /// <summary>all(모두) · archive(끝난 것) · active(실행 중).</summary>
    public string Source { get; init; } = "all";

    /// <summary>경고나 오류로 끝난 것만.</summary>
    public bool ErrorsOnly { get; init; }

    /// <summary>작업 유형(qmstart 등) — 정확히 같은 것만.</summary>
    public string? Type { get; init; }

    /// <summary>사용자 이름의 일부.</summary>
    public string? User { get; init; }

    /// <summary>이 게스트의 작업만.</summary>
    public int? VmId { get; init; }

    /// <summary>시작 시각(현지)이 이때부터.</summary>
    public DateTime? Since { get; init; }

    /// <summary>시작 시각(현지)이 이때까지.</summary>
    public DateTime? Until { get; init; }

    /// <summary>최근 것부터 이만큼.</summary>
    public int Limit { get; init; } = 100;

    public string ToQueryString()
    {
        var query = $"source={Source}&limit={Limit}";
        if (ErrorsOnly) query += "&errors=1";
        if (Type is not null) query += "&typefilter=" + Uri.EscapeDataString(Type);
        if (User is not null) query += "&userfilter=" + Uri.EscapeDataString(User);
        if (VmId is { } vmid) query += "&vmid=" + vmid;
        if (Since is { } since) query += "&since=" + Epoch(since);
        if (Until is { } until) query += "&until=" + Epoch(until);
        return query;
    }

    private static long Epoch(DateTime local)
    {
        return new DateTimeOffset(local).ToUnixTimeSeconds();
    }
}
