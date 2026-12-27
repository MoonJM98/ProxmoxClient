using System.Text.Json;
using ProxmoxClient.Core.Models;
using ProxmoxClient.Presentation.Create;
using ProxmoxClient.Presentation.Guest.Hardware;
using ProxmoxClient.Presentation.Guest.Tabs;
using ProxmoxClient.Presentation.Shared;

namespace ProxmoxClient.Core.Tests;

/// <summary>게스트 설정 창이 서버에 보낼 값, 사용량 그래프.</summary>
public sealed class HardwareTests
{
    private static Dictionary<string, string> AgentForm(string raw, params (string Key, string Value)[] changed)
    {
        var values = OptionEditors.Agent("agent").Fields(raw, new Dictionary<string, string>())
            .ToDictionary(f => f.Key, f => f.Initial);
        foreach (var (key, value) in changed) values[key] = value;
        return values;
    }

    [Theory]
    [InlineData("")]
    [InlineData("0")]
    [InlineData("1")]
    [InlineData("1,sync-time-on-resume=1,foo=bar")]
    [InlineData("enabled=1,freeze-fs-on-backup=0,type=isa")]
    [InlineData("1,guest-fsfreeze=1,fstrim_cloned_disks=on")]
    public void AgentUntouchedStaysAsIs(string raw)
    {
        Assert.Equal(raw, OptionEditors.FormatAgent(raw, AgentForm(raw)));
    }

    [Theory]
    [InlineData("1,sync-time-on-resume=1,foo=bar", "fstrim_cloned_disks", "1", "1,sync-time-on-resume=1,foo=bar,fstrim_cloned_disks=1")]
    [InlineData("1,foo=bar", "enabled", "0", "0,foo=bar")]
    [InlineData("", "enabled", "1", "1")]
    [InlineData("", "fstrim_cloned_disks", "1", "0,fstrim_cloned_disks=1")]
    [InlineData("1,sync-time-on-resume=1", "sync-time-on-resume", "0", "1")]
    [InlineData("1,freeze-fs-on-backup=0", "freeze-fs-on-backup", "1", "1")]
    [InlineData("1,freeze-fs=0", "freeze-fs-on-backup", "1", "1")]
    [InlineData("1,guest-fsfreeze=0", "fstrim_cloned_disks", "1", "1,freeze-fs-on-backup=0,fstrim_cloned_disks=1")]
    [InlineData("1,type=isa", "type", "", "1")]
    public void AgentChangesOnlyTheTouchedField(string raw, string key, string value, string expected)
    {
        Assert.Equal(expected, OptionEditors.FormatAgent(raw, AgentForm(raw, (key, value))));
    }

    [Fact]
    public void AgentKeepsWhatTheServerDoesNotOffer()
    {
        // 옛 서버에서는 시각 맞추기 칸이 없다
        var values = AgentForm("1,sync-time-on-resume=1", ("fstrim_cloned_disks", "1"));
        values.Remove("sync-time-on-resume");
        Assert.Equal("1,sync-time-on-resume=1,fstrim_cloned_disks=1", OptionEditors.FormatAgent("1,sync-time-on-resume=1", values));
    }

    [Theory]
    [InlineData("nesting=1,force_rw_sys=1", "nesting", "1", "nesting=1,force_rw_sys=1")]
    [InlineData("nesting=1,force_rw_sys=1", "nesting", "0", "force_rw_sys=1")]
    [InlineData("mount=nfs;ext4", "cifs", "1", "mount=ext4;nfs;cifs")]
    [InlineData("mount=nfs;ext4", "nfs", "0", "mount=ext4")]
    [InlineData("mount=ext4;nfs", "keyctl", "1", "mount=ext4;nfs,keyctl=1")]
    public void CtFeaturesKeepWhatTheFormDoesNotShow(string raw, string key, string value, string expected)
    {
        var values = new Dictionary<string, string>
        {
            ["nesting"] = raw.Contains("nesting=1") ? "1" : "0", ["keyctl"] = "0", ["fuse"] = "0", ["mknod"] = "0",
            ["nfs"] = raw.Contains("nfs") ? "1" : "0", ["cifs"] = "0", [key] = value
        };
        Assert.Equal(expected, OptionEditors.FormatFeatures(raw, values));
    }

