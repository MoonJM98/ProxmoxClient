using ProxmoxClient.Core.Api;
using ProxmoxClient.Core.Formatting;
using ProxmoxClient.Core.Models;
using ProxmoxClient.Core.Profiles;
using ProxmoxClient.Presentation.Create;
using ProxmoxClient.Presentation.Guest;
using ProxmoxClient.Presentation.Guest.Hardware;
using ProxmoxClient.Presentation.Guest.Tabs;
using ProxmoxClient.Presentation.Shared;

namespace ProxmoxClient.Core.Tests;

/// <summary>부팅 장치 없음, 만든 때, 재부팅하면 적용될 변경의 이름, 만들기의 SSH 키와 HA, root@pam 만 되는 장치, 게스트 에이전트의 권한, 템플릿의 작업, CT 기능.</summary>
public sealed class Guest2Tests
{
    private static readonly GuestOption Boot = GuestOptions.All.First(option => option.Key == "boot");

    [Fact]
    public void NoBootDeviceIsNotTheDefaultOrder()
    {
        var config = new Dictionary<string, string> { ["bootdisk"] = "scsi0", ["scsi0"] = "local-lvm:vm-100-disk-0" };
        var none = BootOrder.Format([new BootDevice("scsi0", "", false)]);

        Assert.NotEqual("", none); // 빈 값은 키를 지우라는 뜻이고, 그러면 디스크부터 찾는 기본 순서로 돌아간다
        Assert.Equal("Gs_NoBootDevice", OptionRow.TextOf(Boot, none, config));
        Assert.All(BootOrder.Parse(none, config), device => Assert.False(device.Enabled));
        Assert.Equal("scsi0", OptionRow.TextOf(Boot, "", config));
    }

    [Fact]
    public void MetaTellsWhenTheGuestWasMade()
    {
        static GuestMeta Of(string meta) => GuestMeta.Of(new Dictionary<string, string> { ["meta"] = meta });
        var time = TimeFormatter.Minutes(DateTimeOffset.FromUnixTimeSeconds(1735000000).UtcDateTime);

        Assert.Equal(new GuestMeta(time + " · QEMU 9.2.0", "0b9f3c1e"), Of("creation-qemu=9.2.0,ctime=1735000000,uid=0b9f3c1e"));
        Assert.Equal(new GuestMeta(time, ""), Of("ctime=1735000000")); // CT 에는 QEMU 버전이 없다
        Assert.Equal(new GuestMeta("", ""), GuestMeta.Of(new Dictionary<string, string>()));
    }

    [Fact]
    public void PendingChangesAreNamedAsOnTheScreens()
    {
        static Dictionary<string, string> Row(string key, string? value, string? pending, string? delete = null)
        {
            var row = new Dictionary<string, string> { ["key"] = key };
            if (value is not null) row["value"] = value;
            if (pending is not null) row["pending"] = pending;
            if (delete is not null) row["delete"] = delete;
            return row;
        }

        var vm = GuestPendingConfig.FromRows([
            Row("cores", "4", "6"), Row("sockets", "1", "2"), Row("onboot", "1", null, "1"), Row("name", "web", null), Row("args", null, "-S")]);
        Assert.Equal(["Hw_Processors", "GuestSettingsWindow_03", "args"], PendingChanges.Names(vm, ResourceKind.Qemu));

        var ct = GuestPendingConfig.FromRows([Row("hostname", "dns", "dns2"), Row("net0", "name=eth0", "name=eth1")]);
        Assert.Equal(["MainWindow_40", "net0"], PendingChanges.Names(ct, ResourceKind.Lxc));
    }

    [Theory]
    [InlineData("ssh-ed25519 AAAAC3NzaC1 me@pc\r\n\r\necdsa-sha2-nistp256 AAAAE2Vj\n", null)]
    [InlineData("from=\"10.0.0.0/8\" ssh-rsa AAAAB3Nza phone\nsk-ssh-ed25519@openssh.com AAAAGnNr key", null)]
    [InlineData("", null)]
    [InlineData("-----BEGIN OPENSSH PRIVATE KEY-----\nb3BlbnNzaC1r", "Gs_SshPrivateKey")]
    [InlineData("ssh-rsa AAAAB3Nza\n# ssh-rsa AAAAB3Nza", "Gs_SshBadLine")]
    [InlineData("PuTTY-User-Key-File-3: ssh-ed25519", "Gs_SshBadLine")]
    public void OnlySshPublicKeysAreSent(string text, string? problem)
    {
        Assert.Equal(problem, WizardChecks.SshKeys(text));
    }

