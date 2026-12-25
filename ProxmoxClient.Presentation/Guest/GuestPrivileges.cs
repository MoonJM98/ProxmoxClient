using ProxmoxClient.Core.Models;
using ProxmoxClient.Presentation.Guest.Hardware;
using ProxmoxClient.Presentation.Shared;

namespace ProxmoxClient.Presentation.Guest;

/// <summary>
///     게스트의 무엇을 바꾸려면 어떤 권한이 있어야 하는지 — 모자란 이름을 돌려준다(모두 있으면 null).
///     서버가 반드시 요구하는 것만 본다. 저장소·브리지처럼 고른 값에 달린 것은 서버가 막고 까닭을 알린다.
/// </summary>
internal static class GuestPrivileges
{
    /// <summary>게스트 에이전트를 쓸 수 있는가 — 9.x 는 VM.GuestAgent.* 세분 권한, 그 전은 VM.Monitor 하나로 모두 허용했다.</summary>
    /// <param name="any">이 가운데 하나(VM.GuestAgent. 뒤의 이름). 비우면 무엇이든 되는 Unrestricted 만.</param>
    public static bool CanUseAgent(this PermissionsInfo has, params string[] any) =>
        has.HasAny([.. any.Select(name => "VM.GuestAgent." + name), "VM.GuestAgent.Unrestricted", "VM.Monitor"]);

    /// <summary>하드웨어 목록의 장치를 더하고 고치고 빼는 데.</summary>
    public static string? Lacking(this PermissionsInfo has, HardwareItem item) => item switch
    {
        HardwareItem.Processors or HardwareItem.Cores => has.Missing("VM.Config.CPU"),
        HardwareItem.Memory or HardwareItem.Swap => has.Missing("VM.Config.Memory"),
        HardwareItem.Network => has.Missing("VM.Config.Network"),
        HardwareItem.Bios => has.Missing("VM.Config.Options"),
        HardwareItem.Cdrom => has.Missing("VM.Config.CDROM"),
        HardwareItem.CloudInit => has.MissingOf("VM.Config.CDROM", "VM.Config.Cloudinit"),
        HardwareItem.Disk or HardwareItem.Unused or HardwareItem.Efi or HardwareItem.Tpm or HardwareItem.Virtiofs
            or HardwareItem.RootFs or HardwareItem.MountPoint => has.Missing("VM.Config.Disk"),
        HardwareItem.VmState => has.MissingOf("VM.Config.Disk", "VM.PowerMgmt"),
        HardwareItem.Device => has.CanConfigure ? null : "root@pam", // 서버는 root@pam 만 받는다
        _ => has.Missing("VM.Config.HWType")
    };

    /// <summary>옵션·DNS·Cloud-Init 화면의 설정 하나를 바꾸는 데.</summary>
    public static string? LackingOption(this PermissionsInfo has, ResourceKind kind, string key) => key switch
    {
        "acpi" or "tablet" or "kvm" or "hotplug" or "smbios1" => has.Missing("VM.Config.HWType"),
        "boot" or "vmstatestorage" => has.Missing("VM.Config.Disk"),
        "freeze" => has.Missing("VM.PowerMgmt"),
        "features" => has.Missing("VM.Allocate"),
        "startup" when kind == ResourceKind.Qemu => has.MissingOf("VM.Config.Options", "Sys.Modify"),
        "hostname" => has.Missing("VM.Config.Network"),
        "nameserver" or "searchdomain" when kind == ResourceKind.Lxc => has.Missing("VM.Config.Network"),
        // 옛 서버는 네트워크 권한으로도 받는다
        "nameserver" or "searchdomain" or "ciuser" or "cipassword" or "sshkeys" or "ciupgrade" =>
            has.Missing("VM.Config.Cloudinit", "VM.Config.Network"),
        _ when key.StartsWith("ipconfig", StringComparison.Ordinal) => has.Missing("VM.Config.Cloudinit", "VM.Config.Network"),
        _ => has.Missing("VM.Config.Options")
    };

    /// <summary>대기 중인 변경을 되돌리는 데 — 서버는 설정 권한이 하나라도 있으면 받는다. 없으면 바꿀 때와 같은 이름을 알린다.</summary>
    public static string? LackingRevert(this PermissionsInfo has, string? toChange) => has.CanConfigure ? null : toChange;

    /// <summary>게스트의 백업을 보는 데 — 모자라면 서버는 거절하지 않고 백업을 목록에서 뺀다.</summary>
    public static string? LackingBackups(this PermissionsInfo has) =>
        has.Has("Datastore.Allocate") ? null : has.MissingOf("Datastore.AllocateSpace", "VM.Backup");

    /// <summary>저장소에서 게스트의 디스크를 보는 데 — 백업처럼 모자라면 목록에서 빠진다.</summary>
    public static string? LackingDisks(this PermissionsInfo has) =>
        has.Has("Datastore.Allocate") ? null : has.MissingOf("Datastore.Audit", "VM.Config.Disk");

    /// <summary>모두 같은 권한이 필요한 작업들 — 모자라면 까닭과 함께 끈다.</summary>
    public static IReadOnlyList<TableAction> Needing(this IReadOnlyList<TableAction> actions, string? lacking) =>
        lacking is null ? actions : actions.Select(action => action with { Lacks = _ => lacking }).ToList();
}