    [Theory]
    [InlineData("", "disk,network,usb", "")]
    [InlineData("1", "usb,disk,network", "1")]
    [InlineData("disk,cloudinit", "disk,cloudinit", "disk,cloudinit")]
    [InlineData("disk,cloudinit", "disk,cloudinit,cpu", "disk,cpu,cloudinit")]
    [InlineData("disk,network", "", "0")]
    [InlineData("0", "", "0")]
    public void HotplugKeepsWhatTheAppDoesNotKnow(string raw, string chosen, string expected)
    {
        Assert.Equal(expected, OptionEditors.FormatHotplug(raw, chosen));
    }

    [Theory]
    [InlineData("q35", "pc-q35-9.2", "virtio", "pc-q35-9.2,viommu=virtio,aw-bits=48,enable-s3=1")]
    [InlineData("q35", "pc-q35-9.2", "intel", "pc-q35-9.2,viommu=intel,enable-s3=1")] // 주소 폭은 vIOMMU 종류에 딸린 값
    [InlineData("q35", "", "", "q35,enable-s3=1")]
    [InlineData("", "", "", "pc,enable-s3=1")]
    public void MachineKeepsWhatTheFormDoesNotShow(string type, string version, string viommu, string expected)
    {
        var machine = PropertyString.Parse("pc-q35-9.2,viommu=virtio,aw-bits=48,enable-s3=1", "type");
        Assert.Equal(expected, SystemEditors.FormatMachine(machine, type, version, viommu));
    }

    [Fact]
    public void ArmMachineStaysVirt()
    {
        var machine = PropertyString.Parse("virt,viommu=virtio", "type");
        Assert.Equal("virt,viommu=virtio", SystemEditors.FormatMachine(machine, "", "", "virtio", "virt"));
        Assert.Equal("", SystemEditors.FormatMachine(machine, "", "", "", "virt"));
    }

    [Theory]
    [InlineData("mode", "raw", "0000:01:00,pcie=1,driver=keep,legacy-igd=1,romfile=gpu.rom")]
    [InlineData("rombar", "0", "0000:01:00,pcie=1,driver=keep,legacy-igd=1,romfile=gpu.rom,rombar=0")]
    [InlineData("pcie", "0", "0000:01:00,driver=keep,legacy-igd=1,romfile=gpu.rom")]
    [InlineData("multifunction", "0", "0000:01:00.0,pcie=1,driver=keep,legacy-igd=1,romfile=gpu.rom")]
    [InlineData("mode", "mapped", "pcie=1,driver=keep,legacy-igd=1,romfile=gpu.rom,mapping=gpu1")]
    public void PciKeepsWhatTheFormDoesNotShow(string key, string value, string expected)
    {
        var pci = PropertyString.Parse("0000:01:00,pcie=1,driver=keep,legacy-igd=1,romfile=gpu.rom", "host");
        var values = new Dictionary<string, string>
        {
            ["mode"] = "raw", ["mapping"] = "gpu1", ["host"] = "0000:01:00.0", ["multifunction"] = "1", ["pcie"] = "1", ["rombar"] = "1", [key] = value
        };
        Assert.Equal(expected, PassthroughEditors.FormatPci(values, pci));
    }

    [Theory]
    [InlineData("model", "virtio", "virtio=BC:24:11:AA:BB:CC,bridge=vmbr0,firewall=1,trunks=10;20,host-tunnel=1")]
    [InlineData("tag", "30", "virtio=BC:24:11:AA:BB:CC,bridge=vmbr0,firewall=1,trunks=10;20,host-tunnel=1,tag=30")]
    [InlineData("firewall", "0", "virtio=BC:24:11:AA:BB:CC,bridge=vmbr0,trunks=10;20,host-tunnel=1")]
    [InlineData("model", "e1000", "e1000=BC:24:11:AA:BB:CC,bridge=vmbr0,firewall=1,trunks=10;20")] // host-tunnel 은 VirtIO 만
    [InlineData("mac", "", "virtio,bridge=vmbr0,firewall=1,trunks=10;20,host-tunnel=1")]
    public void NetworkKeepsWhatTheFormDoesNotShow(string key, string value, string expected)
    {
        var net = PropertyString.Parse("virtio=BC:24:11:AA:BB:CC,bridge=vmbr0,firewall=1,trunks=10;20,host-tunnel=1");
        var values = new Dictionary<string, string>
        {
            ["model"] = "virtio", ["mac"] = "BC:24:11:AA:BB:CC", ["bridge"] = "vmbr0", ["firewall"] = "1", [key] = value
        };
        Assert.Equal(expected, DeviceEditors.FormatNetwork(values, net));
    }

