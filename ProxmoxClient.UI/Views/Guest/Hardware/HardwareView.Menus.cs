using ProxmoxClient.Core.Api.Domains;
using ProxmoxClient.Core.Api.Versioning;
using ProxmoxClient.UI.Localization;
using ProxmoxClient.UI.Services;
using ProxmoxClient.UI.Views.Shared;

namespace ProxmoxClient.UI.Views.Guest.Hardware;

/// <summary>추가 메뉴 · 줄마다의 편집 창 · 디스크 작업.</summary>
public sealed partial class HardwareView
{
    private const int MaxNet = 32;
    private const int MaxPci = 16;
    private const int MaxSerial = 4;
    private const int MaxVirtiofs = 10;
    private const int MaxCtDevices = 256;

    /// <summary>추가 메뉴 — 웹 UI 순서. 자리가 없거나 하나만 둘 수 있는 장치(EFI·TPM·오디오·RNG·Cloud-Init)가 이미 있으면 끈다.</summary>
    private IReadOnlyList<TableAction> AddActions()
    {
        if (_isCt)
            return
            [
                Add("CtAdd_MountPoint", HardwareItem.MountPoint, _ => true, CtEditors.CreateMountPointAsync),
                Add(_api.IsRoot ? "CtAdd_Device" : "Gs_AddCtDeviceRoot", HardwareItem.Device,
                    ctx => _api.IsRoot && ctx.Count("dev") < MaxCtDevices,
                    ctx => Task.FromResult(CtEditors.Device(ctx, null)), "dev0")
            ];

        return
        [
            Add("HwAdd_HardDisk", HardwareItem.Disk, _ => true, DiskEditors.CreateDiskAsync),
            Add("HwAdd_ImportDisk", HardwareItem.Disk, _ => true, DiskEditors.ImportDiskAsync),
            Add("HwAdd_Cdrom", HardwareItem.Cdrom, _ => true, ctx => DiskEditors.CdromAsync(ctx, null)),
            Add("HwAdd_Network", HardwareItem.Network, ctx => ctx.Count("net") < MaxNet, ctx => DeviceEditors.NetworkAsync(ctx, null)),
            Add("HwAdd_Efi", HardwareItem.Efi, ctx => !Has(ctx, "efidisk0"), DiskEditors.EfiAsync),
            Add("HwAdd_Tpm", HardwareItem.Tpm, ctx => !Has(ctx, "tpmstate0"), DiskEditors.TpmAsync, "tpmstate0"),
            Add("HwAdd_Usb", HardwareItem.Usb, ctx => ctx.Count("usb") < PassthroughEditors.MaxUsb(ctx.Get("ostype"), ctx.Get("machine")),
                ctx => PassthroughEditors.UsbAsync(ctx, null)),
            Add("HwAdd_Pci", HardwareItem.Pci, ctx => ctx.Count("hostpci") < MaxPci, ctx => PassthroughEditors.PciAsync(ctx, null)),
            Add("HwAdd_Serial", HardwareItem.Serial, ctx => ctx.Count("serial") < MaxSerial, ctx => Task.FromResult(DeviceEditors.Serial(ctx))),
            Add("HwAdd_CloudInit", HardwareItem.CloudInit, _ => _rows.Values.All(row => row.Item != HardwareItem.CloudInit),
                DiskEditors.CloudInitAsync),
            Add("HwAdd_Audio", HardwareItem.Audio, ctx => !Has(ctx, "audio0"), ctx => Task.FromResult(DeviceEditors.Audio(ctx))),
            Add("HwAdd_Rng", HardwareItem.Rng, ctx => !Has(ctx, "rng0"), ctx => Task.FromResult(DeviceEditors.Rng(ctx))),
            Add("HwAdd_Virtiofs", HardwareItem.Virtiofs, ctx => ctx.Count("virtiofs") < MaxVirtiofs,
                ctx => PassthroughEditors.VirtiofsAsync(ctx, null), "virtiofs0")
        ];
    }

    /// <param name="key">서버가 이 설정을 모르면(예: 7.1 전의 tpmstate0) 메뉴에 두지 않는다.</param>
    private TableAction Add(string labelKey, HardwareItem item, Func<HardwareContext, bool> hasRoom,
        Func<HardwareContext, Task<HardwareEdit>> open, string? key = null)
    {
        return new TableAction
        {
            LabelKey = labelKey, IconKey = IconOf(item), MenuKey = "Hw_AddMenu", MenuIconKey = "IconPlus",
            Enabled = () => _ctx is { } ctx && hasRoom(ctx),
            Requires = key is null ? null : _api.Guests.Feature(nameof(GuestsApi.SetConfigAsync), key),
            Lacks = _ => _session.Permissions.Lacking(item),
            Run = (_, _) => EditAsync(_ctx!, () => open(_ctx!))
        };
    }

    private static bool Has(HardwareContext ctx, string key)
    {
        return ctx.Config.Current.ContainsKey(key) || ctx.Effective.ContainsKey(key);
    }

    /// <summary>CT 리소스 줄의 편집 창.</summary>
    private static Func<Task<HardwareEdit>>? CtEditor(HardwareContext ctx, HardwareRow row)
    {
        return row.Item switch
        {
            HardwareItem.Memory or HardwareItem.Swap => () => CtEditors.MemoryAsync(ctx),
            HardwareItem.Cores => () => CtEditors.CpuAsync(ctx),
            HardwareItem.RootFs or HardwareItem.MountPoint => () => Task.FromResult(CtEditors.EditMountPoint(ctx, row.Key)),
            HardwareItem.Unused => () => Task.FromResult(CtEditors.AttachUnused(ctx, row.Key)),
            HardwareItem.Device => () => Task.FromResult(CtEditors.Device(ctx, row.Key)),
            _ => null
        };
    }

