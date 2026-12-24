using ProxmoxClient.Core.Api;
using ProxmoxClient.Core.Models;
using ProxmoxClient.Core.Profiles;
using ProxmoxClient.Presentation.Datacenter;
using ProxmoxClient.Presentation.Node;
using ProxmoxClient.Presentation.Shared;
using ProxmoxClient.Presentation.Storage;

namespace ProxmoxClient.Core.Tests;

/// <summary>저장소 화면이 서버로 보내는 값과, 지우기 전에 보는 것.</summary>
public sealed class StorageFormTests
{
    /// <summary>API 명세의 PUT /storage/{storage} 가 유형마다 받는 칸 — 여기 없는 칸이 하나라도 오면 요청 전체를 거절한다.</summary>
    private static readonly Dictionary<string, string> Editable = new()
    {
        ["dir"] = "bwlimit content disable max-protected-backups nodes preallocation prune-backups shared",
        ["lvm"] = "bwlimit content disable nodes saferemove shared snapshot-as-volume-chain",
        ["lvmthin"] = "bwlimit content disable nodes",
        ["btrfs"] = "content disable max-protected-backups nodes preallocation prune-backups shared",
        ["nfs"] = "bwlimit content disable max-protected-backups nodes options preallocation prune-backups",
        ["cifs"] = "bwlimit content disable domain max-protected-backups nodes options password preallocation prune-backups smbversion subdir username",
        ["iscsi"] = "bwlimit content disable nodes",
        ["cephfs"] = "bwlimit content disable fs-name keyring max-protected-backups monhost nodes options prune-backups subdir username",
        ["rbd"] = "bwlimit content data-pool disable keyring krbd monhost namespace nodes pool username",
        ["zfs"] = "bwlimit comstar_hg comstar_tg content disable lio_tpg nodes nowritecache sparse",
        ["zfspool"] = "blocksize bwlimit content disable mountpoint nodes sparse",
        ["pbs"] = "content disable encryption-key fingerprint max-protected-backups namespace nodes password port prune-backups username",
        ["esxi"] = "content disable nodes password port shared skip-cert-verification username"
    };

    /// <summary>만들 때만 받는 칸.</summary>
    private static readonly Dictionary<string, string> CreateOnly = new()
    {
        ["dir"] = "path snapshot-as-volume-chain",
        ["lvm"] = "base vgname",
        ["lvmthin"] = "thinpool vgname",
        ["btrfs"] = "path",
        ["nfs"] = "export path server snapshot-as-volume-chain",
        ["cifs"] = "path server share snapshot-as-volume-chain",
        ["iscsi"] = "portal target",
        ["cephfs"] = "path",
        ["rbd"] = "",
        ["zfs"] = "blocksize iscsiprovider pool portal target",
        ["zfspool"] = "pool",
        ["pbs"] = "datastore server",
        ["esxi"] = "server"
    };

    public static TheoryData<string> Types => [.. StorageType.All.Select(t => t.Type)];

    /// <summary>모든 칸에 값이 있고, 앱이 모르는 옵션도 든 서버 설정.</summary>
    private static Dictionary<string, string> Config(StorageType type)
    {
        var config = (Editable[type.Type] + " " + CreateOnly[type.Type]).Split(' ').Where(k => k.Length > 0)
            .ToDictionary(k => k, _ => "1");
        config["content"] = string.Join(',', type.Contents);
        config["nodes"] = "pve1,pve2";
        if (type.HasRetention) config["prune-backups"] = """{"keep-weekly":2,"keep-last":3}""";
        if (type.Type == "nfs") config["options"] = "soft,vers=4.2,nconnect=4";
        config["future-option"] = "1";
        return StorageActions.Shown(config);
    }

    private static Dictionary<string, string> Edit(StorageType type, IReadOnlyDictionary<string, string> config,
        Func<FormField, string> change)
    {
        var fields = StorageActions.Fields(type, config, [("pve1", "pve1"), ("pve2", "pve2")]);
        var values = fields.Where(f => f.IsInput).ToDictionary(f => f.Key, change);
        return StorageActions.EditForm(type, config, fields, values);
    }

    private static IEnumerable<string> Touched(Dictionary<string, string> form)
    {
        return form.Keys.Where(k => k != "delete")
            .Concat(form.GetValueOrDefault("delete", "").Split(',', StringSplitOptions.RemoveEmptyEntries));
    }

