namespace ProxmoxClient.Core.Models;

/// <summary>
///     현재 사용자의 권한 요약(GET /access/permissions 파싱).
///     관리자(Administrator 역할 또는 * 권한)는 모든 기능 허용으로 간주한다.
/// </summary>
public sealed class PermissionsInfo
{
    public static PermissionsInfo Admin { get; } = new()
    {
        IsAdmin = true,
        Privileges = new HashSet<string>(["*"], StringComparer.OrdinalIgnoreCase)
    };

    public bool IsAdmin { get; init; }

    /// <summary>사용자가 어딘가에서 부여받은 권한 전체(경로 무시 합집합).</summary>
    public IReadOnlySet<string> Privileges { get; init; } = new HashSet<string>();

    // 데스크톱 클라이언트 기능별 편의 플래그
    public bool CanPowerMgmt => Has("VM.PowerMgmt");
    public bool CanConsole => Has("VM.Console");
    public bool CanSnapshot => Has("VM.Snapshot");
    public bool CanClone => Has("VM.Clone");
    public bool CanBackup => Has("VM.Backup");
    public bool CanMigrate => Has("VM.Migrate");

    /// <summary>게스트 설정을 하나라도 바꿀 수 있는지. 무엇을 바꾸느냐에 따라 필요한 권한은 저마다 다르다.</summary>
    public bool CanConfigure => HasAny("VM.Config.Options", "VM.Config.HWType", "VM.Config.Disk", "VM.Config.Network",
        "VM.Config.CPU", "VM.Config.Memory", "VM.Config.CDROM", "VM.Config.Cloudinit");

    /// <summary>게스트의 하드웨어·옵션·방화벽을 볼 수 있는지.</summary>
    public bool CanViewConfig => Has("VM.Audit") || CanConfigure;

    public bool CanViewSnapshots => HasAny("VM.Audit", "VM.Snapshot", "VM.Snapshot.Rollback");

    /// <summary>메모·태그·에이전트 사용을 바꿀 수 있는지.</summary>
    public bool CanEditOptions => Has("VM.Config.Options");

    public bool CanAllocate => Has("VM.Allocate");

    // 노드·데이터센터 기능
    public bool CanSysAudit => Has("Sys.Audit");
    public bool CanSysModify => Has("Sys.Modify");
    public bool CanSysConsole => Has("Sys.Console");
    public bool CanSysPowerMgmt => Has("Sys.PowerMgmt");

    /// <summary>노드의 시스템·방화벽·Ceph 로그를 볼 수 있는지.</summary>
    public bool CanSyslog => Has("Sys.Syslog");

    /// <summary>사용자·그룹·역할 등 접근 제어를 볼 수 있는지.</summary>
    public bool CanAuditPermissions => HasAny("Permissions.Modify", "Sys.Audit", "User.Modify");

    /// <summary>리소스 매핑을 볼 수 있는지 — 서버는 사용자 정의 CPU 모델과 알림도 이 권한으로 본다.</summary>
    public bool CanAuditMappings => HasAny("Mapping.Audit", "Mapping.Use", "Mapping.Modify");

    /// <summary>사용자를 만들고 지우는 데 모자란 권한 — 영역에서 동기화하는 것과 남의 비밀번호를 바꾸는 것도 같다.</summary>
    public string? MissingForUsers => MissingOf("Realm.AllocateUser", "User.Modify");

    /// <summary>알림 대상을 바꾸는 데 모자란 권한 — 바깥 서버로 보내는 설정이라 서버가 네트워크(또는 시스템) 권한도 본다.</summary>
    public string? MissingForNotificationTargets =>
        CanSysAudit && CanSysModify ? Missing("Mapping.Modify") : MissingOf("Mapping.Modify", "Sys.AccessNetwork");

    public bool Has(string privilege)
    {
        return IsAdmin
               || Privileges.Contains("*")
               || Privileges.Contains(privilege);
    }

    public bool HasAny(params string[] privileges)
    {
        return privileges.Any(Has);
    }

    /// <summary>하나라도 있으면 null, 하나도 없으면 그 이름들 — 단추가 꺼진 까닭으로 보인다.</summary>
    public string? Missing(params string[] privileges)
    {
        return HasAny(privileges) ? null : string.Join(" / ", privileges);
    }

    /// <summary>모두 있어야 하는 것 — 다 있으면 null, 아니면 없는 이름들.</summary>
    public string? MissingOf(params string[] privileges)
    {
        var missing = privileges.Where(privilege => !Has(privilege)).ToList();
        return missing.Count == 0 ? null : string.Join(", ", missing);
    }
}