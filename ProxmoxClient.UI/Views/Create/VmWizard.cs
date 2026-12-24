using Avalonia.Controls;
using ProxmoxClient.UI.Localization;
using ProxmoxClient.UI.Services;
using ProxmoxClient.UI.Views.Guest.Hardware;
using ProxmoxClient.UI.Views.Shared;
using ProxmoxClient.Core.Api;
using ProxmoxClient.Core.Models;

namespace ProxmoxClient.UI.Views.Create;

/// <summary>
///     VM 만들기 마법사(웹 UI qemu/CreateWizard.js) — 일반·OS·시스템·디스크·CPU·메모리·네트워크·확인.
///     값 조립은 <see cref="VmDraft" />, 이 클래스는 단계 화면과 검사만 맡는다.
/// </summary>
internal sealed class VmWizard(ServerSession session, string? preferredNode)
{
    private static readonly (string, string)[] Buses =
        [("ide", "IDE"), ("sata", "SATA"), ("scsi", "SCSI"), ("virtio", "VirtIO Block")];

    private static readonly (string Value, string Label)[] Machines = [("", "Hw_MachineDefault"), ("q35", "q35")];

    private static readonly (string Value, string Label)[] Firmwares =
        [("", "Hw_BiosDefault"), ("seabios", "SeaBIOS"), ("ovmf", "OVMF (UEFI)")];

    private readonly VmDraft _d = new();
    private IReadOnlyList<(string Value, string Label)> _nodes = [];
    private WizardView? _view;
    private WizardData _data = new(session, "");

    /// <summary>
    ///     마법사 화면을 만든다(앱 화면 스택에 넣어 연다). 노드 목록은 화면이 뜬 뒤에 읽는다 — 먼저 읽고 열면 그동안 아무 반응이 없다.
    /// </summary>
    /// <param name="node">먼저 고를 노드 — 꺼져 있거나 null 이면 여유 메모리가 가장 큰 노드.</param>
    public static Control Create(ServerSession session, string? node = null)
    {
        var wizard = new VmWizard(session, node);
        return wizard._view = new WizardView(session, Loc.T("Wz_CreateVm"), wizard.Steps(), wizard.StartAsync, wizard.CreateAsync);
    }

    private async Task StartAsync()
    {
        _nodes = await WizardData.NodesAsync(session.Api, preferredNode);
        await LoadNodeAsync(_nodes[0].Value);
    }

    /// <summary>노드 목록을 읽고, 노드에 따라 달라지는 기본값(다음 ID·첫 저장소·첫 브리지)을 채운다.</summary>
    private async Task LoadNodeAsync(string node)
    {
        var data = _data = await WizardData.LoadAsync(session, node);
        data.ContentLoaded += () =>
        {
            // 그 사이 노드를 바꿨으면 버리고, 목록을 쓰는 단계를 보고 있을 때만 다시 그린다(다른 단계에서 다시 그리면 입력 중인 칸의 키보드가 닫힌다)
            if (data == _data && _view?.CurrentStepKey == "Wz_Os") _view.Rebuild();
        };
        _d.Node = node;
        if (_d.VmId.Length == 0) _d.VmId = _data.NextId;
        _d.Bridge = _data.Bridges.FirstOrDefault().Value ?? string.Empty;
        var storage = _data.ImageStorages.FirstOrDefault()?.Id ?? string.Empty;
        foreach (var disk in _d.Disks) (disk.Storage, disk.Format) = (storage, string.Empty);
        _d.EfiStorage = storage;
        _d.TpmStorage = storage;
        _d.Iso = string.Empty;
        _d.VirtioIso = string.Empty;
    }

    private Task<PveResource> CreateAsync()
    {
        return WizardData.CreateAsync(session.Api, _d.Node, ResourceKind.Qemu, _d.BuildParams(_data.FormatOf), _d.Name.Trim());
    }