    [Theory, MemberData(nameof(Types))]
    public void Edit_touches_only_what_the_server_lets_change(string name)
    {
        var type = StorageType.All.Single(t => t.Type == name);
        var config = Config(type);
        var editable = Editable[name].Split(' ');

        var changed = Edit(type, config, f => f.Kind == FormFieldKind.Bool ? f.Initial == "1" ? "0" : "1" : "9");
        var cleared = Edit(type, config, f => f.Kind == FormFieldKind.Bool ? "0" : "");

        Assert.NotEmpty(changed);
        Assert.Empty(Touched(changed).Except(editable));
        Assert.Empty(Touched(cleared).Except(editable));
        Assert.Empty(Edit(type, config, f => f.Initial));
        Assert.Empty(Edit(type, StorageActions.Shown(new Dictionary<string, string> { ["content"] = "images" }), f => f.Initial)); // 끈 확인란은 서버가 보내지 않는다
    }

    [Theory, MemberData(nameof(Types))]
    public void Volume_chain_can_be_changed_later_only_on_lvm(string name)
    {
        const string key = "snapshot-as-volume-chain";
        var type = StorageType.All.Single(t => t.Type == name);
        var config = StorageActions.Shown(new Dictionary<string, string> { [key] = "1" });

        var created = StorageActions.Fields(type, null, []).SingleOrDefault(f => f.Key == key);
        var edited = StorageActions.Fields(type, config, []).SingleOrDefault(f => f.Key == key);

        Assert.Equal(name is "dir" or "nfs" or "cifs" or "lvm" ? FormFieldKind.Bool : null, created?.Kind);
        Assert.Equal(name switch { "lvm" => FormFieldKind.Bool, "dir" or "nfs" or "cifs" => FormFieldKind.Section, _ => null }, edited?.Kind);
    }

    [Fact]
    public void Volume_chain_is_removed_when_turned_off()
    {
        var lvm = StorageType.All.Single(t => t.Type == "lvm");
        const string key = "snapshot-as-volume-chain";
        string Set(FormField field, string value) => field.Key == key ? value : field.Initial;

        var off = Edit(lvm, StorageActions.Shown(new Dictionary<string, string> { [key] = "1" }), f => Set(f, "0"));
        var on = Edit(lvm, StorageActions.Shown(new Dictionary<string, string>()), f => Set(f, "1"));

        Assert.Equal(new Dictionary<string, string> { ["delete"] = key }, off);
        Assert.Equal(new Dictionary<string, string> { [key] = "1" }, on);
    }

    [Theory]
    [InlineData("rbd")]
    [InlineData("cephfs")]
    public void Only_external_ceph_has_editable_monitors(string name)
    {
        var type = StorageType.All.Single(t => t.Type == name);
        var own = StorageActions.Shown(new Dictionary<string, string> { ["pool"] = "vm-pool" });
        var external = StorageActions.Shown(new Dictionary<string, string> { ["pool"] = "vm-pool", ["monhost"] = "10.0.0.1 10.0.0.2" });

        Assert.DoesNotContain(StorageActions.Fields(type, own, []), f => f.Key is "monhost" or "keyring" && f.Kind != FormFieldKind.Section);
        Assert.Equal(new Dictionary<string, string> { ["username"] = "backup" }, Edit(type, own, f => f.Key == "username" ? "backup" : f.Initial));

        Assert.True(StorageActions.Fields(type, external, []).Single(f => f.Key == "monhost").Required); // 비우면 이 클러스터의 Ceph 로 바뀐다
        Assert.Equal(new Dictionary<string, string> { ["monhost"] = "10.0.0.9" }, Edit(type, external, f => f.Key == "monhost" ? "10.0.0.9" : f.Initial));
    }

    [Fact]
    public void Esxi_user_and_port_can_be_changed()
    {
        var esxi = StorageType.All.Single(t => t.Type == "esxi");
        var config = StorageActions.Shown(new Dictionary<string, string> { ["server"] = "10.0.0.5", ["username"] = "root", ["content"] = "import" });

        var form = Edit(esxi, config, f => f.Key switch { "username" => "backup", "port" => "8443", _ => f.Initial });

        Assert.Equal(new Dictionary<string, string> { ["username"] = "backup", ["port"] = "8443" }, form);
    }

