using System.Diagnostics;
using System.Globalization;
using System.Net.Sockets;
using Avalonia.Controls;
using ProxmoxClient.UI.Localization;
using ProxmoxClient.UI.Services;
using ProxmoxClient.UI.Views.Shared;
using ProxmoxClient.Core.Api;
using ProxmoxClient.Core.Models;

namespace ProxmoxClient.UI.Views.Create;

/// <summary>
///     CT 만들기 마법사(웹 UI lxc/CreateWizard.js) — 일반·템플릿·디스크·CPU·메모리·네트워크·DNS·확인.
///     값 조립은 <see cref="CtDraft" />, 이 클래스는 단계 화면과 검사만 맡는다.
/// </summary>
internal sealed class CtWizard(ServerSession session, string? preferredNode)
{
    private const int MaxMounts = 256;

    private static readonly (string, string)[] V4Modes = [("static", "Wz_Static"), ("dhcp", "DHCP")];

    private static readonly (string, string)[] V6Modes =
        [("static", "Wz_Static"), ("dhcp", "DHCP"), ("auto", "SLAAC")];

    private readonly CtDraft _d = new();
    private IReadOnlyList<(string Value, string Label)> _nodes = [];
    private WizardView? _view;
    private WizardData _data = new(session, "");

    /// <summary>
    ///     마법사 화면을 만든다(앱 화면 스택에 넣어 연다). 노드 목록은 화면이 뜬 뒤에 읽는다 — 먼저 읽고 열면 그동안 아무 반응이 없다.
    /// </summary>
    /// <param name="node">먼저 고를 노드 — 꺼져 있거나 null 이면 여유 메모리가 가장 큰 노드.</param>
    public static Control Create(ServerSession session, string? node = null)
    {
        var wizard = new CtWizard(session, node);
        return wizard._view = new WizardView(session, Loc.T("Wz_CreateCt"), wizard.Steps(), wizard.StartAsync, wizard.CreateAsync);
    }

    private async Task StartAsync()
    {
        _nodes = await WizardData.NodesAsync(session.Api, preferredNode);
        await LoadNodeAsync(_nodes[0].Value);
    }

    private async Task LoadNodeAsync(string node)
    {
        var data = _data = await WizardData.LoadAsync(session, node);
        data.ContentLoaded += () =>
        {
            // 그 사이 노드를 바꿨으면 버리고, 목록을 쓰는 단계를 보고 있을 때만 다시 그린다(다른 단계에서 다시 그리면 입력 중인 칸의 키보드가 닫힌다)
            if (data == _data && _view?.CurrentStepKey == "Wz_Template") _view.Rebuild();
        };
        _d.Node = node;
        if (_d.VmId.Length == 0) _d.VmId = _data.NextId;
        var root = _data.RootStorages.FirstOrDefault()?.Id ?? string.Empty;
        _d.RootStorage = root;
        foreach (var m in _d.Mounts) m.Storage = root;
        _d.Bridge = _data.Bridges.FirstOrDefault().Value ?? string.Empty;
        _d.Template = string.Empty;
    }

    private Task<PveResource> CreateAsync()
    {
        return WizardData.CreateAsync(session.Api, _d.Node, ResourceKind.Lxc, _d.BuildParams(), _d.Hostname.Trim());
    }

    private IReadOnlyList<WizardStep> Steps()
    {
        return
        [
            new WizardStep { TitleKey = "Wz_General", Build = General, Prepare = () => _data.CheckIdAsync(_d.VmId),
                Validate = ValidateGeneral, Summary = () => VmWizard.Join(_d.Node, _d.VmId, _d.Hostname, _d.Pool, _d.Tags,
                    _d.Unprivileged ? Loc.T("Wz_Unprivileged") : Loc.T("Guest2_Privileged"), _d.AddToHa ? Loc.T("Bk_AddToHa") : null) },
            new WizardStep { TitleKey = "Wz_Template", Build = Template, Validate = ValidateTemplate, Summary = () => _d.Template },
            new WizardStep { TitleKey = "Wz_Disks", Build = Disks, Validate = ValidateDisks, Summary = DisksSummary },
            new WizardStep { TitleKey = "Wz_Cpu", Build = Cpu, Validate = ValidateCpu, Summary = () => $"{Loc.T("HwEd_Cores")} {(_d.Cores.Length > 0 ? _d.Cores : Loc.T("Ct_Unlimited"))}" },
            new WizardStep { TitleKey = "Wz_Memory", Build = Memory, Validate = ValidateMemory,
                Summary = () => $"{_d.Memory} MiB · {Loc.T("Ct_Swap")} {_d.Swap} MiB" },
            new WizardStep { TitleKey = "Wz_Network", Build = Network, Validate = ValidateNetwork, Summary = NetworkSummary },
            new WizardStep { TitleKey = "Wz_Dns", Build = Dns, Validate = ValidateDns,
                Summary = () => VmWizard.Join(_d.SearchDomain, _d.Nameserver) is { Length: > 0 } dns ? dns : Loc.T("Wz_UseHost") },
            new WizardStep { TitleKey = "Wz_Confirm", Build = Confirm }
        ];
    }

