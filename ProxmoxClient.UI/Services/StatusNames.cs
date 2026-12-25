using ProxmoxClient.UI.Localization;
using ProxmoxClient.UI.Views.Shared;

namespace ProxmoxClient.UI.Services;

/// <summary>상태의 뜻 — 색은 화면(PC·휴대폰 팔레트)이 정한다.</summary>
public enum StatusLevel
{
    Neutral,
    Good,
    Busy,
    Warning,
    Error
}

/// <summary>서버가 준 상태 값의 화면 이름과 뜻 — 목록·상세·작업이 함께 쓴다.</summary>
public static class StatusNames
{
    /// <summary>게스트·노드·스토리지 상태 이름. 모르는 값은 그대로 보인다.</summary>
    public static string Resource(string? status)
    {
        if (string.IsNullOrEmpty(status)) return "-";

        var key = "Status_" + char.ToUpperInvariant(status[0]) + status[1..].ToLowerInvariant();
        return L.Has(key) ? L.T(key) : status;
    }

    /// <summary>게스트 상태 이름 — 잠겨 있으면 그 까닭("백업 중"). 최대 절전한 VM 은 꺼진 채 잠겨 있다.</summary>
    public static string Guest(string? status, string? locked)
    {
        if (string.IsNullOrEmpty(locked)) return Resource(status);

        var key = "Shell_Lock_" + locked;
        return L.Has(key) ? L.T(key) : L.T("Shell_LockOther", locked);
    }

    /// <summary>"HA 실행 중". HA 가 관리하지 않는 게스트면 빈 글자.</summary>
    public static string Ha(string? state)
    {
        if (string.IsNullOrEmpty(state)) return string.Empty;

        var key = "Shell_Ha_" + state;
        return L.T("Shell_Ha", L.Has(key) ? L.T(key) : StatusChip.NameOf(state));
    }

    /// <summary>HA 가 게스트를 돌보지 못하고 있으면 오류 — 사람이 봐야 한다.</summary>
    public static StatusLevel HaLevel(string? state)
    {
        return state is "error" or "fence" or "recovery" ? StatusLevel.Error : StatusLevel.Neutral;
    }

    /// <summary>좁은 자리에 줄여 적은 상태를 푼 도움말. 잠금도 HA 도 없으면 null.</summary>
    public static string? Hint(string? status, string? locked, string? ha)
    {
        if (locked is null && ha is null) return null;

        var lines = new List<string> { Resource(status) };
        if (locked is not null) lines.Add(L.T("Shell_LockedHint", Guest(status, locked)));
        if (ha is not null) lines.Add(Ha(ha));
        return string.Join("\n", lines);
    }

    public static StatusLevel ResourceLevel(string? status)
    {
        return status?.ToLowerInvariant() switch
        {
            "running" or "online" or "available" or "active" or "ok" => StatusLevel.Good,
            "paused" or "suspended" or "prelaunch" or "shutdown" or "unknown" => StatusLevel.Warning,
            "offline" or "inactive" or "error" or "io-error" or "internal-error" or "guest-panicked" => StatusLevel.Error,
            "save-vm" or "restore-vm" or "inmigrate" or "finish-migrate" or "postmigrate" => StatusLevel.Busy,
            _ => StatusLevel.Neutral
        };
    }

    /// <summary>작업 상태 이름 — 실패 까닭은 따로 보인다(서버 문구가 길다).</summary>
    public static string Task(string? status)
    {
        return TaskLevel(status) switch
        {
            StatusLevel.Busy => L.T("TaskStatus_Running"),
            StatusLevel.Good => L.T("TaskStatus_Ok"),
            StatusLevel.Warning => L.T("TaskStatus_Warning"),
            StatusLevel.Neutral => L.T(IsAborted(status) ? "TaskStatus_Aborted" : "TaskStatus_Unknown"),
            _ => L.T("TaskStatus_Failed")
        };
    }

    public static StatusLevel TaskLevel(string? status)
    {
        if (string.IsNullOrEmpty(status) || Is("unknown") || IsAborted(status)) return StatusLevel.Neutral;
        if (Is("running")) return StatusLevel.Busy;
        if (Is("OK")) return StatusLevel.Good;

        return status.StartsWith("WARNINGS", StringComparison.OrdinalIgnoreCase) ? StatusLevel.Warning : StatusLevel.Error;

        bool Is(string value) => string.Equals(status, value, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>누군가 멈춘 작업 — 실패가 아니다. 결과를 못 남기고 죽은 것("unexpected status")은 실패다.</summary>
    public static bool IsAborted(string? status)
    {
        return status is "received interrupt" or "interrupted by signal";
    }

    /// <summary>사용률(0~100) — 80% 부터 주의, 90% 부터 위험.</summary>
    public static StatusLevel UsageLevel(double percent)
    {
        return percent switch
        {
            >= 90 => StatusLevel.Error,
            >= 80 => StatusLevel.Warning,
            _ => StatusLevel.Neutral
        };
    }
}
