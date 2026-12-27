namespace ProxmoxClient.Core.Models;

/// <summary>
///     A guest (QEMU VM or LXC container) as reported by the cluster resource index
///     or a per-node guest list. Byte sizes and fractions are already normalized.
///     Rows are kept alive across refreshes via <see cref="CopyFrom" />; only changed properties are notified.
/// </summary>
public sealed class PveResource : ObservableModel
{
    private const int StatusHoldMs = 15_000;

    /// <summary>업타임 값을 받은 시각 — 그 뒤 경과 시간을 더해 표시한다.</summary>
    private long _uptimeSampledAtTick = Environment.TickCount64;

    private long _statusHeldUntilTick;

    /// <summary>있는 노드의 코어 수와 메모리(모르면 0) — 노드까지 담긴 전체 목록에서만 안다.</summary>
    private int _nodeCpuCount;

    private long _nodeMaxMemBytes;

    /// <summary>Cluster resource id, e.g. "qemu/100".</summary>
    public string Id
    {
        get;
        set => SetField(ref field, value);
    } = string.Empty;

    /// <summary>Guest kind (VM or CT).</summary>
    public ResourceKind Kind
    {
        get;
        set => SetField(ref field, value);
    }

    /// <summary>Guest numeric id, e.g. 100.</summary>
    public int VmId
    {
        get;
        set => SetField(ref field, value);
    }

    /// <summary>Display name; falls back to "VM-100"/"CT-100" when the guest is unnamed.</summary>
    public string Name
    {
        get;
        set => SetField(ref field, value);
    } = string.Empty;

    /// <summary>Node the guest currently runs on.</summary>
    public string Node
    {
        get;
        set => SetField(ref field, value);
    } = string.Empty;

    /// <summary>Raw Proxmox status string ("running", "stopped", "paused", ...).</summary>
    public string Status
    {
        get;
        set
        {
            if (!SetField(ref field, value)) return;

            Raise(nameof(IsRunning));
            Raise(nameof(IsPoweredOn));
            Raise(nameof(NodeCpuPercent));
            Raise(nameof(NodeMemPercent));
        }
    } = string.Empty;

    /// <summary>CPU usage in percent (0-100) relative to all assigned cores.</summary>
    public double CpuUsagePercent
    {
        get;
        set => SetField(ref field, value);
    }

    /// <summary>쓸 수 있는 CPU(코어 수) — 코어 없이 CPU 제한만 둔 CT 는 1.5 처럼 정수가 아니다.</summary>
    public double MaxCpu
    {
        get;
        set
        {
            if (SetField(ref field, value)) Raise(nameof(CpuCount));
        }
    }

    /// <summary>보일 코어 수.</summary>
    public int CpuCount => (int)Math.Ceiling(MaxCpu);

    /// <summary>Used memory in bytes.</summary>
    public long MemBytes
    {
        get;
        set => SetField(ref field, value);
    }

    /// <summary>Maximum memory in bytes.</summary>
    public long MaxMemBytes
    {
        get;
        set => SetField(ref field, value);
    }

    /// <summary>호스트가 이 게스트에 실제로 내준 메모리 — VM 이 스스로 쓰는 양보다 많다(PVE 9 부터 알려 준다).</summary>
    public long HostMemBytes
    {
        get;
        set => SetField(ref field, value);
    }

    /// <summary>
    ///     노드 전체 CPU 에서 쓰는 몫(%) — 게스트에 준 코어 기준인 <see cref="CpuUsagePercent" /> 로는 작은 게스트가 커 보인다.
    ///     꺼져 있거나 노드를 모르면 null.
    /// </summary>
    public double? NodeCpuPercent => IsRunning && _nodeCpuCount > 0 ? CpuUsagePercent * MaxCpu / _nodeCpuCount : null;

    /// <summary>노드 전체 메모리에서 쓰는 몫(%). 꺼져 있거나 노드를 모르면 null.</summary>
    public double? NodeMemPercent => IsRunning && _nodeMaxMemBytes > 0 ? 100.0 * HostMemBytes / _nodeMaxMemBytes : null;

    /// <summary>Used disk in bytes (rootfs for CTs, first disk for VMs).</summary>
    public long DiskBytes
    {
        get;
        set => SetField(ref field, value);
    }

    /// <summary>Maximum disk in bytes.</summary>
    public long MaxDiskBytes
    {
        get;
        set => SetField(ref field, value);
    }

    /// <summary>Cumulative inbound network traffic in bytes (cluster index only).</summary>
    public long NetInBytes
    {
        get;
        set => SetField(ref field, value);
    }

    /// <summary>Cumulative outbound network traffic in bytes (cluster index only).</summary>
    public long NetOutBytes
    {
        get;
        set => SetField(ref field, value);
    }

    /// <summary>Uptime in seconds as last reported by the server (0 when stopped).</summary>
    public long UptimeSeconds
    {
        get;
        set
        {
            if (SetField(ref field, value))
            {
                _uptimeSampledAtTick = Environment.TickCount64;
                Raise(nameof(UptimeDisplaySeconds));
            }
        }
    }

    /// <summary>
    ///     표시용 업타임 — 마지막 수신값 + 그 뒤 경과 시간.
    ///     /cluster/resources 값은 pvestatd 주기(수 초)로만 갱신돼 그대로 쓰면 화면이 멈춘 것처럼 보인다.
    /// </summary>
    public long UptimeDisplaySeconds =>
        UptimeSeconds <= 0 ? 0 : UptimeSeconds + (Environment.TickCount64 - _uptimeSampledAtTick) / 1000;

