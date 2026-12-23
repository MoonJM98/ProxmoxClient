namespace ProxmoxClient.UI.Views.Shared;

/// <summary>로그에서 읽을 부분과 조건.</summary>
public sealed record LogQuery
{
    /// <summary>이 자리 다음 줄부터 — 새로 쌓인 줄을 이어 받는다. 자리는 앞서 읽은 <see cref="LogPage" /> 가 알려 준 값.</summary>
    public string? After { get; init; }

    /// <summary>이 자리 앞의 줄 — 더 옛 줄을 읽는다.</summary>
    public string? Before { get; init; }

    /// <summary>기간(현지 시각). 둘 다 없으면 최근 줄.</summary>
    public DateTime? Since { get; init; }

    public DateTime? Until { get; init; }

    /// <summary><see cref="LogSource.Levels" /> 에서 고른 값.</summary>
    public string Level { get; init; } = string.Empty;

    public string? Unit { get; init; }

    public string? Program { get; init; }

    public bool Kernel { get; init; }

    /// <summary>고를 수 있는 서비스 이름도 함께 — 아직 받지 못했을 때만.</summary>
    public bool WithUnits { get; init; }
}

/// <summary>읽은 줄과 이어 읽을 자리.</summary>
/// <param name="Older">이 앞의 줄을 읽을 자리. 더 없으면 null.</param>
/// <param name="Newer">새 줄을 이어 받을 자리. 알 수 없으면 null — 다음에는 처음부터 다시 읽어 겹치는 줄을 뺀다.</param>
public sealed record LogPage(IReadOnlyList<LogText> Lines, string? Older = null, string? Newer = null)
{
    /// <summary>이어 받지 못해(로그 파일이 바뀜) 처음부터 다시 읽었다.</summary>
    public bool Restarted { get; init; }

    /// <summary>조건으로 고를 수 있는 서비스 이름 — 처음 읽을 때만 온다.</summary>
    public IReadOnlyList<string> Units { get; init; } = [];
}

/// <summary>서버 로그 하나를 읽는 방법과 거를 수 있는 조건 — 조건은 그 로그와 서버가 아는 것만 둔다.</summary>
public sealed class LogSource
{
    public required Func<LogQuery, Task<LogPage>> Read { get; init; }

    /// <summary>한 번에 하나를 고르는 칩 — 첫째가 처음 고른 것.</summary>
    public IReadOnlyList<(string Value, string LabelKey)> Levels { get; init; } = [];

    /// <summary>기간을 고를 수 있는지.</summary>
    public bool HasPeriod { get; init; }

    /// <summary>서비스·프로그램 이름·커널로 거를 수 있는지.</summary>
    public bool HasServices { get; init; }
}
