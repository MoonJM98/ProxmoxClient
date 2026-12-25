using ProxmoxClient.Core.Api;
using ProxmoxClient.Core.Models;
using ProxmoxClient.Presentation.Node;

namespace ProxmoxClient.Core.Tests;

/// <summary>노드 화면의 값 풀이 — 화면 없이 확인할 수 있는 것.</summary>
public sealed class NodeHostTests
{
    // ------------------------------------------------------------ 디스크

    [Theory]
    [InlineData("98", "0.02")]
    [InlineData("4", "0.96")]
    [InlineData("0", "1")]
    [InlineData("120", "0")]
    [InlineData("N/A", "")]
    [InlineData(null, "")]
    public void WearIsUsedNotLeft(string? wearout, string worn)
    {
        var disk = wearout is null ? new Dictionary<string, string>() : new() { ["wearout"] = wearout };
        Assert.Equal(worn, DiskTabs.ToDiskRow(disk)["_wear"]);
    }

    [Fact]
    public void DisksOfTheSameModelAreToldApart()
    {
        var disks = new[]
        {
            Row(("devpath", "/dev/sdb"), ("size", "4000000000000"), ("model", "WDC WD40EFRX"), ("serial", "WD-1")),
            Row(("devpath", "/dev/sdd"), ("size", "4000000000000"), ("model", "WDC WD40EFRX"), ("serial", "WD-2")),
            Row(("devpath", "/dev/sde"), ("size", "2000000000000"), ("model", "unknown"), ("serial", "unknown"))
        };
        Assert.Equal([
            ("/dev/sdb", "/dev/sdb · 3.64 TiB · WDC WD40EFRX · S/N WD-1"), ("/dev/sdd", "/dev/sdd · 3.64 TiB · WDC WD40EFRX · S/N WD-2"),
            ("/dev/sde", "/dev/sde · 1.82 TiB")
        ], DiskChoices.From(disks));

        Assert.False(DiskChoices.HaveDifferentSizes(disks, "/dev/sdb,/dev/sdd"));
        Assert.True(DiskChoices.HaveDifferentSizes(disks, "/dev/sdb,/dev/sde"));
        Assert.False(DiskChoices.HaveDifferentSizes(disks, ""));
    }

    /// <summary>쓴 비율은 숫자로(정렬·막대) — 크기를 모르거나 0 이면 빈칸.</summary>
    [Fact]
    public void PoolsShowHowFullTheyAre()
    {
        var pool = DiskTabs.ToThinRow(Row(("lv_size", "800"), ("used", "200"), ("metadata_size", "100"), ("metadata_used", "91")));
        Assert.Equal(("0.25", "0.91"), (pool["_share"], pool["_metadata"]));
        pool = DiskTabs.ToThinRow(Row(("lv_size", "0"), ("used", "0")));
        Assert.Equal(("", ""), (pool["_share"], pool["_metadata"]));

        var group = DiskTabs.ToGroupRow(Row(("size", "4000"), ("free", "1000"),
            ("children", "{\"name\":\"/dev/sda3\",\"size\":1024}, {\"name\":\"/dev/sdb\",\"size\":2048,\"free\":0}")));
        Assert.Equal(("0.75", "/dev/sda3 (1 KiB), /dev/sdb (2 KiB)"), (group["_share"], group["_disks"]));
    }

    /// <summary>7일 안에 끝나면 알리되, 수명이 짧은 인증서는 그 1/4 이 남았을 때부터.</summary>
    [Theory]
    [InlineData(365, 8, "ok")]
    [InlineData(365, 6, "warning")]
    [InlineData(10, 6, "ok")]
    [InlineData(10, 2, "warning")]
    [InlineData(365, 0, "error")]
    [InlineData(365, -3, "error")]
    public void CertificatesWarnBeforeTheyExpire(int life, int left, string expected)
    {
        var now = DateTimeOffset.FromUnixTimeSeconds(1_800_000_000);
        var end = now.AddDays(left);
        Assert.Equal(expected, CertificateInfo.State(
            Row(("notafter", $"{end.ToUnixTimeSeconds()}"), ("notbefore", $"{end.AddDays(-life).ToUnixTimeSeconds()}")), now));
        Assert.Equal("", CertificateInfo.State(Row(("filename", "a.pem")), now));
    }

    [Theory]
    [InlineData("/C=US/O=Let's Encrypt/CN=E7", "E7")]
    [InlineData("/CN=Proxmox Virtual Environment/OU=5a5f/O=PVE Cluster Manager CA", "Proxmox Virtual Environment")]
    [InlineData("CN = pve1.local, O = Home", "pve1.local")]
    [InlineData("/O=Home", "/O=Home")]
    public void CertificateListShowsTheIssuersName(string issuer, string expected)
    {
        Assert.Equal(expected, CertificateInfo.CommonName(issuer));
    }