    private IReadOnlyList<WizardStep> Steps()
    {
        return
        [
            new WizardStep { TitleKey = "Wz_General", Build = General, Prepare = () => _data.CheckIdAsync(_d.VmId),
                Validate = ValidateGeneral, Summary = () => Join(_d.Node, _d.VmId, _d.Name, _d.Pool, _d.Tags, _d.AddToHa ? Loc.T("Bk_AddToHa") : null) },
            new WizardStep { TitleKey = "Wz_Os", Build = Os, Validate = ValidateOs, Summary = OsSummary },
            new WizardStep { TitleKey = "Wz_System", Build = System, Validate = ValidateSystem,
                OnShown = _d.OnSystemShown, Summary = SystemSummary },
            new WizardStep { TitleKey = "Wz_Disks", Build = Disks, Validate = ValidateDisks,
                Summary = () => string.Join('\n', _d.Disks.Select(d => $"{d.Slot}: {d.Storage} · {d.SizeGib} GiB")) },
            new WizardStep { TitleKey = "Wz_Cpu", Build = Cpu, Validate = ValidateCpu, Summary = CpuSummary },
            new WizardStep { TitleKey = "Wz_Memory", Build = Memory, Validate = ValidateMemory,
                OnShown = _d.OnMemoryShown, Summary = () => $"{_d.Memory} MiB" },
            new WizardStep { TitleKey = "Wz_Network", Build = Network, Validate = ValidateNetwork, Summary = NetworkSummary },
            new WizardStep { TitleKey = "Wz_Confirm", Build = Confirm }
        ];
    }

    /// <summary>요약 한 줄 — 비운 값은 뺀다.</summary>
    internal static string Join(params string?[] parts)
    {
        return string.Join(" · ", parts.Where(part => !string.IsNullOrWhiteSpace(part)));
    }

    private static string LabelOf(IEnumerable<(string Value, string Label)> choices, string value)
    {
        return Loc.T(choices.First(c => c.Value == value).Label);
    }

    // ------------------------------------------------------------ 일반

    private void General(WizardPage page)
    {
        page.Choice("Wz_Node", _nodes, () => _d.Node, node => _ = page.Window.LoadAsync(() => LoadNodeAsync(node)));
        page.Number("Wz_VmId", () => _d.VmId, v => _d.VmId = v, check: () => _data.IdProblem(_d.VmId));
        page.Text("Table_Name", () => _d.Name, v => _d.Name = v, check: () => WizardChecks.Name(_d.Name));
        page.Choice("Table_Pool", [("", "Common_None"), .. _data.Pools], () => _d.Pool, v => _d.Pool = v);
        if (_data.CanAddToHa) page.Check("Bk_AddToHa", () => _d.AddToHa, v => _d.AddToHa = v, advanced: true);
        page.Check("GuestSettingsWindow_03", () => _d.OnBoot, v => _d.OnBoot = v, advanced: true);
        page.Number("Startup_Order", () => _d.StartupOrder, v => _d.StartupOrder = v, Loc.T("Startup_OrderHint"), true);
        page.Number("Startup_Up", () => _d.StartupUp, v => _d.StartupUp = v, Loc.T("Startup_DefaultHint"), true);
        page.Number("Startup_Down", () => _d.StartupDown, v => _d.StartupDown = v, Loc.T("Startup_DefaultHint"), true);
        page.Tags(() => _d.Tags, v => _d.Tags = v);
    }

    private string? ValidateGeneral()
    {
        return _data.IdProblem(_d.VmId) ?? WizardChecks.Name(_d.Name) ?? WizardChecks.Tags(_d.Tags);
    }

    // ------------------------------------------------------------ OS

