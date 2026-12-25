using ProxmoxClient.Core.Api;
using ProxmoxClient.Core.Models;
using ProxmoxClient.Core.Profiles;
using ProxmoxClient.Presentation.Datacenter;
using ProxmoxClient.Presentation.Guest;
using ProxmoxClient.Presentation.Guest.Hardware;
using ProxmoxClient.Presentation.Guest.Tabs;
using ProxmoxClient.Presentation.Shared;
using ProxmoxClient.Presentation.Storage;
using Row = System.Collections.Generic.IReadOnlyDictionary<string, string>;

namespace ProxmoxClient.Core.Tests;

/// <summary>공식 CT 템플릿 목록 — 늘어놓는 순서와, 받은 것·다른 CPU 용을 알아보는 기준.</summary>
public sealed class CtTemplatesTests
{
    private static Row Template(string section, string package, string version, string architecture = "amd64") => new Dictionary<string, string>
    {
        ["section"] = section, ["package"] = package, ["version"] = version, ["architecture"] = architecture,
        ["template"] = $"{package}_{version}_{architecture}.tar.zst"
    };

    [Fact]
    public void SortsBySectionThenNameWithNewestVersionFirst()
    {
        var rows = CtTemplates.Rows(
        [
            Template("mail", "proxmox-mail-gateway", "8.2-1"), Template("turnkeylinux", "debian-12-turnkey-core", "18.0-1"),
            Template("system", "debian-12-standard", "12.7-1"), Template("system", "debian-12-standard", "12.12-1"),
            Template("system", "alpine-3.22-default", "20250617"), Template("extra", "aaa", "1")
        ], [], "amd64");

        Assert.Equal(["alpine-3.22-default 20250617", "debian-12-standard 12.12-1", "debian-12-standard 12.7-1",
            "debian-12-turnkey-core 18.0-1", "proxmox-mail-gateway 8.2-1", "aaa 1"], rows.Select(r => $"{r["package"]} {r["version"]}"));
    }

    [Fact]
    public void MarksWhatIsAlreadyHereAndWhatIsForAnotherCpu()
    {
        IReadOnlyList<Row> here = [new Dictionary<string, string> { ["volid"] = "local:vztmpl/debian-12-standard_12.7-1_amd64.tar.zst" }];

        var row = Assert.Single(CtTemplates.Rows([Template("system", "debian-12-standard", "12.7-1")], here, "amd64"));
        Assert.True(row["_have"].Length > 0 && row["_foreign"].Length == 0);

        // 같은 이름이어도 버전이나 CPU 가 다르면 다른 파일이다
        row = Assert.Single(CtTemplates.Rows([Template("system", "debian-12-standard", "12.7-1", "arm64")], here, "amd64"));
        Assert.Equal(("", "arm64"), (row["_have"], row["_foreign"]));
    }

    [Theory]
    [InlineData("", "arm64")] // 노드의 CPU 를 읽지 못했다
    [InlineData("amd64", "")] // 옛 목록에는 CPU 종류가 없다
    public void DoesNotHideTemplatesWhenTheCpuIsUnknown(string node, string template)
    {
        Assert.Equal("", Assert.Single(CtTemplates.Rows([Template("system", "debian-12-standard", "12.7-1", template)], [], node))["_foreign"]);
    }

    [Theory]
    [InlineData("x86_64", "amd64")]
    [InlineData("aarch64", "arm64")]
    [InlineData("riscv64", "riscv64")]
    [InlineData("", "")]
    public void TranslatesTheKernelsCpuName(string machine, string architecture)
    {
        Assert.Equal(architecture, CtTemplates.Architecture(machine));
    }
}