    [Theory]
    [InlineData("**********", "", "0", "**********")]
    [InlineData("**********", "new", "0", "new")]
    [InlineData("**********", "", "1", "")]
    [InlineData("", "", null, "")]
    public void CloudInitPasswordIsClearedOnlyOnPurpose(string raw, string typed, string? clear, string sent)
    {
        var values = new Dictionary<string, string> { ["password"] = typed };
        if (clear is not null) values["clear"] = clear;
        var editor = OptionEditors.Password("cipassword", "CloudInit_Password");
        Assert.Equal(raw.Length > 0, editor.Fields(raw, new Dictionary<string, string>()).Any(field => field.Key == "clear"));
        Assert.Equal(sent, editor.Build(values, raw)["cipassword"]);
    }

    [Fact]
    public void CloudInitRevertsOnlyItsOwnKey()
    {
        // 같은 줄이라도 네트워크 카드(netN)의 변경까지 되돌리면 안 된다
        Assert.All(CloudInitOptions.All, option => Assert.Equal([option.Key], option.KeysForPending));
    }

    [Fact]
    public void BootOrderTextReadsTheOldFormat()
    {
        var boot = GuestOptions.All.First(option => option.Key == "boot");
        var config = new Dictionary<string, string> { ["bootdisk"] = "scsi0", ["scsi0"] = "local-lvm:vm-100-disk-0", ["net0"] = "virtio,bridge=vmbr0" };
        Assert.Equal("scsi0, net0", OptionRow.TextOf(boot, "cdn", config));
        Assert.Equal("net0, scsi0", OptionRow.TextOf(boot, "order=net0;scsi0", config));
    }

    [Fact]
    public void GuestFirewallFollowsTheGuest()
    {
        var guest = new PveResource { VmId = 100, Kind = ResourceKind.Qemu, Node = "pve1" };
        var scope = FirewallScope.ForGuest(guest);
        guest.CopyFrom(new PveResource { VmId = 100, Kind = ResourceKind.Qemu, Node = "pve2" });
        Assert.Equal("nodes/pve2/qemu/100/firewall", scope.BasePath);
    }

    [Theory]
    [InlineData("", null, true)]
    [InlineData("64", "64", true)]
    [InlineData("0", "0", false)]
    [InlineData("9000", "9000", false)]
    public void CtCoresMayBeEmpty(string cores, string? sent, bool ok)
    {
        Assert.Equal(sent, new CtDraft { Cores = cores }.BuildParams().GetValueOrDefault("cores"));
        Assert.Equal(ok, GuestInputChecks.IsCtCores(cores));
    }

    [Fact]
    public void UsageIsSplitByUnitAndDirection()
    {
        var history = new UsageHistory("hour", [new RrdSample { Cpu = 0.5, Mem = 1, MaxMem = 4, NetIn = 10, NetOut = 20, DiskRead = 30, DiskWrite = 40 }]);

        Assert.Equal(["CPU", "MainWindow_19", "Graph_Network", "Graph_DiskIo"], history.Graphs.Select(g => g.Title));
        Assert.Equal([50.0, 1, 4, 10, 20, 30, 40], history.Graphs.SelectMany(g => g.Lines).Select(line => line.Values.Single()!.Value));
    }

    [Fact]
    public void OneDirectionAloneIsStillDrawn()
    {
        var graph = Assert.Single(new UsageHistory("hour", [new RrdSample { NetIn = 10 }, new RrdSample { NetIn = 12 }]).Graphs);

        Assert.Equal([10, 12], graph.Lines[0].Values);
        Assert.Equal([null, null], graph.Lines[1].Values);
    }

    [Fact]
    public void StoppedGuestHasNothingToDraw()
    {
        Assert.Empty(new UsageHistory("hour", [new RrdSample { MaxMem = 4 }]).Graphs);
    }

    [Theory]
    [InlineData(true, "", "vmbr1")]
    [InlineData(true, "사무실망\n2층\n", "vmbr1 · 사무실망")]
    [InlineData(false, "", "vmbr1 · Tables_State_inactive")]
    [InlineData(false, "0123456789012345678901234567890123456789끝", "vmbr1 · Tables_State_inactive · 0123456789012345678901234567890123456789…")]
    public void BridgeLabelShowsStateAndFirstLineOfNote(bool active, string comments, string expected)
    {
        Assert.Equal(expected, BridgeChoices.Label(new NodeBridge("vmbr1", active, comments)));
    }