    private void Os(WizardPage page)
    {
        page.Choice("HwEd_CdMedia", [("iso", "HwEd_CdIso"), ("cdrom", "HwEd_CdPhysical"), ("none", "HwEd_CdNone")],
            () => _d.CdMode, v => _d.CdMode = v, rebuild: true);
        if (_d.CdMode == "iso")
            page.File("DeviceTable_Iso", () => _data, "iso", () => _d.Iso, v => _d.Iso = v);

        page.Section("Wz_GuestOs");
        var family = WizardOsTypes.FamilyOf(_d.OsType);
        page.Choice("OsType_Type", WizardOsTypes.Families.Select(f => (f.LabelKey, f.LabelKey)).ToList(),
            () => family.LabelKey,
            key => _d.SetOsType(WizardOsTypes.Families.First(f => f.LabelKey == key).Versions[0].Value), rebuild: true);
        if (WizardOsTypes.HasVersionChoice(family))
            page.Choice("OsType_Version", family.Versions, () => _d.OsType, _d.SetOsType, rebuild: true);

        if (!_d.IsWindows) return;
        page.Check("Wz_VirtioDrivers", () => _d.VirtioDrivers, _d.SetVirtioDrivers, Loc.T("Wz_VirtioDriversHint"),
            rebuild: true);
        if (_d.VirtioDrivers)
            page.File("Wz_VirtioIso", () => _data, "iso", () => _d.VirtioIso, v => _d.VirtioIso = v);
    }

    private string? ValidateOs()
    {
        if (_d.CdMode == "iso" && !_data.HasFile("iso", _d.Iso)) return Loc.T("HwEd_CdPickIso");
        return _d.VirtioDrivers && !_data.HasFile("iso", _d.VirtioIso) ? Loc.T("Wz_PickVirtioIso") : null;
    }

    private string OsSummary()
    {
        var family = WizardOsTypes.FamilyOf(_d.OsType);
        return Join($"{Loc.T(family.LabelKey)} {(WizardOsTypes.HasVersionChoice(family) ? LabelOf(family.Versions, _d.OsType) : "")}",
            _d.CdMode switch { "iso" => _d.Iso, "cdrom" => Loc.T("HwEd_CdPhysical"), _ => Loc.T("HwEd_CdNone") },
            _d.VirtioDrivers ? _d.VirtioIso : null);
    }

    // ------------------------------------------------------------ 시스템

    private void System(WizardPage page)
    {
        var storages = PlaceChoices.Of(_data.ImageStorages);
        page.Choice("HwEd_GraphicCard", [("", "Hw_Default"), .. HardwareRender.VgaTypes], () => _d.Vga,
            v => _d.Vga = v);
        page.Choice("Hw_Machine", Machines, () => _d.Machine, v => _d.Machine = v);
        page.Section("Wz_Firmware");
        page.Choice("HwEd_Bios", Firmwares, () => _d.Bios, v => _d.Bios = v, rebuild: true);
        if (_d.Bios == "ovmf")
        {
            page.Check("Wz_AddEfi", () => _d.AddEfi, v => _d.AddEfi = v, rebuild: true);
            if (_d.AddEfi)
            {
                page.Choice("HwEd_EfiStorage", storages, () => _d.EfiStorage, v => _d.EfiStorage = v, _data.ImageStorageHint);
                page.Check("HwEd_PreEnroll", () => _d.PreEnrollKeys, v => _d.PreEnrollKeys = v,
                    Loc.T("HwEd_PreEnrollHint"));
            }
        }

        page.Section("Hw_ScsiHw");
        page.Choice("Hw_ScsiHw", [("", "Hw_ScsiDefault"), .. HardwareRender.ScsiControllers], () => _d.ScsiHw,
            v => _d.ScsiHw = v);
        page.Check("Agent_Enabled", () => _d.Agent, v => _d.Agent = v);
        page.Check("Wz_AddTpm", () => _d.AddTpm, v => _d.AddTpm = v, rebuild: true);
        if (!_d.AddTpm) return;
        page.Choice("HwEd_TpmStorage", storages, () => _d.TpmStorage, v => _d.TpmStorage = v, _data.ImageStorageHint);
        page.Choice("HwEd_TpmVersion", [("v2.0", "v2.0"), ("v1.2", "v1.2")], () => _d.TpmVersion,
            v => _d.TpmVersion = v);
    }

    private string? ValidateSystem()
    {
        if (_d.Bios == "ovmf" && _d.AddEfi && _d.EfiStorage.Length == 0) return Loc.T("Wz_PickEfiStorage");
        return _d.AddTpm && _d.TpmStorage.Length == 0 ? Loc.T("Wz_PickTpmStorage") : null;
    }