    // ------------------------------------------------------------ 일반 · 템플릿

    private void General(WizardPage page)
    {
        page.Choice("Wz_Node", _nodes, () => _d.Node, node => _ = page.Window.LoadAsync(() => LoadNodeAsync(node)));
        page.Number("Wz_CtId", () => _d.VmId, v => _d.VmId = v, check: () => _data.IdProblem(_d.VmId));
        page.Text("Wz_Hostname", () => _d.Hostname, v => _d.Hostname = v, check: () => WizardChecks.Name(_d.Hostname));
        page.Check("Wz_Unprivileged", () => _d.Unprivileged, v => _d.Unprivileged = v, rebuild: true);
        page.Check("Wz_Nesting", () => _d.Unprivileged && _d.Nesting, v => _d.Nesting = v,
            enabled: _d.Unprivileged);
        page.Choice("Table_Pool", [("", "Common_None"), .. _data.Pools], () => _d.Pool, v => _d.Pool = v);
        page.Password("Wz_Password", () => _d.Password, v => _d.Password = v,
            () => _d.Password.Length is > 0 and < CtDraft.MinPasswordLength ? Loc.T("Ct_PasswordShort", CtDraft.MinPasswordLength) : null);
        page.Password("Wz_ConfirmPassword", () => _d.ConfirmPassword, v => _d.ConfirmPassword = v,
            () => _d.Password != _d.ConfirmPassword ? Loc.T("Ct_PasswordMismatch") : null);
        page.SshKeys("Wz_SshKeys", () => _d.SshKeys, v => _d.SshKeys = v, Loc.T("Wz_SshKeysHint"));
        if (_data.CanAddToHa) page.Check("Bk_AddToHa", () => _d.AddToHa, v => _d.AddToHa = v, advanced: true);
        page.Tags(() => _d.Tags, v => _d.Tags = v);
    }

    private string? ValidateGeneral()
    {
        return _data.IdProblem(_d.VmId) ?? WizardChecks.Name(_d.Hostname)
            ?? (_d.PasswordProblem() is { } key ? Loc.T(key, CtDraft.MinPasswordLength) : null)
            ?? WizardChecks.SshKeys(_d.SshKeys) ?? WizardChecks.Tags(_d.Tags);
    }

    private void Template(WizardPage page)
    {
        page.File("Wz_Template", () => _data, "vztmpl", () => _d.Template, v => _d.Template = v);
    }

    private string? ValidateTemplate()
    {
        return _data.HasFile("vztmpl", _d.Template) ? null : Loc.T("Wz_PickTemplate");
    }

    // ------------------------------------------------------------ 디스크

    private void Disks(WizardPage page)
    {
        var storages = PlaceChoices.Of(_data.RootStorages);
        page.Section("Wz_RootDisk");
        page.Choice("Table_Storage", storages, () => _d.RootStorage, v => _d.RootStorage = v);
        page.Number("HwEd_DiskSizeGib", () => _d.RootSizeGib, v => _d.RootSizeGib = v,
            check: () => WizardChecks.Size(_d.RootSizeGib), decimals: true);
        foreach (var m in _d.Mounts.ToList())
        {
            page.Section(Loc.T("Wz_MountTitle", m.Id));
            page.Choice("Table_Storage", storages, () => m.Storage, v => m.Storage = v);
            page.Number("HwEd_DiskSizeGib", () => m.SizeGib, v => m.SizeGib = v, check: () => WizardChecks.Size(m.SizeGib), decimals: true);
            page.Text("Wz_MountPath", () => m.Path, v => m.Path = v, Loc.T("Wz_MountPathHint"), check: () => PathProblem(m));
            page.Check("HwEd_Backup", () => m.Backup, v => m.Backup = v);
            page.Button("Wz_RemoveDisk", () =>
            {
                _d.Mounts.Remove(m);
                page.Window.Rebuild();
            });
        }

        if (_d.Mounts.Count >= MaxMounts) return;
        page.Button("Wz_AddMount", () =>
        {
            var used = _d.Mounts.Select(x => x.Id).ToHashSet(StringComparer.Ordinal);
            var id = Enumerable.Range(0, MaxMounts).Select(i => $"mp{i}").First(s => !used.Contains(s));
            _d.Mounts.Add(new MountDraft { Id = id, Storage = _d.RootStorage });
            page.Window.Rebuild();
        });
    }