    [Theory]
    [InlineData("ip", "192.168.0.10", false)]
    [InlineData("ip", "192.168.0.10/24", true)]
    [InlineData("ip", "", true)]
    [InlineData("ip", "manual", true)]
    [InlineData("ip", "2001:db8::10/64", false)]
    [InlineData("ip6", "192.168.0.10/24", false)]
    [InlineData("ip6", "2001:db8::10/64", true)]
    [InlineData("gw", "192.168.0", false)]
    [InlineData("gw", "192.168.0.1", true)]
    [InlineData("gw6", "192.168.0.1", false)]
    public void StaticAddressIsCheckedByFamily(string key, string text, bool ok)
    {
        var field = OptionEditors.IpFields(PropertyString.Empty, string.Empty).Single(f => f.Key == key);
        Assert.Equal(ok, field.Check!(text) is null);
    }

    [Theory]
    [InlineData("ip=dhcp,ip6=auto", "v4 v6")]
    [InlineData("ip=10.0.0.5/24,gw=10.0.0.1,ip6=dhcp", "v4 ip gw v6")]
    [InlineData("", "v4 ip gw v6 ip6 gw6")]
    public void AddressFieldsShowOnlyForStatic(string raw, string shown)
    {
        var fields = OptionEditors.IpFields(PropertyString.Parse(raw), string.Empty);
        var values = fields.ToDictionary(f => f.Key, f => f.Initial);
        Assert.Equal(shown, string.Join(' ', fields.Where(f => f.VisibleWhen?.Invoke(values) != false).Select(f => f.Key)));
        Assert.Equal(raw, OptionEditors.FormatIpConfig(values));
    }

    [Theory]
    [InlineData("info status", true)]
    [InlineData("help info", true)]
    [InlineData("?", true)]
    [InlineData("info status\nquit", false)]
    [InlineData("info\tstatus", false)]
    [InlineData("i /b 0x60", false)] // I/O 포트를 읽는 다른 명령
    [InlineData("information", false)]
    [InlineData("INFO status", false)]
    [InlineData("stop", false)]
    public void OnlyPlainQueriesSkipConfirmation(string command, bool query)
    {
        Assert.Equal(query, MonitorCommands.IsQuery(command));
    }

    [Theory]
    [InlineData("lvm", "formats", """{"default":"qcow2","supported":["raw","qcow2"]}""", "qcow2 raw", "qcow2", "raw")] // 스냅숏 체인을 켠 LVM
    [InlineData("zfspool", "formats", """{"default":"raw","supported":["subvol","raw"]}""", "raw", "", "")]
    [InlineData("dir", "format", """{"raw":1,"vmdk":1,"subvol":1,"qcow2":1}, raw""", "qcow2 raw vmdk", "qcow2", "raw")] // 옛 서버
    [InlineData("nfs", "", "", "qcow2 raw vmdk", "qcow2", "raw")]
    [InlineData("rbd", "", "", "raw", "", "")]
    public void DiskFormatsComeFromTheStorage(string type, string key, string told, string formats, string sent, string sentRaw)
    {
        var storage = StorageInfo.From(new Dictionary<string, string> { ["storage"] = "s", ["type"] = type, [key] = told });

        Assert.Equal(formats, string.Join(' ', storage.Formats));
        Assert.Equal((sent, sentRaw), (storage.FormatToSend(""), storage.FormatToSend("raw")));
        Assert.Equal("raw", storage.FormatChoices("raw")[0].Value); // 옮길 디스크의 지금 형식부터
    }

    [Fact]
    public void ExistingOnlyStorageIsLeftOutForNewVolumes()
    {
        var iscsi = StorageInfo.From(new Dictionary<string, string> { ["storage"] = "lun", ["type"] = "iscsi", ["select_existing"] = "1" });
        var lvm = StorageInfo.From(new Dictionary<string, string> { ["storage"] = "vm", ["type"] = "lvmthin", ["avail"] = "0" });

        Assert.Equal("vm", PlaceChoices.ForNewVolume([iscsi, lvm]).Single().Value);
        Assert.Equal("이동\nGs_StorageSkipped", PlaceChoices.NewVolumeHint([iscsi, lvm], "이동"));
        Assert.Null(PlaceChoices.NewVolumeHint([lvm]));
    }