    /// <summary>유형마다 다른 필드를 한 열로 모은다.</summary>
    [Fact]
    public void NetworkRowsGatherPortsAddressesAndVlans()
    {
        var bond = NetworkInterfaces.ToRow(Row(("type", "bond"), ("slaves", "eno2 eno3"), ("bond_mode", "802.3ad")));
        Assert.Equal(("eno2 eno3", "", ""), (bond["_ports"], bond["_address"], bond["_vlan"]));
        Assert.EndsWith(" · 802.3ad", bond["_type"]);

        var bridge = NetworkInterfaces.ToRow(Row(("type", "bridge"), ("cidr", "10.0.0.2/24"), ("cidr6", "fd00::2/64"), ("gateway6", "fd00::1")));
        Assert.Equal(("10.0.0.2/24\nfd00::2/64", "fd00::1", ""), (bridge["_address"], bridge["_gateway"], bridge["_ports"]));
        Assert.Equal("10.0.0.2/24", NetworkInterfaces.ToRow(Row(("address", "10.0.0.2"), ("netmask", "24")))["_address"]);

        Assert.Equal("40 · eno1", NetworkInterfaces.ToRow(Row(("type", "vlan"), ("vlan-id", "40"), ("vlan-raw-device", "eno1")))["_vlan"]);
    }

    // ------------------------------------------------------------ 시스템 저널

    /// <summary>서버는 줄 수를 기간·이어 받기와 함께 받지 않고, 옛 서버는 거르는 조건을 모른다.</summary>
    [Fact]
    public void JournalQueryLeavesOutWhatTheServerRefuses()
    {
        var filtered = new JournalQuery { Lines = 500, Priority = "3", Unit = "pveproxy.service", WithUnits = true };
        Assert.Equal("lastentries=500&structured=1&priority=3&unit=pveproxy.service&units=1", filtered.ToQueryString(structured: true));
        Assert.Equal("lastentries=500", filtered.ToQueryString(structured: false));

        var cursor = "s=ab;i=1f";
        Assert.Equal("startcursor=s%3Dab%3Bi%3D1f", new JournalQuery { After = cursor }.ToQueryString(false));
        Assert.Equal("lastentries=500&endcursor=s%3Dab%3Bi%3D1f", new JournalQuery { Before = cursor }.ToQueryString(false));

        var since = DateTimeOffset.FromUnixTimeSeconds(1_760_000_000).LocalDateTime;
        Assert.Equal("since=1760000000&until=1760003600", new JournalQuery { Since = since, Until = since.AddHours(1) }.ToQueryString(false));
    }

    // ------------------------------------------------------------ APT 저장소

    [Theory]
    [InlineData("enterprise", true, "")]
    [InlineData("enterprise", null, "")] // 구독을 읽지 못했으면 구독 이야기는 하지 않는다
    [InlineData("enterprise", false, "EnterpriseWithoutSubscription")]
    [InlineData("enterprise,no-subscription", false, "EnterpriseWithoutSubscription Free")]
    [InlineData("no-subscription", false, "Free")]
    [InlineData("test", true, "Test")]
    [InlineData("", true, "NoRepository")]
    [InlineData("ceph-squid-no-subscription", true, "NoRepository CephFree")]
    [InlineData("enterprise,ceph-squid-enterprise", false, "EnterpriseWithoutSubscription CephEnterpriseWithoutSubscription")]
    public void RepositoriesAreJudgedWithTheSubscription(string on, bool? hasSubscription, string expected)
    {
        var standard = new[] { "enterprise", "no-subscription", "test", "ceph-squid-enterprise", "ceph-squid-no-subscription", "ceph-squid-test" }
            .Select(handle => Row(("handle", handle), ("status", on.Split(',').Contains(handle) ? "1" : ""))).ToList();

        var problems = AptRepositoryStatus.Judge(new AptRepositories([], standard, ""), hasSubscription);

        Assert.Equal(expected, string.Join(" ", problems.Select(p => (p.IsCeph ? "Ceph" : "") + p.Kind)));
        Assert.Equal(expected.Contains("NoRepository"), problems.Any(p => p.IsCritical));
    }

    [Fact]
    public void ServerFindingsAreKeptWithTheirFile()
    {
        var enterprise = Repository("a.sources", "0", "https://enterprise.proxmox.com/debian/pve", "pve-enterprise");
        var disabled = Repository("a.sources", "1", "http://deb.debian.org/debian", "main", enabled: "0");
        var docker = Repository("b.list", "0", "https://download.docker.com/linux/debian", "test");
        var all = new AptRepositories([enterprise, disabled, docker], [Row(("handle", "enterprise"), ("status", "1"))], "")
        {
            Errors = [Row(("path", "c.list"), ("error", "line 3"))],
            Infos =
            [
                Row(("path", "a.sources"), ("index", "0"), ("kind", "origin"), ("message", "Proxmox")),
                Row(("path", "a.sources"), ("index", "1"), ("kind", "warning"), ("message", "꺼 둔 저장소")),
                Row(("path", "b.list"), ("index", "0"), ("kind", "ignore-pre-upgrade-warning"), ("message", "forky"))
            ]
        };

        Assert.Equal(["Unreadable c.list: line 3", "Reported b.list: forky"],
            AptRepositoryStatus.Judge(all, hasSubscription: true).Select(p => $"{p.Kind} {p.Detail}"));
        Assert.Null(AptRepositoryStatus.Of(enterprise, all, hasSubscription: true));
        Assert.Equal(AptProblemKind.EnterpriseWithoutSubscription, AptRepositoryStatus.Of(enterprise, all, hasSubscription: false));
        Assert.Null(AptRepositoryStatus.Of(disabled, all, hasSubscription: false));
        Assert.Equal(AptProblemKind.Reported, AptRepositoryStatus.Of(docker, all, hasSubscription: true));
        Assert.Null(AptRepositoryStatus.Of(docker, all with { Infos = [] }, hasSubscription: true)); // 남의 test 구성 요소
    }