    private string? ValidateDisks()
    {
        if (_d.RootStorage.Length == 0) return Loc.T("Wz_PickStorage", "rootfs");
        if (WizardChecks.Size(_d.RootSizeGib) is { } rootProblem) return rootProblem;
        foreach (var m in _d.Mounts)
        {
            if (m.Storage.Length == 0) return Loc.T("Wz_PickStorage", m.Id);
            if ((WizardChecks.Size(m.SizeGib) ?? PathProblem(m)) is { } problem) return problem;
        }

        return _d.Mounts.Select(m => m.Path.Trim()).Distinct().Count() == _d.Mounts.Count
            ? null
            : Loc.T("Wz_DuplicatePath");
    }

    /// <summary>값은 property string(mp=…)에 그대로 들어간다 — 쉼표 등 서버가 받지 않는 경로는 미리 막는다.</summary>
    private static string? PathProblem(MountDraft mount)
    {
        return GuestInputChecks.IsMountPath(mount.Path.Trim()) ? null : Loc.T("Ct_MountPathRules");
    }

    private string DisksSummary()
    {
        return string.Join('\n', _d.Mounts.Select(m => $"{m.Id}: {m.Storage} · {m.SizeGib} GiB · {m.Path}")
            .Prepend($"rootfs: {_d.RootStorage} · {_d.RootSizeGib} GiB"));
    }

    // ------------------------------------------------------------ CPU · 메모리

    private void Cpu(WizardPage page)
    {
        page.Number("HwEd_Cores", () => _d.Cores, v => _d.Cores = v,
            _data.HostCpus > 0 ? Loc.T("Gs_CtCoresHint", _data.HostCpus) : Loc.T("Ct_CoresHint"), check: CoresProblem);
        page.Number("Wz_CpuLimit", () => _d.CpuLimit, v => _d.CpuLimit = v, Loc.T("Wz_CpuLimitHint"), true, CpuLimitProblem, decimals: true);
        page.Number("Wz_CpuUnits", () => _d.CpuUnits, v => _d.CpuUnits = v, Loc.T("Wz_CpuUnitsHint"), true, CpuUnitsProblem);
    }

    private string? ValidateCpu()
    {
        return CoresProblem() ?? CpuLimitProblem() ?? CpuUnitsProblem();
    }

    private string? CoresProblem()
    {
        return GuestInputChecks.IsCtCores(_d.Cores) ? null : Loc.T("Ct_CoresRange");
    }

    private string? CpuLimitProblem()
    {
        return _d.CpuLimit.Length == 0 || double.TryParse(_d.CpuLimit, NumberStyles.Float, CultureInfo.InvariantCulture, out var limit)
            && limit is >= 0 and <= 8192
            ? null
            : Loc.T("Wz_CpuLimitHint");
    }

    private string? CpuUnitsProblem()
    {
        return _d.CpuUnits.Length == 0 || int.TryParse(_d.CpuUnits, out var u) && u is >= 1 and <= 10000 ? null : Loc.T("Wz_CpuUnitsHint");
    }

    private void Memory(WizardPage page)
    {
        page.Number("HwEd_MemoryMiB", () => _d.Memory, v => _d.Memory = v,
            _data.HostMemoryMiB > 0 ? Loc.T("Wz_HostMemory", _data.HostMemoryMiB) : null, check: MemoryProblem);
        page.Number("Wz_SwapMiB", () => _d.Swap, v => _d.Swap = v, check: SwapProblem);
    }

    private string? ValidateMemory()
    {
        return MemoryProblem() ?? SwapProblem();
    }

    private string? MemoryProblem()
    {
        return int.TryParse(_d.Memory, out var m) && m >= 16 ? null : Loc.T("HwEd_MemoryMin", 16);
    }

    private string? SwapProblem()
    {
        return int.TryParse(_d.Swap, out _) ? null : Loc.T("Wz_SwapMin");
    }

    // ------------------------------------------------------------ 네트워크 · DNS · 확인

