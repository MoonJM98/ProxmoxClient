using ProxmoxClient.Core.Models;
using ProxmoxClient.Core.Settings;
using ProxmoxClient.Presentation.Datacenter;
using ProxmoxClient.Presentation.Guest;
using ProxmoxClient.Presentation.Shared;

namespace ProxmoxClient.Core.Tests;

/// <summary>메인 화면·검색이 서버 값에서 만들어 내는 값 — 모르는 것은 0 이 아니라 빈칸이다.</summary>
public sealed class NavigationTests
{
    [Theory]
    [InlineData("qemu", "running", "0", "")] // VM 은 늘 0 으로 온다
    [InlineData("lxc", "stopped", "0", "")]
    [InlineData("lxc", "running", "50", "0.5")]
    [InlineData("node", "online", "25", "0.25")]
    [InlineData("storage", "available", "0", "0")] // 정말 비어 있는 저장소
    public void SearchShowsDiskUsageOnlyWhenKnown(string type, string status, string disk, string expected)
    {
        var row = new Dictionary<string, string>
        {
            ["type"] = type, ["node"] = "pve1", ["status"] = status, ["disk"] = disk, ["maxdisk"] = "100"
        };
        Assert.Equal(expected, SearchTab.ToSearchRows([row]).Single()["diskusage"]);
    }

    [Fact]
    public void SearchShowsTheShareOfTheNode()
    {
        var rows = SearchTab.ToSearchRows(
        [
            Guest("one-core", "pve1", "running", new() { ["cpu"] = "1", ["maxcpu"] = "1", ["mem"] = "10", ["memhost"] = "20" }),
            Guest("ct", "pve1", "running", new() { ["cpu"] = "0.5", ["maxcpu"] = "2", ["mem"] = "10" }),
            Guest("paused", "pve1", "paused", new() { ["cpu"] = "0", ["maxcpu"] = "2", ["mem"] = "10" }),
            Guest("off", "pve1", "stopped", new() { ["cpu"] = "0", ["maxcpu"] = "2", ["mem"] = "0" }),
            Guest("lost", "pve9", "running", new() { ["cpu"] = "1", ["maxcpu"] = "1", ["mem"] = "10" }),
            new Dictionary<string, string> { ["type"] = "node", ["node"] = "pve1", ["status"] = "online", ["maxcpu"] = "8", ["maxmem"] = "80" }
        ]).ToDictionary(row => row["description"], row => $"{row["nodecpu"]} {row["nodemem"]}");

        Assert.Equal("0.125 0.25", rows["one-core"]); // 1코어의 100% 는 8코어 노드의 12.5%
        Assert.Equal("0.125 0.125", rows["ct"]); // 호스트가 내준 메모리를 모르면 쓰는 메모리로
        Assert.Equal("0 0.125", rows["paused"]); // 멈춰 있어도 메모리는 쓰고 있다
        Assert.Equal(" ", rows["off"]);
        Assert.Equal(" ", rows["lost"]);
        Assert.Equal(" ", rows["pve1"]);

        static Dictionary<string, string> Guest(string name, string node, string status, Dictionary<string, string> usage) =>
            new(usage) { ["type"] = "qemu", ["name"] = name, ["node"] = node, ["status"] = status, ["maxmem"] = "40" };
    }

