namespace ProxmoxClient.Core.Models;

/// <summary>노드 시스템 저널에서 읽을 부분 — 비워 둔 조건은 보지 않는다.</summary>
public sealed record JournalQuery
{
    /// <summary>마지막 몇 줄. 기간이나 <see cref="After" /> 를 주면 서버가 함께 받지 않아 보내지 않는다.</summary>
    public int Lines { get; init; } = 500;

    /// <summary>이 자리(커서) 다음 줄부터 — 새로 쌓인 줄을 이어 받는다.</summary>
    public string? After { get; init; }

    /// <summary>이 자리 앞의 줄 — 더 옛 줄을 읽는다.</summary>
    public string? Before { get; init; }

    public DateTime? Since { get; init; }

    public DateTime? Until { get; init; }

    /// <summary>0(가장 심각)~7 — 이 심각도와 더 심각한 것만.</summary>
    public string? Priority { get; init; }

    /// <summary>systemd 유닛(.service 는 빼도 된다).</summary>
    public string? Unit { get; init; }

    /// <summary>기록한 프로그램 이름 — pve* 처럼 적을 수 있다.</summary>
    public string? Program { get; init; }

    public bool Kernel { get; init; }

    /// <summary>로그에 있는 유닛 이름도 함께 받는다.</summary>
    public bool WithUnits { get; init; }

    /// <param name="structured">줄을 나눈 값으로 받는다 — 심각도·유닛 같은 조건도 이때만 보낸다.</param>
    public string ToQueryString(bool structured)
    {
        var form = new List<string>();
        if (Since is null && Until is null && After is null) Add("lastentries", Lines.ToString());
        if (After is not null) Add("startcursor", After);
        if (Before is not null) Add("endcursor", Before);
        if (Since is { } since) Add("since", Epoch(since));
        if (Until is { } until) Add("until", Epoch(until));
        if (structured)
        {
            Add("structured", "1");
            if (Priority is { Length: > 0 }) Add("priority", Priority);
            if (Unit is { Length: > 0 }) Add("unit", Unit);
            if (Program is { Length: > 0 }) Add("service", Program);
            if (Kernel) Add("kernel", "1");
            if (WithUnits) Add("units", "1");
        }

        return string.Join('&', form);

        void Add(string key, string value) => form.Add($"{key}={Uri.EscapeDataString(value)}");
        static string Epoch(DateTime local) => new DateTimeOffset(local).ToUnixTimeSeconds().ToString();
    }
}

/// <summary>저널의 한 줄.</summary>
/// <param name="Priority">0(가장 심각)~7. 9.3 전 서버는 알려 주지 않는다.</param>
public sealed record JournalEntry(string Text, int? Priority = null);

/// <summary>저널의 일부와 그 앞뒤를 이어 읽을 자리(읽은 줄이 없으면 null).</summary>
public sealed record JournalPage(IReadOnlyList<JournalEntry> Entries, string? First, string? Last, IReadOnlyList<string> Units);