    private void Network(WizardPage page)
    {
        page.Text("Table_Name", () => _d.NetName, v => _d.NetName = v, check: () => WizardChecks.NetName(_d.NetName));
        page.Text("GuestSettingsWindow_19", () => _d.Mac, v => _d.Mac = v, Loc.T("HwEd_MacAuto"), check: () => WizardChecks.Mac(_d.Mac));
        page.Choice("GuestSettingsWindow_17", _data.Bridges, () => _d.Bridge, v => _d.Bridge = v);
        page.Number("GuestSettingsWindow_21", () => _d.Vlan, v => _d.Vlan = v, Loc.T("HwEd_NoVlan"), check: () => WizardChecks.Vlan(_d.Vlan));
        page.Check("FirewallWindow_01", () => _d.Firewall, v => _d.Firewall = v);
        page.Section("Wz_IPv4");
        page.Choice("Wz_IpMode", V4Modes, () => _d.V4Mode, v => _d.V4Mode = v, rebuild: true);
        if (_d.V4Mode == "static")
        {
            page.Text("Wz_IpCidr", () => _d.Ip, v => _d.Ip = v, Loc.T("Guest2_NoIpHint", WizardChecks.CidrExample(AddressFamily.InterNetwork)), check: IpProblem);
            page.Text("Wz_Gateway", () => _d.Gateway, v => _d.Gateway = v, check: GatewayProblem);
        }

        page.Section("Wz_IPv6");
        page.Choice("Wz_IpMode", V6Modes, () => _d.V6Mode, v => _d.V6Mode = v, rebuild: true);
        if (_d.V6Mode != "static") return;
        page.Text("Wz_IpCidr", () => _d.Ip6, v => _d.Ip6 = v, Loc.T("Guest2_NoIpHint", WizardChecks.CidrExample(AddressFamily.InterNetworkV6)), check: Ip6Problem);
        page.Text("Wz_Gateway", () => _d.Gateway6, v => _d.Gateway6 = v, check: Gateway6Problem);
    }

    private string? ValidateNetwork()
    {
        return WizardChecks.NetName(_d.NetName) ?? WizardChecks.Network(_d.Bridge, _d.Vlan, _d.Mac) ?? (_d.V4Mode == "static" ? IpProblem() ?? GatewayProblem() : null)
            ?? (_d.V6Mode == "static" ? Ip6Problem() ?? Gateway6Problem() : null);
    }

    private string? IpProblem() => WizardChecks.Cidr(_d.Ip, AddressFamily.InterNetwork);

    private string? GatewayProblem() => WizardChecks.Gateway(_d.Gateway, AddressFamily.InterNetwork);

    private string? Ip6Problem() => WizardChecks.Cidr(_d.Ip6, AddressFamily.InterNetworkV6);

    private string? Gateway6Problem() => WizardChecks.Gateway(_d.Gateway6, AddressFamily.InterNetworkV6);

    private string NetworkSummary()
    {
        return VmWizard.Join(_d.NetName, _d.Bridge, _d.Vlan.Length > 0 ? $"VLAN {_d.Vlan}" : null, _d.Mac,
            _d.Firewall ? Loc.T("FirewallWindow_01") : null, Address("IPv4", _d.V4Mode, _d.Ip), Address("IPv6", _d.V6Mode, _d.Ip6));
    }

    private static string Address(string family, string mode, string ip)
    {
        return $"{family} {(mode == "dhcp" ? "DHCP" : mode == "auto" ? "SLAAC" : ip.Trim().Length > 0 ? ip.Trim() : Loc.T("Common_None"))}";
    }

    private void Dns(WizardPage page)
    {
        page.Note(Loc.T("Wz_DnsHostNote"));
        page.Text("Wz_SearchDomain", () => _d.SearchDomain, v => _d.SearchDomain = v, check: () => WizardChecks.SearchDomain(_d.SearchDomain));
        page.Text("Wz_DnsServers", () => _d.Nameserver, v => _d.Nameserver = v, Loc.T("Wz_TagsHint"), check: () => WizardChecks.DnsServers(_d.Nameserver));
    }

    private string? ValidateDns()
    {
        return WizardChecks.SearchDomain(_d.SearchDomain) ?? WizardChecks.DnsServers(_d.Nameserver);
    }

    private void Confirm(WizardPage page)
    {
        var values = _d.BuildParams().ToDictionary(kv => kv.Key, kv => kv.Key == "password" ? "********" : kv.Value);
        page.Summary(values);
        page.Check("Wz_StartAfter", () => _d.Start, v => _d.Start = v, rebuild: true);
    }
}
