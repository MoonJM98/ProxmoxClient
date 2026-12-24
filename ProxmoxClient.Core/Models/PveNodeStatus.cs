namespace ProxmoxClient.Core.Models;

/// <summary>
///     Detailed runtime status of a single node (GET /nodes/{node}/status).
/// </summary>
public sealed class PveNodeStatus
{
    /// <summary>Node name.</summary>
    public string Node { get; init; } = string.Empty;

    /// <summary>CPU usage in percent (0-100) across all cores.</summary>
    public double CpuUsagePercent { get; init; }

    /// <summary>디스크를 기다린 시간의 비율(0-100). 서버가 주지 않으면 null.</summary>
    public double? IoWaitPercent { get; init; }

    /// <summary>Logical CPU count.</summary>
    public int CpuCores { get; init; }

    /// <summary>CPU 소켓 수(cpuinfo.sockets).</summary>
    public int CpuSockets { get; init; }

    /// <summary>CPU 모델 이름(cpuinfo.model).</summary>
    public string CpuModel { get; init; } = string.Empty;

    /// <summary>커널 버전(예: 6.14.8-2-pve). 옛 서버는 빌드 정보까지 붙은 긴 글을 준다.</summary>
    public string KernelVersion { get; init; } = string.Empty;

    /// <summary>커널이 도는 CPU 종류(uname -m, 예: x86_64). 옛 서버는 주지 않는다.</summary>
    public string Machine { get; init; } = string.Empty;

    /// <summary>pve-manager 버전(예: 9.0.10).</summary>
    public string PveVersion { get; init; } = string.Empty;

    /// <summary>부팅 방식 — efi 또는 legacy-bios. 옛 서버는 주지 않는다.</summary>
    public string BootMode { get; init; } = string.Empty;

    /// <summary>보안 부팅으로 켜졌는가(efi 일 때만).</summary>
    public bool SecureBoot { get; init; }

    /// <summary>KSM 으로 게스트끼리 나눠 쓰는 메모리.</summary>
    public long KsmSharedBytes { get; init; }

    /// <summary>Node uptime in seconds.</summary>
    public long UptimeSeconds { get; init; }

    /// <summary>1-minute load average.</summary>
    public double LoadAverage1 { get; init; }

    /// <summary>5-minute load average.</summary>
    public double LoadAverage5 { get; init; }

    /// <summary>15-minute load average.</summary>
    public double LoadAverage15 { get; init; }

    /// <summary>Used memory in bytes.</summary>
    public long MemUsedBytes { get; init; }

    /// <summary>Total memory in bytes.</summary>
    public long MemTotalBytes { get; init; }

    /// <summary>Used swap in bytes.</summary>
    public long SwapUsedBytes { get; init; }

    /// <summary>Total swap in bytes.</summary>
    public long SwapTotalBytes { get; init; }

    /// <summary>Total root filesystem size in bytes.</summary>
    public long RootFsTotalBytes { get; init; }

    /// <summary>Used root filesystem bytes.</summary>
    public long RootFsUsedBytes { get; init; }

    /// <summary>Available root filesystem bytes.</summary>
    public long RootFsAvailableBytes { get; init; }
}