    private string SystemSummary()
    {
        return Join(LabelOf(Machines, _d.Machine), LabelOf(Firmwares, _d.Bios), _d.AddTpm ? $"TPM {_d.TpmVersion}" : null,
            _d.Agent ? Loc.T("GuestOptions_Agent") : null);
    }

    // ------------------------------------------------------------ 디스크 · CPU · 메모리 · 네트워크 · 확인

    private void Disks(WizardPage page)
    {
        var storages = PlaceChoices.Of(_data.ImageStorages);
        foreach (var disk in _d.Disks.ToList())
        {
            page.Section(Loc.T("Wz_DiskTitle", disk.Slot));
            page.Choice("DeviceTable_Bus", Buses, () => DiskOptions.BusOf(disk.Slot),
                bus => _d.SetDiskBus(disk, bus), Loc.T("Wz_SlotIs", disk.Slot), rebuild: true);
            page.Choice("Table_Storage", storages, () => disk.Storage,
                v => (disk.Storage, disk.Format) = (v, string.Empty), _data.ImageStorageHint, rebuild: true);
            page.Number("HwEd_DiskSizeGib", () => disk.SizeGib, v => disk.SizeGib = v,
                check: () => WizardChecks.Size(disk.SizeGib), decimals: true);
            page.Choice("HwEd_Format", _data.FormatChoices(disk.Storage), () => disk.Format, v => disk.Format = v, advanced: true);
            page.Choice("HwEd_Cache", [("", "HwEd_CacheDefault"), ("directsync", "Direct sync"),
                ("writethrough", "Write through"), ("writeback", "Write back"), ("unsafe", "Write back (unsafe)"),
                ("none", "No cache")], () => disk.Cache, v => disk.Cache = v);
            page.Check("HwEd_Discard", () => disk.Discard, v => disk.Discard = v);
            page.Check("HwEd_IoThread", () => disk.IoThread, v => disk.IoThread = v, Loc.T("HwEd_IoThreadHint"));
            page.Check("HwEd_Ssd", () => disk.Ssd, v => disk.Ssd = v, advanced: true);
            page.Check("HwEd_Backup", () => disk.Backup, v => disk.Backup = v, advanced: true);
            if (_d.Disks.Count > 1)
                page.Button("Wz_RemoveDisk", () =>
                {
                    _d.Disks.Remove(disk);
                    page.Window.Rebuild();
                });
        }

        page.Button("Wz_AddDisk", () =>
        {
            var disk = new DiskDraft { Storage = _data.ImageStorages.FirstOrDefault()?.Id ?? "" };
            _d.Disks.Add(disk);
            _d.SetDiskBus(disk, DiskOptions.BusOf(_d.Disks[0].Slot));
            page.Window.Rebuild();
        });
    }

    private string? ValidateDisks()
    {
        var slots = _d.Disks.Select(d => d.Slot).Concat(_d.CdSlots()).ToList();
        if (slots.Distinct().Count() != slots.Count) return Loc.T("Wz_DuplicateSlot");
        foreach (var d in _d.Disks)
        {
            if (d.Storage.Length == 0) return Loc.T("Wz_PickStorage", d.Slot);
            if (WizardChecks.Size(d.SizeGib) is { } problem) return problem;
        }

        return null;
    }

    private void Cpu(WizardPage page)
    {
        page.Number("HwEd_Sockets", () => _d.Sockets, v => _d.Sockets = v);
        page.Number("HwEd_Cores", () => _d.Cores, v => _d.Cores = v,
            _data.HostCpus > 0 ? Loc.T("HostLimit_Cores", _data.HostCpus, _data.HostSockets) : null, check: ValidateCpu);
        page.Live(() => int.TryParse(_d.Sockets, out var sockets) && int.TryParse(_d.Cores, out var cores) ? Loc.T("Gs_TotalCores", (long)sockets * cores) : null);
        page.Choice("HwEd_CpuType", [("", Loc.T("HwEd_CpuDefault", VmDraft.DefaultCpuType)), .. _data.CpuModels],
            () => _d.CpuType, v => _d.CpuType = v);
        page.Check("HwEd_Numa", () => _d.Numa, v => _d.Numa = v, advanced: true);
    }

