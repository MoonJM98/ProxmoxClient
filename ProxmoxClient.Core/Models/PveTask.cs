using System.Globalization;

namespace ProxmoxClient.Core.Models;

/// <summary>
///     One cluster task entry. Rows are kept alive across refreshes via <see cref="CopyFrom" />;
///     only changed properties are notified.
/// </summary>
public sealed class PveTask : ObservableModel
{
    public string Upid
    {
        get;
        set => SetField(ref field, value);
    } = string.Empty;

    public string Node
    {
        get;
        set => SetField(ref field, value);
    } = string.Empty;

    public string Type
    {
        get;
        set => SetField(ref field, value);
    } = string.Empty;

    public string Id
    {
        get;
        set => SetField(ref field, value);
    } = string.Empty;

    public string User
    {
        get;
        set => SetField(ref field, value);
    } = string.Empty;

    public DateTime StartTimeUtc
    {
        get;
        set => SetField(ref field, value);
    }

    public DateTime? EndTimeUtc
    {
        get;
        set => SetField(ref field, value);
    }

    public string Status
    {
        get;
        set
        {
            if (SetField(ref field, value))
            {
                Raise(nameof(IsRunning));
                Raise(nameof(IsOk));
                Raise(nameof(IsFailed));
            }
        }
    } = string.Empty;

    public bool IsRunning => string.Equals(Status, "running", StringComparison.OrdinalIgnoreCase);
    public bool IsOk => string.Equals(Status, "OK", StringComparison.OrdinalIgnoreCase);
    public bool IsFailed => !IsRunning && !IsOk;

    /// <summary>할 일을 마쳤다 — "WARNINGS: n" 도 끝까지 한 작업이다.</summary>
    public bool Succeeded => IsOk || Warnings.Length > 0;

    /// <summary>경고와 함께 끝났으면 그 수("WARNINGS: 2" 의 2), 아니면 빈 문자열.</summary>
    public string Warnings => Status.StartsWith("WARNINGS:", StringComparison.OrdinalIgnoreCase) ? Status[9..].Trim() : string.Empty;

    /// <summary>작업을 돌린 프로세스 번호(UPID 에는 16진수) — 서버의 로그에서 찾을 때 쓴다. 모르면 null.</summary>
    public int? Pid => int.TryParse(UpidPart(2), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var pid) ? pid : null;

    /// <summary>API 토큰으로 시작한 작업이면 토큰 이름 — 작업 목록의 사용자에는 토큰이 빠져 있어 UPID 에서 읽는다.</summary>
    public string? TokenName => UpidPart(7).Split('!') is [_, var token] ? token : null;

    private string UpidPart(int index)
    {
        return Upid.Split(':').ElementAtOrDefault(index) ?? string.Empty;
    }

    /// <summary>Copies values from a fresh snapshot; each setter notifies only when its value changed.</summary>
    public void CopyFrom(PveTask other)
    {
        Upid = other.Upid;
        Node = other.Node;
        Type = other.Type;
        Id = other.Id;
        User = other.User;
        StartTimeUtc = other.StartTimeUtc;
        // 작업 상태 응답에는 끝난 시각이 없다 — 아는 값은 지우지 않고, 모르면 끝난 것을 본 지금으로
        EndTimeUtc = other.EndTimeUtc ?? (other.IsRunning ? null : EndTimeUtc ?? DateTime.UtcNow);
        Status = other.Status;
    }
}