    [Theory, MemberData(nameof(Types))]
    public void Create_sends_only_what_the_server_knows(string name)
    {
        var type = StorageType.All.Single(t => t.Type == name);
        var values = StorageActions.Fields(type, null, []).Where(f => f.IsInput)
            .ToDictionary(f => f.Key, f => f.Kind == FormFieldKind.Bool ? "1" : "9");
        var known = $"{Editable[name]} {CreateOnly[name]} storage type".Split(' ');

        var form = StorageActions.CreateForm(type, values);

        Assert.Equal(name, form["type"]);
        Assert.Empty(form.Keys.Except(known));
    }

    [Theory]
    [InlineData("4.2", "soft,nconnect=4", null)]
    [InlineData("3", "soft,nconnect=4", "soft,vers=3,nconnect=4")]
    [InlineData("", "soft,nconnect=4", "soft,nconnect=4")]
    [InlineData("4.2", "soft", "soft,vers=4.2")]
    [InlineData("4.2", "", "vers=4.2")]
    [InlineData("", "", "")]
    public void Nfs_version_changes_without_losing_other_options(string version, string others, string? sent)
    {
        var nfs = StorageType.All.Single(t => t.Type == "nfs");

        var form = Edit(nfs, Config(nfs), f => f.Key switch
        {
            NfsOptions.VersionKey => version,
            NfsOptions.OthersKey => others,
            "content" => "iso",
            _ => f.Initial
        });

        Assert.Equal("iso", form["content"]);
        Assert.Equal(sent is null or "" ? null : sent, form.GetValueOrDefault("options"));
        Assert.Equal(sent is "" ? "options" : null, form.GetValueOrDefault("delete"));
    }

    [Fact]
    public void Types_and_contents_are_shown_by_name()
    {
        Assert.Equal("StorageType_LvmThin", TableFormats.StorageType("lvmthin")); // 검사에서는 문구 키가 그대로 나온다
        Assert.Equal("myplugin", TableFormats.StorageType("myplugin"));
        Assert.Equal("StorageContent_vztmpl, StorageContent_Iso, St_ContentCtVolume, other",
            TableFormats.StorageContent("vztmpl,iso, ct-vol,other"));
        foreach (var content in StorageType.All.SelectMany(type => type.Contents)) Assert.NotEqual(content, TableFormats.StorageContent(content));
    }