    private string? ValidateCpu()
    {
        if (!(int.TryParse(_d.Sockets, out var s) && s >= 1 && int.TryParse(_d.Cores, out var c) && c is >= 1 and <= 256))
            return Loc.T("GuestSettings_CoresMin");

        // 소켓 × 코어가 노드의 논리 CPU 수를 넘으면 Proxmox 가 VM 시작을 거부한다(간편 하드웨어 탭과 같은 검사)
        return _data.HostCpus > 0 && (long)s * c > _data.HostCpus
            ? Loc.T("HostLimit_TooManyCores", (long)s * c, _data.HostCpus)
            : null;
    }

    private string CpuSummary()
    {
        var (sockets, cores) = (int.Parse(_d.Sockets), int.Parse(_d.Cores));
        return Join(Loc.T("Hw_ProcessorsValue", (long)sockets * cores, sockets, cores), _d.CpuType.Length > 0 ? _d.CpuType : VmDraft.DefaultCpuType);
    }

    private void Memory(WizardPage page)
    {
        page.Number("HwEd_MemoryMiB", () => _d.Memory, v => _d.Memory = v,
            _data.HostMemoryMiB > 0 ? Loc.T("Wz_HostMemory", _data.HostMemoryMiB) : null, check: MemoryProblem);
        page.Number("HwEd_MinMemory", () => _d.Balloon, v => _d.Balloon = v, Loc.T("Wz_MinMemoryHint"), true, BalloonProblem);
        page.Check("HwEd_Ballooning", () => _d.Ballooning, v => _d.Ballooning = v, advanced: true);
    }

    private string? ValidateMemory()
    {
        return MemoryProblem() ?? BalloonProblem();
    }

    private string? MemoryProblem()
    {
        return int.TryParse(_d.Memory, out var m) && m >= 16 ? null : Loc.T("HwEd_MemoryMin", 16);
    }

    private string? BalloonProblem()
    {
        return _d.Balloon.Length == 0 || int.TryParse(_d.Balloon, out var b) && b >= 1 && int.TryParse(_d.Memory, out var m) && b <= m
            ? null
            : Loc.T("HwEd_BalloonRange");
    }

    private void Network(WizardPage page)
    {
        page.Check("Wz_NoNetwork", () => _d.NoNetwork, v => _d.NoNetwork = v, rebuild: true);
        if (_d.NoNetwork) return;
        page.Choice("GuestSettingsWindow_17", _data.Bridges, () => _d.Bridge, v => _d.Bridge = v);
        page.Number("GuestSettingsWindow_21", () => _d.Vlan, v => _d.Vlan = v, Loc.T("HwEd_NoVlan"), check: () => WizardChecks.Vlan(_d.Vlan));
        page.Check("FirewallWindow_01", () => _d.Firewall, v => _d.Firewall = v);
        page.Choice("GuestSettingsWindow_18", DeviceEditors.NicModels, () => _d.NicModel, v => _d.NicModel = v);
        page.Text("GuestSettingsWindow_19", () => _d.Mac, v => _d.Mac = v, Loc.T("HwEd_MacAuto"), check: () => WizardChecks.Mac(_d.Mac));
    }

    private string? ValidateNetwork()
    {
        return _d.NoNetwork ? null : WizardChecks.Network(_d.Bridge, _d.Vlan, _d.Mac);
    }

    private string NetworkSummary()
    {
        return _d.NoNetwork
            ? Loc.T("Wz_NoNetwork")
            : Join(_d.Bridge, LabelOf(DeviceEditors.NicModels, _d.NicModel), _d.Vlan.Length > 0 ? $"VLAN {_d.Vlan}" : null,
                _d.Mac, _d.Firewall ? Loc.T("FirewallWindow_01") : null);
    }

    private void Confirm(WizardPage page)
    {
        page.Summary(_d.BuildParams(_data.FormatOf));
        page.Check("Wz_StartAfter", () => _d.Start, v => _d.Start = v, rebuild: true);
    }
}