    [Fact]
    public void ShareOfTheNodeSurvivesReadingOnlyTheGuest()
    {
        var guest = new PveResource { Node = "pve1", Status = "running", CpuUsagePercent = 100, MaxCpu = 1 };
        guest.PlaceOn(new PveNode { CpuCount = 8 });
        Assert.Equal(12.5, guest.NodeCpuPercent);
        guest.MaxCpu = 1.5; // CPU 제한 — 올림한 코어 수(2)로 세면 부풀려진다
        Assert.Equal((2, 18.75), (guest.CpuCount, guest.NodeCpuPercent));
        guest.MaxCpu = 1;

        var changed = new List<string?>();
        guest.PropertyChanged += (_, e) => changed.Add(e.PropertyName);
        guest.CopyFrom(new PveResource { Node = "pve1", Status = "running", CpuUsagePercent = 40, MaxCpu = 1 }); // 상세는 게스트만 읽는다
        Assert.Equal(5.0, guest.NodeCpuPercent);
        Assert.Contains(nameof(PveResource.NodeCpuPercent), changed);

        guest.CopyFrom(new PveResource { Node = "pve2", Status = "running", CpuUsagePercent = 40, MaxCpu = 1 });
        Assert.Null(guest.NodeCpuPercent); // 옮겨 간 노드의 크기는 아직 모른다
    }

    [Theory]
    [InlineData("100", 0)] // 번호가 같다
    [InlineData("WEB-01", 0)]
    [InlineData("10", 1)] // 번호·이름의 앞
    [InlineData("web", 1)]
    [InlineData("01", 2)] // 이름 안
    [InlineData("prod", 3)] // 노드·태그·풀
    [InlineData("", 3)]
    [InlineData("web pve1", 1)] // 낱말이 여럿이면 가장 잘 맞은 것
    [InlineData("web pve2", null)] // 하나라도 없으면 맞지 않는다
    public void FindRankPutsTheClosestMatchFirst(string query, int? expected)
    {
        Assert.Equal(expected, FindRank.Of(query, "web-01", 100, ["pve1", null, "prod"]));
    }

    [Theory]
    [InlineData("", TagShape.Full, "Alpha,db_a,dba,web")] // 정하지 않으면 이름순(대소문자 무시)
    [InlineData("""{"ordering":"alphabetical","shape":"circle"}""", TagShape.Circle, "Alpha,db_a,dba,web")]
    [InlineData("""{"ordering":"config","shape":"none"}""", TagShape.None, "web,dba,Alpha,db_a")]
    public void TagsFollowTheDatacenterStyle(string style, TagShape shape, string order)
    {
        GuestTags.Apply(new Dictionary<string, string> { ["tag-style"] = style });
        Assert.Equal(shape, GuestTags.Shape);
        Assert.Equal(order, string.Join(',', GuestTags.Ordered(["web", "dba", "Alpha", "db_a"])));
        Assert.Empty(GuestTags.Colors);
    }

    [Fact]
    public void TagColorsDoNotOutliveTheServer()
    {
        GuestTags.Apply(new Dictionary<string, string> { ["tag-style"] = """{"color-map":"prod:FF0000;dev:FFEB3B:112233"}""" });
        Assert.Equal(("FFEB3B", "112233"), GuestTags.Colors["dev"]);
        Assert.Equal("FF0000", GuestTags.Colors["prod"].Back);

        GuestTags.Apply(new Dictionary<string, string>());
        Assert.Empty(GuestTags.Colors);
    }

    [Theory]
    [InlineData(0, 200)] // 잘못 저장된 값
    [InlineData(150, 150)]
    public void TaskPanelHeightIsNeverTooSmall(double saved, double expected)
    {
        Assert.Equal(expected, new AppSettings { TaskPanelHeight = saved }.Normalize().TaskPanelHeight);
    }

    [Fact]
    public void LockDoesNotOutliveTheStatusItCameWith()
    {
        var guest = new PveResource { Status = "stopped", Lock = "suspended" };
        Assert.True(guest.IsHibernated);

        guest.HoldStatus("running"); // 이어서 켰다
        guest.CopyFrom(new PveResource { Status = "stopped", Lock = "suspended" }); // 몇 초 늦은 목록
        Assert.Null(guest.Lock);

        guest.CopyFrom(new PveResource { Status = "running", Lock = "backup" }); // 따라온 목록
        Assert.Equal("backup", guest.Lock);
        Assert.False(guest.IsHibernated);
    }
}