    [Theory]
    [InlineData(true, "enterprise")]
    [InlineData(false, "no-subscription")]
    [InlineData(null, "")]
    public void Ceph_repository_defaults_to_what_the_node_can_download(bool? subscribed, string repository)
    {
        Assert.Equal(repository, CephInstall.RepositoryFields(subscribed, hasManual: true).First().Initial);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Ceph_manual_repository_needs_a_server_that_knows_it(bool hasManual)
    {
        Assert.Equal(hasManual, CephInstall.RepositoryFields(false, hasManual).First().Choices!.Any(choice => choice.Value == "manual"));
    }

    [Theory]
    [InlineData("squid", "no-subscription", "--version\0squid\0--repository\0no-subscription")]
    [InlineData("", "manual", "--repository\0manual")]
    [InlineData("", "", "")]
    public void Ceph_install_choices_become_shell_arguments(string version, string repository, string expected)
    {
        Assert.Equal(expected, CephInstall.Options(new Dictionary<string, string>
        {
            ["version"] = version, ["repository"] = repository
        }));
    }

    [Theory]
    [InlineData("nginx", "", "nginx:latest")]
    [InlineData("docker.io/library/nginx:1.27", "", "docker.io/library/nginx:1.27")]
    [InlineData("docker.io/library/nginx:1.27", "1.28", "docker.io/library/nginx:1.28")]
    [InlineData("localhost:5000/app", "", "localhost:5000/app:latest")]
    [InlineData("localhost:5000/app:2", "", "localhost:5000/app:2")]
    public void Pasted_image_tag_is_kept_apart_from_the_port(string image, string tag, string reference)
    {
        Assert.Equal(reference, OciPullAction.Reference(image, tag));
    }

    [Theory]
    [InlineData("up", "1", "up")]
    [InlineData("up", "0", "out")]
    [InlineData("down", "1", "down")]
    [InlineData("down", "0", "down")]
    public void Osd_that_runs_without_holding_data_is_out(string status, string isIn, string state)
    {
        Assert.Equal(state, CephOsds.Shown(new Dictionary<string, string> { ["status"] = status, ["in"] = isIn })["_state"]);
    }

    [Fact]
    public void Osd_shows_only_what_differs_from_the_usual()
    {
        var usual = CephOsds.Shown(new Dictionary<string, string>
        {
            ["device_class"] = "ssd", ["percent_used"] = "50", ["apply_latency_ms"] = "3", ["commit_latency_ms"] = "3",
            ["crush_weight"] = "1", ["reweight"] = "1"
        });
        Assert.Equal(["ssd", "0.5", "3 ms", "1.00"], Shown(usual));

        var other = CephOsds.Shown(new Dictionary<string, string>
        {
            ["device_class"] = "hdd", ["dbdev"] = "nvme0n1", ["waldev"] = "sdb", ["apply_latency_ms"] = "3", ["commit_latency_ms"] = "5",
            ["crush_weight"] = "1", ["reweight"] = "0.85"
        });
        Assert.Equal(["hdd · DB nvme0n1 · WAL sdb", "", "3 / 5 ms", "1.00 (St_OsdReweight)"], Shown(other));

        static IEnumerable<string> Shown(IReadOnlyDictionary<string, string> osd) =>
            new[] { "_class", "_used", "_latency", "_weight" }.Select(key => osd[key]);
    }

    [Theory]
    [InlineData("3", "2", false)]
    [InlineData("3", "1", true)]
    [InlineData("1", "1", true)]
    [InlineData("4", "2", false)]
    [InlineData("5", "2", true)]
    [InlineData("", "", false)]
    public void Pool_that_can_lose_data_is_risky(string size, string minSize, bool isRisky)
    {
        Assert.Equal(isRisky, CephPools.IsRisky(size, minSize));
    }

    [Fact]
    public void Pool_edit_sends_only_changes_and_clears_with_zero()
    {
        var fields = CephPools.Fields(new Dictionary<string, string>
        {
            ["type"] = "replicated", ["size"] = "3", ["min_size"] = "2", ["pg_num"] = "64", ["pg_autoscale_mode"] = "warn",
            ["crush_rule_name"] = "replicated_rule", ["target_size_ratio"] = "0.5", ["target_size"] = "1610612736", ["pg_num_min"] = "0"
        }, ["only-ssd", "replicated_rule"]);
        var now = Values(fields);
        Assert.Equal(("1.5", ""), (now["target_size"], now["pg_num_min"]));
        Assert.Empty(CephPools.Changed(fields, now));

        now["crush_rule"] = "only-ssd";
        now["target_size_ratio"] = "";
        now["target_size"] = "500";
        Assert.Equal(new Dictionary<string, string> { ["crush_rule"] = "only-ssd", ["target_size_ratio"] = "0", ["target_size"] = "500G" },
            CephPools.Changed(fields, now));
    }

    [Fact]
    public void Pool_options_that_cannot_change_are_not_asked()
    {
        var fields = CephPools.Fields(new Dictionary<string, string> { ["type"] = "erasure", ["size"] = "6", ["min_size"] = "5" }, ["replicated_rule"]);

        Assert.DoesNotContain(fields, field => field.Key is "size" or "crush_rule" or "name" or "add_storages");
    }

    [Fact]
    public void New_pool_leaves_unset_options_to_the_server()
    {
        var values = Values(CephPools.Fields(null, ["replicated_rule"]));
        values["name"] = "ssd";

        Assert.Equal(new Dictionary<string, string>
        {
            ["name"] = "ssd", ["size"] = "3", ["min_size"] = "2", ["pg_autoscale_mode"] = "on", ["add_storages"] = "1", ["pg_num"] = "128"
        }, CephPools.CreateForm(values));
    }

    [Fact]
    public void Scan_node_also_limits_a_local_storage()
    {
        StorageType Type(string name) => StorageType.All.First(t => t.Type == name);
        Dictionary<string, string> Picked(string node, string nodes, string shared = "0") =>
            new() { [StorageScans.NodeKey] = node, ["nodes"] = nodes, ["shared"] = shared };

        Assert.Null(StorageScans.NodeField(Type("lvm"), "pve1", ["pve1"]));
        var lvm = StorageScans.NodeField(Type("lvm"), "pve1", ["pve1", "pve2", "pve3"])!;
        Assert.Equal(["pve1", "pve2", "pve3"], lvm.Choices!.Select(c => c.Value));
        Assert.Equal("pve2", lvm.FillOthers!(Picked("pve2", "pve3"))["nodes"]);
        Assert.Empty(lvm.FillOthers(Picked("pve2", "pve1,pve3")));
        Assert.Empty(lvm.FillOthers(Picked("pve2", "", shared: "1")));
        Assert.Null(StorageScans.NodeField(Type("iscsi"), "pve1", ["pve1", "pve2"])!.FillOthers);

        Assert.Equal("pve3", StorageScans.FollowNodes(lvm, Picked("pve1", "pve3"))[StorageScans.NodeKey]);
        Assert.Equal("pve1", StorageScans.FollowNodes(lvm, Picked("pve2", "pve1"))[StorageScans.NodeKey]);
        Assert.Equal("pve2", StorageScans.FollowNodes(lvm, Picked("pve1", "pve2,pve3"))[StorageScans.NodeKey]);
        Assert.Empty(StorageScans.FollowNodes(lvm, Picked("pve3", "pve2,pve3")));
        Assert.Empty(StorageScans.FollowNodes(lvm, Picked("pve2", "")));
        Assert.Empty(StorageScans.FollowNodes(lvm, Picked("pve2", "꺼진노드")));

        var fields = StorageActions.Fields(Type("lvm"), null, [("pve1", "pve1")], null, lvm);
        Assert.DoesNotContain(StorageScans.NodeKey, StorageActions.CreateForm(Type("lvm"), Values(fields)).Keys);
    }

    [Theory]
    [InlineData("192.168.10.11/24", "192.168.10.0/24")]
    [InlineData("10.10.77.5/20", "10.10.64.0/20")]
    [InlineData("10.0.0.7/32", "10.0.0.7/32")]
    [InlineData("fd00:10::11/64", "fd00:10::/64")]
    public void Ceph_network_leaves_out_the_node_address(string cidr, string network)
    {
        Assert.Equal(network, CephSetup.NetworkOf(cidr));
    }

    [Fact]
    public void Ceph_setup_keeps_an_existing_configuration()
    {
        using var api = new ProxmoxApiClient(new ConnectionProfile { Host = "127.0.0.1" });
        const string config = "[global]\n\tauth_client_required = cephx\n\tcluster_network = 10.20.0.0/24\n\tpublic network = 10.10.10.0/24\n";
        Assert.False(CephSetup.HasMonitor(config));
        Assert.True(CephSetup.HasMonitor(config + "\tmon_host = 10.10.10.11\n"));
        Assert.True(CephSetup.HasMonitor(config + "[mon.pve1]\n\tpublic_addr = 10.10.10.11\n"));

        var fields = CephSetup.Fields(api, "pve1", config).ToDictionary(field => field.Key);
        Assert.Equal("10.10.10.0/24", fields["network"].Initial);
        Assert.Equal("10.20.0.0/24", fields["cluster-network"].Initial);
        Assert.False(fields.ContainsKey("size"));
        Assert.Equal("3", CephSetup.Fields(api, "pve1", null).First(field => field.Key == "size").Initial);
        Assert.NotNull(fields["network"].Check!("10.10.10"));
        Assert.Null(fields["network"].Check!("fd00::/64"));
    }

    [Theory]
    [InlineData(32, "md5")]
    [InlineData(40, "sha1")]
    [InlineData(56, "sha224")]
    [InlineData(64, "sha256")]
    [InlineData(96, "sha384")]
    [InlineData(128, "sha512")]
    [InlineData(63, null)]
    public void Checksum_kind_is_told_by_length(int length, string? algorithm)
    {
        Assert.Equal(algorithm, TransferFields.Algorithm(new string('A', length)));
        Assert.Null(TransferFields.Algorithm(new string('g', length)));
    }

    [Fact]
    public void File_name_follows_server_rules()
    {
        Assert.Equal("Win11____x64.iso", TransferFields.SafeName("C:\\받은 파일\\Win11 한글 x64.iso"));
        Assert.Null(TransferFields.NameProblem("OPNsense.IMG", [".iso", ".img"]));
        Assert.NotNull(TransferFields.NameProblem("debian.iso.gz", [".iso", ".img"]));
        Assert.NotNull(TransferFields.NameProblem(".iso", [".iso", ".img"]));
    }

    [Fact]
    public void Url_answer_fills_name_and_unpacks_iso()
    {
        Dictionary<string, string> Found(string name, string type) => new() { ["filename"] = name, ["size"] = "1073741824", ["mimetype"] = type };

        var packed = DownloadUrlAction.Answer(Found("opn sense.iso.bz2", "application/x-bzip2"), "iso", true);
        Assert.Equal(new Dictionary<string, string> { ["filename"] = "opn_sense.iso", ["compression"] = "bz2" }, packed.Fill);

        var template = DownloadUrlAction.Answer(Found("debian.tar.gz", "application/gzip"), "vztmpl", true);
        Assert.Equal("debian.tar.gz", template.Fill["filename"]);
        Assert.Equal("1 GiB · application/gzip", template.Note);

        var page = DownloadUrlAction.Answer(Found("index.html", "text/html"), "iso", true);
        Assert.True(page.IsWarning);
        Assert.Empty(page.Fill);
    }

    [Fact]
    public void Url_request_has_only_what_was_chosen()
    {
        var values = new Dictionary<string, string>
        {
            ["url"] = "https://example.org/a.iso", ["filename"] = "a.iso", ["checksum"] = "", ["verify-certificates"] = "1", ["compression"] = ""
        };
        Assert.Equal("url filename content", string.Join(' ', DownloadUrlAction.Form("iso", values).Keys));

        values["checksum"] = new string('0', 40);
        values["verify-certificates"] = "0";
        var form = DownloadUrlAction.Form("iso", values);
        Assert.Equal(("sha1", "0"), (form["checksum-algorithm"], form["verify-certificates"]));
    }

    [Theory]
    [InlineData("Datastore.AllocateTemplate", 1)]
    [InlineData("Datastore.AllocateTemplate Sys.Audit", 1)]
    [InlineData("Datastore.AllocateTemplate Sys.Audit Sys.Modify", 2)]
    [InlineData("Datastore.AllocateTemplate Sys.AccessNetwork", 2)]
    [InlineData("Sys.Audit Sys.Modify Sys.AccessNetwork", 0)]
    public void Url_download_needs_network_rights(string privileges, int count)
    {
        using var api = new ProxmoxApiClient(new ConnectionProfile { Host = "127.0.0.1" });
        var permissions = new PermissionsInfo { Privileges = privileges.Split(' ').ToHashSet() };

        Assert.Equal(count, StorageTabs.DownloadActions(api, "pve1", "local", "iso", permissions).Count(action => action.Lacks!(null) is null));
    }

    private static Dictionary<string, string> Values(IReadOnlyList<FormField> fields)
    {
        return fields.Where(field => field.Kind != FormFieldKind.Section).ToDictionary(field => field.Key, field => field.Initial);
    }

    [Theory]
    [InlineData("local-lvm:vm-100-disk-0", "scsi0")]
    [InlineData("local-lvm:vm-100-disk-1", "efidisk0")]
    [InlineData("local:100/vm-100-disk-2.qcow2", "virtio1")]
    [InlineData("local-lvm:vm-100-disk-3", "unused0")]
    [InlineData("local-lvm:vm-100-state-suspend", "vmstate")]
    [InlineData("local-lvm:vm-100-disk", null)]
    [InlineData("nas:vm-100-disk-0", null)]
    public void Disk_is_found_in_guest_config(string volid, string? key)
    {
        var config = new Dictionary<string, string>
        {
            ["name"] = "web-01",
            ["scsi0"] = "local-lvm:vm-100-disk-0,iothread=1,size=32G",
            ["efidisk0"] = "file=local-lvm:vm-100-disk-1,size=4M",
            ["virtio1"] = "local:100/vm-100-disk-2.qcow2,size=8G",
            ["unused0"] = "local-lvm:vm-100-disk-3",
            ["vmstate"] = "local-lvm:vm-100-state-suspend"
        };
        Assert.Equal(key, DiskUse.KeyOf(config, volid));
    }
}