/// <summary>모든 사용자의 API 토큰 — 급한 것부터 보이고, 만료된 것과 30일 안에 만료될 것을 알린다.</summary>
public sealed class TokenListTests
{
    [Fact]
    public void ListsTheSoonestExpiryFirstAndMarksIt()
    {
        var now = new DateTime(2027, 1, 1, 12, 0, 0);
        Row Token(string id, DateTime? end) => new Dictionary<string, string>
        {
            ["userid"] = id.Split('!')[0], ["tokenid"] = id.Split('!')[1],
            ["expire"] = end is { } at ? new DateTimeOffset(at).ToUnixTimeSeconds().ToString() : "0"
        };

        var rows = TokenActions.Rows(
        [
            Token("root@pam!none", null), Token("alice@pve!later", now.AddDays(30).AddSeconds(1)), Token("bob@pve!soon", now.AddDays(30)),
            Token("alice@pve!none", null), Token("bob@pve!gone", now), new Dictionary<string, string> { ["userid"] = "carol@pve", ["tokenid"] = "bare" }
        ], now);

        Assert.Equal(["gone expired", "soon expiring", "later ", "none ", "bare ", "none "], rows.Select(r => $"{r["tokenid"]} {r["_state"]}"));
        Assert.Equal(["alice@pve", "carol@pve", "root@pam"], rows.Skip(3).Select(r => r["userid"]));
    }

    [Theory]
    [InlineData(null, "kim@pve", null)]
    [InlineData(null, "lee@pve", "User.Modify")]
    [InlineData("kim@pve!ci", "kim@pve", "User.Modify")] // 토큰으로 접속하면 그 주인으로 치지 않는다
    public void WithoutUserModifyOnlyOwnTokensCanBeChanged(string? token, string owner, string? lacking)
    {
        using var api = new ProxmoxApiClient(new ConnectionProfile
        {
            Host = "pve", UserName = "kim@pve", AuthMode = token is null ? AuthMode.Password : AuthMode.ApiToken, ApiTokenId = token
        });
        var row = new Dictionary<string, string> { ["userid"] = owner, ["tokenid"] = "ci" };
        string? Lacks(bool canEdit, string key) =>
            TokenActions.All(api, canEdit ? PermissionsInfo.Admin : new PermissionsInfo()).Actions!.Single(a => a.LabelKey == key).Lacks!(row);

        Assert.All(["Action_Edit", "Action_Delete"], key => Assert.Equal(lacking, Lacks(canEdit: false, key)));
        Assert.All(["Action_Add", "Action_Edit", "Action_Delete"], key => Assert.Null(Lacks(canEdit: true, key)));
        Assert.Equal(token is null ? null : "User.Modify", Lacks(canEdit: false, "Action_Add"));
        Assert.Equal(lacking is null ? null : "Sys.Audit", Lacks(canEdit: false, "DcUsers_Permissions"));
    }
}

public sealed class MissingPrivilegeTests
{
    [Fact]
    public void NamesThePrivilegesOnlyWhenNoneIsHeld()
    {
        var some = new PermissionsInfo { Privileges = new HashSet<string> { "VM.Config.Disk" } };

        Assert.Null(some.Missing("VM.Config.Disk"));
        Assert.Null(some.Missing("VM.Config.HWType", "VM.Config.Disk"));
        Assert.Equal("VM.Config.HWType / VM.Config.CPU", some.Missing("VM.Config.HWType", "VM.Config.CPU"));
        Assert.Null(PermissionsInfo.Admin.Missing("VM.Config.HWType"));
    }
}

/// <summary>게스트 화면마다 보는 데 필요한 권한과, 고치는 데 필요한 권한.</summary>
public sealed class GuestPrivilegesTests
{
    private static PermissionsInfo With(params string[] privileges) => new() { Privileges = privileges.ToHashSet() };

    private static string Tabs(PermissionsInfo permissions, ResourceKind kind, bool isTemplate = false) =>
        string.Join(" ", GuestTabs.VisibleFor(permissions, new PveResource { Kind = kind, IsTemplate = isTemplate }).Select(tab => tab.Id));

    [Fact]
    public void ReadOnlyUsersSeeTheSettings()
    {
        Assert.Equal("summary hardware cloudinit options tasks replication snapshots firewall", Tabs(With("VM.Audit"), ResourceKind.Qemu));
        Assert.Equal("summary hardware network dns options tasks replication snapshots firewall", Tabs(With("VM.Audit"), ResourceKind.Lxc));
        Assert.Equal("summary hardware cloudinit options tasks replication firewall", Tabs(With("VM.Audit"), ResourceKind.Qemu, isTemplate: true));
        Assert.Equal("summary tasks", Tabs(With("VM.PowerMgmt"), ResourceKind.Qemu));
        Assert.Equal("summary tasks snapshots", Tabs(With("VM.Snapshot.Rollback"), ResourceKind.Qemu));
        Assert.Equal("summary tasks backup replication", Tabs(With("VM.Backup"), ResourceKind.Qemu));
        Assert.Equal("summary console hardware cloudinit options tasks monitor backup replication snapshots firewall permissions",
            Tabs(PermissionsInfo.Admin, ResourceKind.Qemu));
    }

