using System.Text.Json;
using ProxmoxClient.Core.Api;
using ProxmoxClient.Core.Formatting;
using ProxmoxClient.Core.Models;
using ProxmoxClient.Presentation.Datacenter;
using ProxmoxClient.Presentation.Node;

namespace ProxmoxClient.Core.Tests;

/// <summary>노드 관리에 더한 화면의 값 풀이.</summary>
public sealed class Node2Tests
{
    // ------------------------------------------------------------ ZFS 풀

    [Fact]
    public void ZfsDevicesKeepTheirDepth()
    {
        var pool = Zfs("""
            {"name":"data","state":"DEGRADED","scan":"scrub repaired 0B","errors":"No known data errors","children":[
              {"name":"data","state":"DEGRADED","read":0,"write":0,"cksum":0,"msg":"","children":[
                {"name":"mirror-0","state":"DEGRADED","read":0,"write":0,"cksum":0,"msg":"","children":[
                  {"name":"/dev/sdb1","state":"ONLINE","read":0,"write":0,"cksum":12,"msg":""},
                  {"name":"/dev/sdc1","state":"FAULTED","read":3,"write":"118","cksum":0,"msg":"too many errors"}]}]},
              {"name":"spares","msg":"","children":[{"name":"/dev/sdd","state":"AVAIL","msg":""}]}]}
            """);

        Assert.Equal([("data", 0), ("mirror-0", 1), ("/dev/sdb1", 2), ("/dev/sdc1", 2), ("spares", 0), ("/dev/sdd", 1)],
            pool.Devices.Select(d => (d.Name, d.Depth)));
        Assert.Equal([true, true, true, true, false, false], pool.Devices.Select(d => d.HasProblem));
        Assert.Equal([3, 118, 0], pool.Devices[3].Errors);
        Assert.Empty(pool.Devices[5].Errors);
        Assert.Equal(("", ""), (pool.Status, pool.Action));
        Assert.False(pool.HasDataErrors);
        Assert.True(Zfs("""{"state":"ONLINE","errors":"2 data errors, use '-v' for a list"}""").HasDataErrors);
    }

    // ------------------------------------------------------------ 파티션

    /// <summary>서버는 이름순(sda10 이 sda2 앞)으로 주고, 디스크 이름도 서로의 앞부분일 수 있다(sda · sdaa).</summary>
    [Fact]
    public void PartitionsFollowTheirDiskInNumberOrder()
    {
        var rows = DiskTabs.ToDiskRows(
        [
            Row(("devpath", "/dev/sda"), ("used", "partitions")), Row(("devpath", "/dev/sda1"), ("parent", "/dev/sda"), ("used", "EFI"), ("mounted", "1")),
            Row(("devpath", "/dev/sda10"), ("parent", "/dev/sda"), ("used", "LVM"), ("osdid", "3"), ("db", "1")),
            Row(("devpath", "/dev/sda2"), ("parent", "/dev/sda"), ("osdid", "-1")), Row(("devpath", "/dev/sdaa"), ("used", "partitions")),
            Row(("devpath", "/dev/sdaa1"), ("parent", "/dev/sdaa"), ("used", "ceph"), ("osdid", "4"), ("osdid-list", "4, 5"))
        ]);

        Assert.Equal(["/dev/sda", "└ sda1", "└ sda2", "└ sda10", "/dev/sdaa", "└ sdaa1"], rows.Select(row => row["_device"]));
        Assert.Equal(["Nh_DiskPartitions", "EFI · Nh_DiskMounted", "Nh_DiskUnused", "LVM · osd.3 · DB", "Nh_DiskPartitions", "ceph · osd.4 · osd.5"],
            rows.Select(row => row["_usage"]));
        Assert.Equal("Nh_DiskPartitions (EFI · Nh_DiskMounted, Nh_DiskUnused, LVM · osd.3 · DB)", DiskChoices.Usage(rows[0]));
    }

    [Theory]
    [InlineData("pve1")]
    [InlineData("pve1-2", "pve1")]
    [InlineData("pve1-3", "pve1", "pve1-2", "pve2")]
    [InlineData("pve1-2", "pve1", "pve1-3")]
    public void MdsGetsAFreeName(string expected, params string[] used)
    {
        Assert.Equal(expected, CephMds.FreeName("pve1", used.ToHashSet()));
    }

    [Fact]
    public void TimeZoneNamesAreWhole()
    {
        Assert.Contains("UTC", TimeZoneNames.All);
        Assert.Contains("Asia/Seoul", TimeZoneNames.All);
        Assert.Contains("America/Argentina/Buenos_Aires", TimeZoneNames.All);
        Assert.Contains("Pacific/Wallis", TimeZoneNames.All);
        Assert.Equal(TimeZoneNames.All.Count, TimeZoneNames.All.Distinct().Count());
        Assert.DoesNotContain(TimeZoneNames.All, zone => zone.Any(char.IsWhiteSpace) || zone.EndsWith('/'));
    }