    [Theory]
    [InlineData("""{"result":[{"name":"lo","ip-addresses":[{"ip-address":"127.0.0.1","prefix":8}]},{"name":"eth0","hardware-address":"bc:24:11:00:00:01","ip-addresses":[{"ip-address":"fe80::1","prefix":64},{"ip-address":"2001:db8::1","prefix":64},{"ip-address":"10.0.0.5","prefix":24}]}]}""",
        "10.0.0.5 2001:db8::1", "fe80::1/64 2001:db8::1/64 10.0.0.5/24")]
    [InlineData("""[{"name":"lo","hwaddr":"00:00:00:00:00:00","inet":"127.0.0.1/8"},{"name":"eth0","hwaddr":"bc:24:11:00:00:01","inet":"10.0.0.5/24","inet6":"fe80::1/64"}]""",
        "10.0.0.5", "10.0.0.5/24 fe80::1/64")]
    [InlineData("""[{"name":"lo"},{"name":"eth0","hardware-address":"bc:24:11:00:00:01"}]""", "", "")]
    public void AddressesComeFromVmAndCtAnswers(string answer, string reachable, string onCard)
    {
        var network = new GuestNetwork(GuestInterface.Parse(JsonDocument.Parse(answer).RootElement));

        Assert.Equal(reachable, string.Join(' ', network.Addresses));
        Assert.Equal(("eth0", "BC:24:11:00:00:01", onCard),
            (network.Interfaces[1].Name, network.Interfaces[1].Mac, string.Join(' ', network.Interfaces[1].Addresses)));
    }

    [Theory]
    [InlineData("scsi0", "local-lvm:vm-100-disk-0,discard=on,size=32G,ssd=1", "32 GiB · local-lvm")]
    [InlineData("scsi0", "file=nas:100/vm-100-disk-0.qcow2,size=512M", "512 MiB · nas")]
    [InlineData("scsi0", "/dev/disk/by-id/scsi-0QEMU:1,size=32G", null)] // 호스트의 디스크를 그대로 붙인 것
    [InlineData("scsi0", "local-lvm:vm-100-disk-0", null)] // 크기를 모른다
    [InlineData("efidisk0", "local-lvm:vm-100-disk-1,efitype=4m,size=528K", "528 KiB · local-lvm")]
    [InlineData("ide2", "local-lvm:vm-100-cloudinit,media=cdrom,size=4M", "4 MiB · local-lvm")]
    [InlineData("ide2", "local:iso/debian.iso,media=cdrom,size=659M", "debian.iso")]
    [InlineData("ide2", "none,media=cdrom", "HwEd_CdNone")]
    [InlineData("net0", "virtio=BC:24:11:AA:BB:CC,bridge=vmbr0,firewall=1,tag=10", "vmbr0 · VLAN 10 · BC:24:11:AA:BB:CC")]
    [InlineData("net0", "e1000=BC:24:11:AA:BB:CC,bridge=vmbr1,link_down=1", "vmbr1 · BC:24:11:AA:BB:CC · Main2_Lost")]
    [InlineData("net0", "virtio=BC:24:11:AA:BB:CC", null)] // 브리지 없는 NAT
    [InlineData("usb0", "host=1234:5678,usb3=1", null)]
    [InlineData("memory", "2048", "2 GiB")]
    public void PhoneListShowsWhatMatters(string key, string value, string? expected)
    {
        var config = GuestPendingConfig.FromRows([new Dictionary<string, string> { ["key"] = key, ["value"] = value }]);
        Assert.Equal(expected, HardwareBrief.Of(HardwareRows.Build(config).Single(row => row.Key == key), config.Current));
    }

    [Theory]
    [InlineData("rootfs", "local-lvm:vm-200-disk-0,size=8G", "8 GiB · local-lvm")]
    [InlineData("mp0", "volume=nas:200/vm-200-disk-1.raw,mp=/mnt/data,backup=1,size=1T", "1 TiB · nas · /mnt/data")]
    [InlineData("mp0", "/mnt/host,mp=/srv/logs", null)]
    [InlineData("cores", "2", "2")]
    [InlineData("cpulimit", "1.5", "Ct_Unlimited · HwEd_CpuLimit 1.5")]
    public void PhoneListShowsWhatMattersOfContainers(string key, string value, string? expected)
    {
        var config = GuestPendingConfig.FromRows([new Dictionary<string, string> { ["key"] = key, ["value"] = value }]);
        Assert.Equal(expected, HardwareBrief.Of(HardwareRows.BuildCt(config).Single(row => row.Keys.Contains(key)), config.Current));
    }
}