    [Fact]
    public void HaIsSentOnlyWhenChosen()
    {
        Assert.False(new CtDraft().BuildParams().ContainsKey("ha-managed")); // 9.0 보다 낮은 서버는 모르는 값이라고 거절한다
        Assert.Equal("1", new CtDraft { AddToHa = true }.BuildParams()["ha-managed"]);
        Assert.False(new VmDraft().BuildParams((_, _) => "").ContainsKey("ha-managed"));
        Assert.Equal("1", new VmDraft { AddToHa = true }.BuildParams((_, _) => "")["ha-managed"]);
    }

    [Theory]
    [InlineData(HardwareItem.Device, "/dev/ttyUSB0", true)]
    [InlineData(HardwareItem.Usb, "host=1234:5678,usb3=1", true)]
    [InlineData(HardwareItem.Usb, "1-2", true)]
    [InlineData(HardwareItem.Usb, "spice", false)]
    [InlineData(HardwareItem.Usb, "mapping=yubikey", false)]
    [InlineData(HardwareItem.Pci, "0000:01:00,pcie=1", true)]
    [InlineData(HardwareItem.Pci, "mapping=gpu,pcie=1", false)]
    [InlineData(HardwareItem.Serial, "/dev/ttyS0", true)]
    [InlineData(HardwareItem.Serial, "socket", false)]
    [InlineData(HardwareItem.Disk, "local-lvm:vm-100-disk-0", false)]
    [InlineData(HardwareItem.MountPoint, "/mnt/host,mp=/srv/logs", true)]
    [InlineData(HardwareItem.MountPoint, "volume=/dev/sdb1,mp=/srv/logs", true)]
    [InlineData(HardwareItem.MountPoint, "local-lvm:vm-200-disk-2,mp=/srv/logs", false)]
    public void OnlyRootChangesRealDevices(HardwareItem item, string value, bool rootOnly)
    {
        Assert.Equal(rootOnly, HardwareRows.IsRootOnly(item, value));
    }

    [Theory]
    [InlineData("VM.Console")]
    [InlineData("VM.GuestAgent.Audit", "GuestLife_AgentInfo", "GuestAgent_Details", "GuestAgent_Ping", "AgentTool_FreezeStatus")]
    [InlineData("VM.GuestAgent.FileSystemMgmt", "GuestAgent_FsTrim", "AgentTool_Freeze", "AgentTool_Thaw", "AgentTool_FreezeStatus")]
    [InlineData("VM.GuestAgent.Unrestricted", "GuestLife_AgentInfo", "GuestAgent_Details", "GuestAgent_Ping", "GuestAgent_FsTrim", "GuestAgent_SetPassword",
        "AgentTool_Exec", "AgentTool_Read", "AgentTool_Write", "AgentTool_Freeze", "AgentTool_Thaw", "AgentTool_FreezeStatus")]
    public void AgentMenuFollowsTheServersPrivileges(string privilege, params string[] labels)
    {
        Assert.Equal(labels, Actions(false, privilege).Where(action => action.MenuKey == "GuestLife_AgentMenu").Select(action => action.LabelKey));
    }

    [Fact]
    public void OlderServersAllowTheWholeAgentWithOnePrivilege()
    {
        Assert.Equal(Actions(false, "VM.GuestAgent.Unrestricted").Select(action => action.LabelKey), Actions(false, "VM.Monitor").Select(action => action.LabelKey));
    }

    [Fact]
    public void TemplatesHaveNoAgentAndAreNotConvertedAgain()
    {
        string[] privileges = ["VM.Allocate", "VM.Config.Disk", "VM.GuestAgent.Unrestricted"];
        Assert.Contains("GuestLife_Template", Actions(false, privileges).Select(action => action.LabelKey));
        Assert.Equal(["GuestLife_UnlinkUnused", "GuestLife_Delete"], Actions(true, privileges).Select(action => action.LabelKey));
    }

    private static IReadOnlyList<TableAction> Actions(bool isTemplate, params string[] privileges)
    {
        using var api = new ProxmoxApiClient(new ConnectionProfile { Host = "127.0.0.1" });
        return GuestLifecycleActions.Create(api, new PveResource { Kind = ResourceKind.Qemu, VmId = 100, IsTemplate = isTemplate },
            new PermissionsInfo { Privileges = privileges.ToHashSet() });
    }

    [Theory]
    [InlineData("nesting=1,keyctl=1", "Features_Nesting, Features_Keyctl")]
    [InlineData("nesting=0,fuse=1,mount=nfs;ext4", "Features_Fuse, Features_Nfs, mount=ext4")]
    [InlineData("force_rw_sys=1", "force_rw_sys=1")]
    [InlineData("nesting=0", "Common_None")]
    public void CtFeaturesAreShownByName(string raw, string shown)
    {
        Assert.Equal(shown, OptionEditors.FeatureNames(raw));
    }
}