    [Fact]
    public void NothingIsLackingForAnAdministratorAndEverythingForAViewer()
    {
        var items = Enum.GetValues<HardwareItem>();
        var options = GuestOptions.All.Concat(GuestOptions.CtDns).Concat(CloudInitOptions.All)
            .SelectMany(o => new[] { ResourceKind.Qemu, ResourceKind.Lxc }.Where(o.AppliesTo).Select(kind => (kind, o.Key))).ToList();

        Assert.All(items, item => Assert.Null(PermissionsInfo.Admin.Lacking(item)));
        Assert.All(options, o => Assert.Null(PermissionsInfo.Admin.LackingOption(o.kind, o.Key)));
        Assert.All(items, item => Assert.NotNull(With("VM.Audit").Lacking(item)));
        Assert.All(options, o => Assert.NotNull(With("VM.Audit").LackingOption(o.kind, o.Key)));
    }

    [Theory]
    [InlineData(HardwareItem.Processors, "VM.Config.CPU")]
    [InlineData(HardwareItem.Swap, "VM.Config.Memory")]
    [InlineData(HardwareItem.Bios, "VM.Config.Options")]
    [InlineData(HardwareItem.Machine, "VM.Config.HWType")]
    [InlineData(HardwareItem.Efi, "VM.Config.Disk")]
    [InlineData(HardwareItem.MountPoint, "VM.Config.Disk")]
    [InlineData(HardwareItem.Cdrom, "VM.Config.CDROM")]
    [InlineData(HardwareItem.CloudInit, "VM.Config.CDROM, VM.Config.Cloudinit")]
    [InlineData(HardwareItem.VmState, "VM.Config.Disk, VM.PowerMgmt")]
    [InlineData(HardwareItem.Device, "root@pam")]
    public void EachDeviceNeedsItsOwnPrivilege(HardwareItem item, string privileges)
    {
        Assert.Equal(privileges, With("VM.Audit").Lacking(item));
        if (item != HardwareItem.Device) Assert.Null(With(privileges.Split(", ")).Lacking(item));
    }

    [Theory]
    [InlineData(ResourceKind.Qemu, "onboot", "VM.Config.Options")]
    [InlineData(ResourceKind.Qemu, "startup", "VM.Config.Options, Sys.Modify")] // 노드가 켜지고 꺼질 때의 순서라 노드 권한도 본다
    [InlineData(ResourceKind.Lxc, "startup", "VM.Config.Options")]
    [InlineData(ResourceKind.Qemu, "boot", "VM.Config.Disk")]
    [InlineData(ResourceKind.Qemu, "acpi", "VM.Config.HWType")]
    [InlineData(ResourceKind.Qemu, "freeze", "VM.PowerMgmt")]
    [InlineData(ResourceKind.Lxc, "features", "VM.Allocate")]
    [InlineData(ResourceKind.Lxc, "hostname", "VM.Config.Network")]
    [InlineData(ResourceKind.Lxc, "nameserver", "VM.Config.Network")]
    [InlineData(ResourceKind.Qemu, "nameserver", "VM.Config.Cloudinit / VM.Config.Network")]
    [InlineData(ResourceKind.Qemu, "ipconfig3", "VM.Config.Cloudinit / VM.Config.Network")]
    public void EachOptionNeedsItsOwnPrivilege(ResourceKind kind, string key, string privileges)
    {
        Assert.Equal(privileges, With("VM.Audit").LackingOption(kind, key));
        Assert.Null(With(privileges.Split(", ").Select(either => either.Split(" / ")[^1]).ToArray()).LackingOption(kind, key));
    }

    [Fact]
    public void AnyConfigPrivilegeMayRevertAPendingChange()
    {
        Assert.Null(With("VM.Config.CDROM").LackingRevert("VM.Config.Memory"));
        Assert.Equal("VM.Config.Memory", With("VM.Audit").LackingRevert("VM.Config.Memory"));
    }