    /// <summary>VM 하드웨어 줄의 편집 창.</summary>
    private static Func<Task<HardwareEdit>>? VmEditor(HardwareContext ctx, HardwareRow row)
    {
        var key = row.Key;
        return row.Item switch
        {
            HardwareItem.Memory => () => SystemEditors.MemoryAsync(ctx),
            HardwareItem.Processors => () => SystemEditors.ProcessorAsync(ctx),
            HardwareItem.Bios => () => Task.FromResult(SystemEditors.Bios(ctx)),
            HardwareItem.Display => () => Task.FromResult(SystemEditors.Display(ctx)),
            HardwareItem.Machine => () => SystemEditors.MachineAsync(ctx),
            HardwareItem.ScsiHw => () => Task.FromResult(SystemEditors.ScsiHw(ctx)),
            HardwareItem.Disk => () => Task.FromResult(DiskEditors.EditDisk(ctx, key)),
            HardwareItem.Unused => () => Task.FromResult(DiskEditors.AttachUnused(ctx, key)),
            HardwareItem.Cdrom => () => DiskEditors.CdromAsync(ctx, key),
            HardwareItem.Network => () => DeviceEditors.NetworkAsync(ctx, key),
            HardwareItem.Usb => () => PassthroughEditors.UsbAsync(ctx, key),
            HardwareItem.Pci => () => PassthroughEditors.PciAsync(ctx, key),
            HardwareItem.Audio => () => Task.FromResult(DeviceEditors.Audio(ctx)),
            HardwareItem.Rng => () => Task.FromResult(DeviceEditors.Rng(ctx)),
            HardwareItem.Virtiofs => () => PassthroughEditors.VirtiofsAsync(ctx, key),
            _ => null
        };
    }

    // ------------------------------------------------------------ 디스크 작업

    /// <summary>쓸 수 있는 줄은 웹 UI 와 같다 — CT 의 미사용 볼륨은 옮길 수 없고 루트 디스크는 넘길 수 없다. TPM 은 꺼져 있을 때만 옮긴다.</summary>
    private IReadOnlyList<TableAction> DiskActionMenu()
    {
        return
        [
            DiskAction("Hw_DiskMove", "IconSwitch", row => row.IsDisk && !(_isCt && row.Item == HardwareItem.Unused)
                || row.Item == HardwareItem.Efi || row.Item == HardwareItem.Tpm && !_guest.IsPoweredOn,
                row => RunDiskAsync(ctx => DiskActions.MoveAsync(ctx, row.Key))),
            DiskAction("Hw_DiskReassign", "IconExternal", row => row.Item is HardwareItem.Disk or HardwareItem.Unused or HardwareItem.MountPoint,
                row => RunDiskAsync(ctx => DiskActions.ReassignAsync(ctx, row.Key)))
                with { Requires = _api.Guests.Feature(nameof(GuestsApi.MoveDiskAsync), "target-vmid") },
            DiskAction("Hw_DiskResize", "IconMaximize", row => row.IsUsedDisk,
                row => RunDiskAsync(ctx => Task.FromResult(DiskActions.Resize(ctx, row.Key)))),
            .. _isCt ? [] : new[]
            {
                DiskAction("Hw_DiskEnroll", "IconShield", row => row.Item == HardwareItem.Efi && DiskActions.CanEnrollCertificates(_ctx!),
                    _ => EnrollCertificatesAsync())
            }
        ];
    }

    private TableAction DiskAction(string labelKey, string iconKey, Func<HardwareRow, bool> applies, Func<HardwareRow, Task<string?>> run)
    {
        return RowAction(labelKey, iconKey, row => row is { HasPending: false, IsDeleted: false } && applies(row), run)
            with { MenuKey = _isCt ? "Ct_VolumeMenu" : "Hw_DiskMenu", MenuIconKey = "IconDatabase" };
    }

    /// <summary>창에서 받은 값으로 요청(move_disk·resize)을 보내고 작업이 끝날 때까지 기다린다.</summary>
    private async Task<string?> RunDiskAsync(Func<HardwareContext, Task<DiskActions.DiskDialog>> open)
    {
        var (edit, request) = await PrepareAsync(() => open(_ctx!));
        var upid = string.Empty;
        var sent = await FormDialog.SubmitAsync(edit.Title, edit.Fields, async values =>
        {
            using var flow = edit.Summary is { } summary
                ? WriteConfirmation.Begin(edit.Title, changes: _ => [summary(values)])
                : null;
            upid = await request(values).Send(_api);
        }, edit.Validate, _api.Guests.Feature(nameof(GuestsApi.MoveDiskAsync)));
        return sent is null ? null : await FormHelpers.RunTaskAsync(_api, Task.FromResult(upid), "Hw_TaskDone");
    }

    /// <summary>EFI 새 인증서 등록 — BitLocker 를 쓰면 복구 키가 필요할 수 있어 먼저 확인한다.</summary>
    private async Task<string?> EnrollCertificatesAsync()
    {
        var title = L.T("Hw_DiskEnroll");
        return await Ask.ConfirmAsync(L.T("Hw_EnrollConfirm"), title)
            ? await SendConfirmedAsync(DiskActions.EnrollCertificates(_ctx!), background: true, L.T("GuestSettingsWindow_M06"), title)
            : null;
    }
}