    private static Dictionary<string, string> Repository(string path, string index, string uri, string components, string enabled = "1") =>
        Row(("path", path), ("index", index), ("URIs", uri), ("Components", components), ("Enabled", enabled));

    private static Dictionary<string, string> Row(params (string Key, string Value)[] fields) => fields.ToDictionary(f => f.Key, f => f.Value);

    // ------------------------------------------------------------ 복제 작업

    /// <summary>도는 중 → 지우는 중 → 꺼짐 → 실패 순으로 본다.</summary>
    [Theory]
    [InlineData("pid", "remove_job", "syncing")]
    [InlineData("remove_job", "disable", "deleting")]
    [InlineData("disable", "error", "disabled")]
    [InlineData("error", "", "failed")]
    [InlineData("", "", "ok")]
    public void ReplicationState(string first, string second, string state)
    {
        var job = new Dictionary<string, string> { ["id"] = "100-0", ["next_sync"] = "1790000000", [first] = "1", [second] = "1" };
        var shown = NodeSystemTabs.WithReplicationState(job);
        Assert.Equal(state, shown["_state"]);
        Assert.Equal("*/15", shown["schedule"]);
        Assert.Equal(job.ContainsKey("disable") ? "Mb_NextRunOff" : "1790000000", shown["next_sync"]);
    }

    // ------------------------------------------------------------ ACME

    private static readonly Dictionary<string, string> AcmeConfig = new()
    {
        ["acme"] = "account=default,domains=a.example.com;b.example.com",
        ["acmedomain0"] = "domain=pve1.example.com,plugin=cf,alias=val.example.net",
        ["acmedomain3"] = "www.example.org",
        ["acmedomain4"] = "domain=mail.example.org,plugin=standalone",
        ["digest"] = "abc"
    };

    /// <summary>입력 창이 처음 보이는 값 — 고친 칸만 바꿔 넣는다.</summary>
    private static Dictionary<string, string> AcmeInput(params (string Key, string Value)[] edits)
    {
        var input = new Dictionary<string, string> { ["account"] = NodeAcme.Account(AcmeConfig) };
        for (var slot = 0; slot < NodeAcme.Slots; slot++)
        {
            var domain = NodeAcme.Domain(AcmeConfig, slot);
            input[NodeAcme.DomainKey(slot)] = domain.Get("domain");
            input[NodeAcme.PluginKey(slot)] = NodeAcme.Plugin(domain);
        }

        foreach (var (key, value) in edits) input[key] = value;
        return input;
    }

    [Fact]
    public void AcmeUntouchedSendsNothing()
    {
        Assert.Empty(NodeAcme.Changes(AcmeConfig, AcmeInput()));
        Assert.Equal(["a.example.com", "b.example.com"], NodeAcme.HttpDomains(AcmeConfig));
    }

    [Fact]
    public void AcmeAccountKeepsHttpDomains()
    {
        var form = NodeAcme.Changes(AcmeConfig, AcmeInput(("account", "staging")));
        Assert.Equal(new() { ["acme"] = "account=staging,domains=a.example.com;b.example.com" }, form);
    }

    [Fact]
    public void AcmeDomainKeepsAliasAndOthers()
    {
        Assert.Equal(new() { ["acmedomain0"] = "domain=pve9.example.com,plugin=cf,alias=val.example.net" },
            NodeAcme.Changes(AcmeConfig, AcmeInput(("acmedomain0", "pve9.example.com"))));
        Assert.Equal(new() { ["acmedomain3"] = "domain=www.example.org,plugin=route53" },
            NodeAcme.Changes(AcmeConfig, AcmeInput(("plugin3", "route53"))));
    }

    [Fact]
    public void AcmeAddAndClear()
    {
        var form = NodeAcme.Changes(AcmeConfig,
            AcmeInput(("acmedomain0", ""), ("plugin0", ""), ("acmedomain4", ""), ("acmedomain1", "new.example.com")));
        Assert.Equal(new() { ["acmedomain1"] = "domain=new.example.com", ["delete"] = "acmedomain0,acmedomain4" }, form);
    }

    [Fact]
    public void AcmeWithoutConfigUsesDefaultAccount()
    {
        Assert.Equal("default", NodeAcme.Account(new Dictionary<string, string>()));
        Assert.Empty(NodeAcme.HttpDomains(new Dictionary<string, string>()));
    }
}
