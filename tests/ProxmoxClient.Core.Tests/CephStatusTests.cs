using ProxmoxClient.Core.Models;

namespace ProxmoxClient.Core.Tests;

public sealed class CephStatusTests
{
    [Fact]
    public void ParsesHealthAndSkipsMutedWarnings()
    {
        var status = CephStatus.Parse("""
            {"health":{"status":"HEALTH_WARN","checks":{
              "OSD_DOWN":{"severity":"HEALTH_WARN","summary":{"message":"1 osds down","count":1},"muted":false},
              "MON_CLOCK_SKEW":{"severity":"HEALTH_WARN","summary":{"message":"clock skew","count":1},"muted":true}}},
             "osdmap":{"num_osds":4,"num_up_osds":3,"num_in_osds":2},"pgmap":{"bytes_used":1200,"bytes_total":6000}}
            """);

        Assert.Equal("HEALTH_WARN", status.Health);
        Assert.Equal(["1 osds down"], status.Warnings);
        Assert.Equal((4, 3, 2), (status.Osds, status.OsdsUp, status.OsdsIn));
        Assert.Equal((1200, 6000), (status.UsedBytes, status.TotalBytes));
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
