using ProxmoxClient.Presentation.Datacenter;

namespace ProxmoxClient.Core.Tests;

/// <summary>SDN 입력 창이 보내기 전에 거르는 값.</summary>
public sealed class SdnFormTests
{
    [Theory]
    [InlineData("simple", "", true)]
    [InlineData("vlan", "", false)]
    [InlineData("vlan", "4094", true)]
    [InlineData("vlan", "4095", false)]
    [InlineData("qinq", "", true)]
    [InlineData("qinq", "5000", false)]
    [InlineData("vxlan", "", false)]
    [InlineData("evpn", "100000", true)]
    public void VnetTagFollowsTheZone(string zoneType, string tag, bool valid)
    {
        Assert.Equal(valid, SdnActions.TagProblem(zoneType, tag) is null);
    }

    [Theory]
    [InlineData("", true)]
    [InlineData("10.0.0.10 - 10.0.0.20", true)]
    [InlineData("10.0.0.10-10.0.0.20\n\nfd00::10 - fd00::20", true)]
    [InlineData("10.0.0.10 - 10.0.0.20\n10.0.0.30", false)]
    [InlineData("10.0.0.10 - 10.0.0.20 - 10.0.0.30", false)]
    [InlineData("10.0.0.10 - printer", false)]
    public void DhcpRangesNeedTwoAddresses(string ranges, bool valid)
    {
        var values = new Dictionary<string, string> { ["subnet"] = "10.0.0.0/24", ["dhcp-ranges"] = ranges };
        Assert.Equal(valid, SdnActions.ValidateSubnet(values) is null);
    }

    [Theory]
    [InlineData("ospf", true)] // IPv4 만 다룬다
    [InlineData("openfabric", false)] // IPv4·IPv6 가운데 하나면 된다
    public void OspfFabricNeedsAnIpv4Prefix(string protocol, bool required)
    {
        var fields = SdnFabrics.FabricFields(protocol, new Dictionary<string, string>());
        Assert.Equal(required, fields.Single(field => field.Key == "ip_prefix").Required);
    }

    /// <summary>이름만 적은 줄에는 name= 을 붙이고, 고르는 데만 쓴 칸은 보내지 않는다.</summary>
    [Fact]
    public void FabricNodeSendsOnlyItsOwnValues()
    {
        var pairs = SdnFabrics.NodePairs(new Dictionary<string, string>
        {
            ["ip"] = "10.0.0.1", ["_interfaces"] = "", ["interfaces"] = "ens19\nname=ens20,ip=10.0.1.1/31"
        }, "ospf");
        Assert.Equal(["protocol=ospf", "ip=10.0.0.1", "interfaces=name=ens19", "interfaces=name=ens20,ip=10.0.1.1/31"],
            pairs.Select(pair => $"{pair.Key}={pair.Value}"));
    }
}