    [Fact]
    public void LocksEveryActionOnlyWhenSomethingIsLacking()
    {
        IReadOnlyList<TableAction> actions =
            [new TableAction { LabelKey = "Action_Add", IconKey = "IconPlus", Run = (_, _) => Task.FromResult<string?>(null) }];

        Assert.Same(actions, actions.Needing(null));
        Assert.Equal("VM.Config.Network", actions.Needing("VM.Config.Network").Single().Lacks!(null));
    }
}

/// <summary>백업 서버 저장소의 암호화 키 — 서버로 가는 값과, 넣기 전에 알아보는 쓸 수 없는 키 파일.</summary>
public sealed class PbsEncryptionTests
{
    private const string Fingerprint = "aa:bb:cc:dd:ee:ff:00:11:22:33:44:55:66:77:88:99:aa:bb:cc:dd:ee:ff:00:11:22:33:44:55:66:77:88:99";
    private const string KeyFile = """{"kdf":null,"data":"AAAA","fingerprint":"aa:bb"}""";

    private static readonly StorageType Pbs = StorageType.All.Single(type => type.Type == "pbs");

    private static Dictionary<string, string> Edit(string mode, string file, params (string Key, string Value)[] saved)
    {
        var config = StorageActions.Shown(saved.ToDictionary(s => s.Key, s => s.Value).Append(new("storage", "pbs-main")).ToDictionary());
        var fields = StorageActions.Fields(Pbs, config, []);
        return StorageActions.EditForm(Pbs, config, fields, fields.Where(f => f.IsInput).ToDictionary(f => f.Key, f => f.Key switch
        {
            "_key-mode" => mode, "encryption-key" => file, "confirm" => "pbs-main", _ => f.Initial
        }));
    }

    [Fact]
    public void SendsTheChosenKey()
    {
        Assert.Empty(Edit("", ""));
        Assert.Equal(new Dictionary<string, string> { ["encryption-key"] = "autogen" }, Edit("autogen", ""));
        Assert.Equal(new Dictionary<string, string> { ["encryption-key"] = KeyFile }, Edit("file", KeyFile));
        Assert.Equal(new Dictionary<string, string> { ["encryption-key"] = "autogen" }, Edit("autogen", "", ("encryption-key", Fingerprint)));
    }

    [Fact]
    public void RemovingTheKeyAlsoRemovesTheMasterKeyThatNeedsIt()
    {
        Assert.Equal(new Dictionary<string, string> { ["delete"] = "encryption-key" }, Edit("remove", "", ("encryption-key", Fingerprint)));
        Assert.Equal(new Dictionary<string, string> { ["delete"] = "encryption-key,master-pubkey" },
            Edit("remove", "", ("encryption-key", "1"), ("master-pubkey", "LS0t")));
    }

    [Fact]
    public void AsksForTheNameOnlyWhenAKeyWouldBeLost()
    {
        Row Mode(string mode) => new Dictionary<string, string> { ["_key-mode"] = mode };

        Assert.DoesNotContain(PbsEncryption.Fields(null), f => f.IsConfirmation || f.NoticeText is not null);

        var fields = PbsEncryption.Fields(new Dictionary<string, string> { ["storage"] = "pbs-main", ["encryption-key"] = Fingerprint });
        var name = fields.Single(f => f.IsConfirmation);
        var warning = fields.Single(f => f.NoticeText is not null).NoticeText!;
        Assert.False(name.VisibleWhen!(Mode("")));
        Assert.Null(warning(Mode("")));
        Assert.All(["autogen", "file", "remove"], mode => Assert.True(name.VisibleWhen!(Mode(mode)) && warning(Mode(mode)) is not null));
        Assert.NotNull(name.Check!("pbs"));
        Assert.Null(name.Check!("pbs-main"));
    }

    [Theory]
    [InlineData(KeyFile, null)]
    [InlineData("""{"data":"AAAA"}""", null)]
    [InlineData("""{"kdf":{"Scrypt":{"n":65536}},"data":"AAAA"}""", "Rs_KeyHasPassword")]
    [InlineData("""{"fingerprint":"aa:bb"}""", "Rs_KeyNotKey")]
    [InlineData("[]", "Rs_KeyNotKey")]
    [InlineData("-----BEGIN PUBLIC KEY-----", "Rs_KeyNotKey")]
    public void RefusesAFileThatCannotEncrypt(string text, string? problem)
    {
        Assert.Equal(problem, PbsEncryption.Problem(text)); // 검사에서는 문구 키가 그대로 나온다
    }
}