    // ------------------------------------------------------------ apt 이력

    /// <summary>끝난 시각이 없는 실행은 도는 중이거나 끊긴 것이고, 서버도 모르면 running 이 없다.</summary>
    [Theory]
    [InlineData("""{"end-time":2}""", "ok")]
    [InlineData("""{"end-time":2,"error":"dpkg 1"}""", "error")]
    [InlineData("""{"running":true}""", "running")]
    [InlineData("""{"running":1}""", "running")]
    [InlineData("""{"running":false}""", "warning")]
    [InlineData("""{"running":0}""", "warning")]
    [InlineData("{}", "unknown")]
    public void AptRunsTellHowTheyEnded(string run, string state)
    {
        Assert.Equal(state, AptHistory.ToRun(ProxmoxApiClient.NestedRows(run)[0])["state"]);
    }

    [Fact]
    public void AptRunsSumUpTheirPackages()
    {
        var run = AptHistory.ToRun(ProxmoxApiClient.NestedRows("""
            {"start-time":1,"packages":[{"package":"a","action":"upgrade"},{"package":"b","action":"install"},{"package":"c","action":"upgrade"}]}
            """)[0]);
        Assert.Equal(("NodeApt_Upgrade 2 · Nd_AptInstall 1", "a, b, c"), (run["_changes"], run["_names"]));
        Assert.Equal(["a", "b", "c"], ProxmoxApiClient.NestedRows(run["_packages"]).Select(change => change["package"]));
        Assert.Equal(("", ""), (AptHistory.ToRun(Row())["_changes"], AptHistory.ToRun(Row())["_names"]));
    }

    [Fact]
    public void ChangelogsAreGroupedBySource()
    {
        var text = AptHistory.ChangelogText(ProxmoxApiClient.NestedRows("""
            {"source":"ceph","packages":[{"package":"ceph-base","action":"upgrade","old-version":"1","new-version":"2"},
              {"package":"ceph-common","action":"upgrade","old-version":"1","new-version":"2"},{"package":"ceph-new","action":"install","new-version":"2"}],
             "entries":[{"package":"ceph","version":"2","distributions":"trixie","urgency":"medium","changes":"\n  * fix\n","maintainer":"M","date":"D"}]},
            {"packages":[{"package":"gone","action":"purge","old-version":"3"}],"entries":[]},
            {"packages":[{"package":"net","action":"reinstall","old-version":"4","new-version":"4"}],"error":"404","entries":[]}
            """));
        Assert.Equal("""
            ■ ceph-base, ceph-common  1 → 2
            ■ ceph-new  2 (Nd_AptInstall)

            ceph (2) trixie; urgency=medium

              * fix

             -- M  D


            ■ gone  3 (Nd_AptPurge)

            Nd_ChangelogNone


            ■ net  4 (Nd_AptReinstall)

            404
            """, text, ignoreLineEndingDifferences: true);
    }

    // ------------------------------------------------------------ ACME 계정

    /// <summary>인증 기관마다 답하는 것이 다르다 — 이메일이나 만든 시각을 알려 주지 않는 곳도 있다.</summary>
    [Fact]
    public void AcmeAccountShowsWhatTheCaTold()
    {
        IReadOnlyList<IReadOnlyDictionary<string, string>> directories =
            [new Dictionary<string, string> { ["name"] = "Let's Encrypt V2", ["url"] = "https://acme.example.com/directory" }];

        Dictionary<string, string> Lines(string account, string directory) => AcmeAccounts.AccountCard("default",
            new Dictionary<string, string> { ["account"] = account, ["directory"] = directory }, directories).Lines.ToDictionary();

        var known = Lines("""{"status":"valid","contact":["mailto:a@example.com","mailto:b@example.com"],"createdAt":"2026-03-02T04:05:06.123456789Z"}""",
            "https://acme.example.com/directory");
        Assert.Equal("a@example.com, b@example.com", known["Table_Email"]);
        Assert.Equal(TimeFormatter.Full(new DateTime(2026, 3, 2, 4, 5, 6, DateTimeKind.Utc)), known["BackupList_Created"]);
        Assert.Equal("Let's Encrypt V2", known["DcAcme_Directory"]);

        var custom = Lines("""{"status":"valid"}""", "https://ca.example.com/directory");
        Assert.Equal(("", "", ""), (custom["Table_Email"], custom["BackupList_Created"], custom["DcAcme_Directory"]));
        Assert.Equal("https://ca.example.com/directory", custom["Nd_AcmeUrl"]);
    }

    private static Dictionary<string, string> Row(params (string Key, string Value)[] fields) => fields.ToDictionary(f => f.Key, f => f.Value);

    private static ZfsPool Zfs(string json) => ZfsPool.Parse(JsonDocument.Parse(json).RootElement);
}