    /// <summary>True when the guest is a template (power operations are not allowed).</summary>
    public bool IsTemplate
    {
        get;
        set => SetField(ref field, value);
    }

    /// <summary>관리자가 지정한 태그 목록(콤마 구분 문자열에서 파싱). 내용이 같으면 새 배열이어도 알리지 않는다(태그 칩 재생성 방지).</summary>
    public string[] Tags
    {
        get;
        set
        {
            value ??= [];
            if (field.AsSpan().SequenceEqual(value)) return;

            field = value;
            Raise(nameof(Tags));
        }
    } = [];

    /// <summary>소속 풀 이름(있으면).</summary>
    public string? Pool
    {
        get;
        set => SetField(ref field, value);
    }

    /// <summary>서버가 설정을 잠근 까닭(backup·migrate·snapshot …). 잠기지 않았으면 null.</summary>
    public string? Lock
    {
        get;
        set
        {
            if (SetField(ref field, value)) Raise(nameof(IsHibernated));
        }
    }

    /// <summary>HA 가 관리하는 게스트의 HA 상태(started·error·fence …). 관리하지 않으면 null.</summary>
    public string? HaState
    {
        get;
        set => SetField(ref field, value);
    }

    /// <summary>최대 절전한 VM — 꺼진 채 잠겨 있고, 시작하면 이어서 켜진다.</summary>
    public bool IsHibernated => Lock == "suspended";

    /// <summary>이 게스트에서 진행 중인 작업(없으면 null) — 서버 목록에 없는 값이라 화면이 채운다.</summary>
    public PveTask? RunningTask
    {
        get;
        set => SetField(ref field, value);
    }

    /// <summary>즐겨찾기 — 이 기기에만 저장한 값이라 화면이 채운다.</summary>
    public bool IsFavorite
    {
        get;
        set => SetField(ref field, value);
    }

    /// <summary>Convenience flag: raw status equals "running".</summary>
    public bool IsRunning => string.Equals(Status, "running", StringComparison.OrdinalIgnoreCase);

    /// <summary>노드가 끊겨 켜져 있는지 모른다.</summary>
    public bool IsUnknown => Status is "" or "unknown";

    /// <summary>켜져 있다 — 일시정지·디스크 오류로 멈춘 VM 도 전원은 켜져 있다. 노드가 끊겨 모르는 게스트는 아니다.</summary>
    public bool IsPoweredOn => IsOn(Status);

    public static bool IsOn(string? status) => status is not (null or "" or "stopped" or "unknown");

    /// <summary>1초 주기 화면 갱신 — 서버 값이 그대로여도 경과 시간을 다시 계산하게 알린다.</summary>
    public void TickUptime()
    {
        if (UptimeSeconds > 0) Raise(nameof(UptimeDisplaySeconds));
    }

    /// <summary>상태만 갱신(전원 작업 직후 실시간 조회 결과 반영). 바뀐 경우에만 바인딩에 알린다.</summary>
    public void UpdateStatus(string status)
    {
        Status = status;
    }

    /// <summary>
    ///     직접 읽은 실시간 상태를 넣고, 몇 초 늦는 클러스터 목록이 따라올 때까지 <see cref="CopyFrom" /> 이
    ///     옛 상태로 되돌리지 않게 한다.
    /// </summary>
    public void HoldStatus(string status)
    {
        if (status != Status) Lock = null; // 옛 상태와 함께 온 잠금이다
        Status = status;
        _statusHeldUntilTick = Environment.TickCount64 + StatusHoldMs;
    }

    public void PlaceOn(PveNode node)
    {
        _nodeCpuCount = node.CpuCount;
        _nodeMaxMemBytes = node.MaxMemBytes;
    }

    /// <summary>Copies values from a fresh snapshot; each setter notifies only when its value changed.</summary>
    public void CopyFrom(PveResource other)
    {
        var (nodeCpu, nodeMem) = (NodeCpuPercent, NodeMemPercent);
        if (other._nodeCpuCount > 0 || other.Node != Node) // 게스트만 다시 읽은 것이면 아는 노드 크기를 지키고, 옮겨 갔으면 잊는다
            (_nodeCpuCount, _nodeMaxMemBytes) = (other._nodeCpuCount, other._nodeMaxMemBytes);

        Id = other.Id;
        Kind = other.Kind;
        VmId = other.VmId;
        Name = other.Name;
        Node = other.Node;
        if (other.Status == Status || Environment.TickCount64 >= _statusHeldUntilTick)
        {
            Status = other.Status;
            Lock = other.Lock;
            _statusHeldUntilTick = 0;
        }

        CpuUsagePercent = other.CpuUsagePercent;
        MaxCpu = other.MaxCpu;
        MemBytes = other.MemBytes;
        MaxMemBytes = other.MaxMemBytes;
        HostMemBytes = other.HostMemBytes;
        DiskBytes = other.DiskBytes;
        MaxDiskBytes = other.MaxDiskBytes;
        NetInBytes = other.NetInBytes;
        NetOutBytes = other.NetOutBytes;
        UptimeSeconds = other.UptimeSeconds;
        IsTemplate = other.IsTemplate;
        Tags = other.Tags;
        Pool = other.Pool;
        HaState = other.HaState;
        if (nodeCpu != NodeCpuPercent) Raise(nameof(NodeCpuPercent));
        if (nodeMem != NodeMemPercent) Raise(nameof(NodeMemPercent));
    }
}