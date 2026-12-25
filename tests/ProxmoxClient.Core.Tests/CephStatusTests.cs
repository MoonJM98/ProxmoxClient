using ProxmoxClient.Core.Models;

namespace ProxmoxClient.Core.Tests;

public sealed class CephStatusTests
{
    [Fact]
    public void ParsesHealthAndSkipsMutedWarnings()
    {
        var status = CephStatus.Parse("""
            {"health":{"status":"HEALTH_ERR","checks":{
              "OSD_DOWN":{"severity":"HEALTH_WARN","summary":{"message":"1 osds down","count":1},"muted":false,
                          "detail":[{"message":"osd.3 is down"},{"message":"osd.4 is down"}]},
              "MON_CLOCK_SKEW":{"severity":"HEALTH_WARN","summary":{"message":"clock skew","count":1},"muted":true},
              "OSD_NEARFULL":{"severity":"HEALTH_WARN","summary":{"message":"1 nearfull osd"},"muted":1},
              "PG_DAMAGED":{"severity":"HEALTH_ERR","summary":{"message":"2 pgs inconsistent","count":2}}}},
             "osdmap":{"num_osds":4,"num_up_osds":3,"num_in_osds":2},"pgmap":{"bytes_used":1200,"bytes_total":6000}}
            """);

        Assert.Equal("HEALTH_ERR", status.Health);
        Assert.Equal(["2 pgs inconsistent", "1 osds down"], status.Warnings); // 심각한 것부터
        Assert.Equal(["MON_CLOCK_SKEW", "OSD_NEARFULL"], status.Checks.Where(check => check.Muted).Select(check => check.Code));
        Assert.Equal("osd.3 is down\nosd.4 is down", status.Checks.Single(check => check.Code == "OSD_DOWN").Details);
        Assert.Equal((4, 3, 2), (status.Osds, status.OsdsUp, status.OsdsIn));
        Assert.Equal((1200, 6000), (status.UsedBytes, status.TotalBytes));
    }

    [Fact]
    public void ParsesServicesAndPgGroups()
    {
        var status = CephStatus.Parse("""
            {"quorum_names":["a","b"],"monmap":{"mons":[{"name":"a"},{"name":"b"},{"name":"c"}]},
             "mgrmap":{"active_name":"a","standbys":[{"name":"b"}]},
             "fsmap":{"by_rank":[{"status":"up:active"},{"status":"up:replay"}],"up:standby":2},
             "pgmap":{"num_pgs":20,"pgs_by_state":[
               {"state_name":"active+clean","count":10},{"state_name":"active+clean+scrubbing+deep","count":2},
               {"state_name":"active+undersized+degraded+remapped+backfilling","count":4},
               {"state_name":"active+clean+inconsistent","count":1},{"state_name":"active+degraded","count":2},
               {"state_name":"laggy","count":1}]}}
            """);

        Assert.Equal((3, 2), (status.Monitors, status.MonitorsInQuorum));
        Assert.Equal(new CephDaemons(1, 1), status.Managers);
        Assert.Equal(new CephDaemons(1, 2), status.MetadataServers);
        Assert.Equal(20, status.Pgs);
        Assert.Equal([(CephPgLevel.Critical, 1), (CephPgLevel.Warning, 6), (CephPgLevel.Busy, 2), (CephPgLevel.Clean, 10), (CephPgLevel.Unknown, 1)],
            status.PgLevels);
    }

    [Fact]
    public void ParsesSpeedAndRecovery()
    {
        var busy = CephStatus.Parse("""
            {"pgmap":{"read_bytes_sec":100,"write_bytes_sec":200,"read_op_per_sec":3,"write_op_per_sec":4,
              "degraded_objects":20,"misplaced_objects":5,"misplaced_total":100,"degraded_total":100,"recovering_bytes_per_sec":1000}}
            """);

        Assert.Equal((100, 200, 3, 4), busy.Speed);
        Assert.True(busy.Recovery.IsNeeded);
        Assert.Equal((75, 1000), (busy.Recovery.Percent, busy.Recovery.BytesPerSecond));

        var idle = CephStatus.Parse("""{"pgmap":{"num_pgs":1}}"""); // 아무 일도 없으면 서버가 값을 보내지 않는다
        Assert.Equal(default, idle.Speed);
        Assert.False(idle.Recovery.IsNeeded);
    }

    [Fact]
    public void KnowsWhichDaemonsAWarningKeepsFromRestarting()
    {
        const string json = """
            {"health":{"checks":{
              "OSDMAP_FLAGS":{"severity":"HEALTH_WARN","blocks-restart":{"osd":1,"mon":1,"mgr":0,"mds":0}},
              "RECENT_CRASH":{"severity":"HEALTH_WARN"}}}}
            """;
        var status = CephStatus.Parse(json);

        Assert.Equal(["osd,mon", ""], status.Checks.Select(check => check.Blocks));
        Assert.Equal(status.Checks, CephStatus.Parse(json).Checks); // 화면은 달라졌을 때만 새로 그린다
    }

    [Fact]
    public void CountsOsdsStillOnTheOldVersion()
    {
        var osds = CephVersions.Osds("""
            {"node":{"pve1":{"version":{"str":"19.2.3","parts":[19,2,3]}}},
             "osd":[{"id":0,"hostname":"pve1","ceph_version_short":"19.2.3"},{"id":1,"hostname":"pve1.example.com","ceph_version_short":"19.2.2"},
                    {"id":2,"hostname":"pve2","ceph_version_short":"19.2.3"}]}
            """);

        Assert.Equal([("pve1", false), ("pve1", true), ("pve2", null)], osds);
        Assert.Empty(CephVersions.Osds("{}"));
    }

    [Fact]
    public void EmptyStatusIsEmpty()
    {
        var status = CephStatus.Parse("{}");

        Assert.Equal(string.Empty, status.Health);
        Assert.Empty(status.Warnings);
        Assert.Equal(0, status.TotalBytes);
    }
}
