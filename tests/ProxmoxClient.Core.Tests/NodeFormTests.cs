using ProxmoxClient.Presentation.Guest.Tabs;
using ProxmoxClient.Presentation.Node;
using Row = System.Collections.Generic.IReadOnlyDictionary<string, string>;

namespace ProxmoxClient.Core.Tests;

/// <summary>노드 네트워크·옵션 입력 창이 보내기 전에 거르는 값과 채워 두는 값.</summary>
public sealed class NodeFormTests
{
    private static readonly IReadOnlyList<Row> Devices =
    [
        Device("eno1", "eth"), Device("eno2", "eth"), Device("eno3", "eth"), Device("eno4", "eth"), Device("eno5", "eth", ("cidr", "10.0.0.2/24")),
        Device("bond0", "bond", ("slaves", "eno2 eno3")), Device("vmbr0", "bridge", ("bridge_ports", "eno1")), Device("vmbr1", "bridge"),
        Device("vmbr0.10", "vlan")
    ];

    [Theory]
    [InlineData("bridge", "vmbr2", "vmbr0")]
    [InlineData("bond", "bond1", "bond0")]
    [InlineData("vlan", "vmbr0.11", "vmbr0.10")]
    public void NewDevicesGetTheFirstFreeName(string type, string name, string onEmptyNode)
    {
        Assert.Equal(name, NetworkForm.NextName(type, Devices));
        Assert.Equal(onEmptyNode, NetworkForm.NextName(type, []));
        Assert.Null(NetworkForm.NameProblem(type, name, Devices));
    }

    [Theory]
    [InlineData("bridge", "vmbr1", false)]
    [InlineData("bridge", "lanbridge", true)]
    [InlineData("bridge", "lanbridge01", false)]
    [InlineData("bridge", "0lan", false)]
    [InlineData("bond", "bond12", true)]
    [InlineData("bond", "lan", false)]
    [InlineData("vlan", "eno1.20", true)]
    [InlineData("vlan", "vlan10", true)]
    [InlineData("vlan", "lan-guest", false)]
    public void NamesTheServerCannotUseAreRefused(string type, string name, bool valid)
    {
        Assert.Equal(valid, NetworkForm.NameProblem(type, name, Devices) is null);
    }

    [Fact]
    public void OnlyUnusedDevicesAreOffered()
    {
        Assert.Equal(["eno4"], NetworkForm.Free(Devices));
    }

    [Theory]
    [InlineData("", true)]
    [InlineData("10 20 30-40", true)]
    [InlineData("10,20;30-40", true)]
    [InlineData("2-4094", true)]
    [InlineData("1-10", false)]
    [InlineData("40-30", false)]
    [InlineData("10-20-30", false)]
    [InlineData("4095", false)]
    [InlineData("-5", false)]
    [InlineData("all", false)]
    public void VlansAreTagsOrRanges(string text, bool valid)
    {
        Assert.Equal(valid, NetworkForm.VlansProblem(text) is null);
    }

    [Theory]
    [InlineData("aa:bb:cc:dd:ee:01", true)]
    [InlineData("AA:BB:CC:DD:EE:01,bind-interface=vmbr0", true)]
    [InlineData("bind-interface=vmbr0,mac=AA:BB:CC:DD:EE:01,broadcast-address=10.0.0.255", true)]
    [InlineData("AA:BB:CC:DD:EE", false)]
    [InlineData("AB:BB:CC:DD:EE:01", false)] // 여러 대에 보내는 주소는 서버가 받지 않는다
    [InlineData("mac=,bind-interface=vmbr0", false)]
    [InlineData("bind-interface=vmbr0", false)]
    public void WakeOnLanNeedsAMac(string value, bool valid)
    {
        Assert.Equal(valid, NodeOptionEditors.WakeOnLan().Validate!(new Dictionary<string, string> { ["wakeonlan"] = value }) is null);
    }

    [Theory]
    [InlineData("37.5665, 126.9780", "latitude=37.5665,longitude=126.9780")]
    [InlineData("-33.86,151", "latitude=-33.86,longitude=151")]
    [InlineData("-90 -180", "latitude=-90,longitude=-180")]
    [InlineData("90.1, 126", null)]
    [InlineData("37.5, 180.1", null)]
    [InlineData("37.5", null)]
    [InlineData("37.5, 127, 3", null)]
    [InlineData("서울", null)]
    public void LocationTakesPastedCoordinates(string typed, string? sent)
    {
        var editor = NodeOptionEditors.Location();
        var problem = editor.Fields("", new Dictionary<string, string>()).First().Check!(typed);
        Assert.Equal(sent is null, problem is not null);
        if (sent is not null) Assert.Equal(sent, Location(editor, typed, ""));
    }

    [Fact]
    public void LocationKeepsWhatItDoesNotKnowAndIsClearedByEmptyCoordinates()
    {
        var editor = NodeOptionEditors.Location();
        const string raw = "latitude=1,longitude=2,name=옛 이름,new=1";
        Assert.Equal("옛 이름 (1, 2)", editor.Display!(raw));
        Assert.Equal(["1, 2", "옛 이름"], editor.Fields(raw, new Dictionary<string, string>()).Select(field => field.Initial));
        Assert.Equal("latitude=3,longitude=4,new=1", Location(editor, "3, 4", "", raw));
        Assert.Equal("", Location(editor, "", "", raw));
        Assert.NotNull(editor.Validate!(new Dictionary<string, string> { ["coordinates"] = "", ["place"] = "서울" }));
    }

    private static string Location(OptionEditor editor, string coordinates, string name, string raw = "")
    {
        return editor.Build(new Dictionary<string, string> { ["coordinates"] = coordinates, ["place"] = name }, raw)["location"];
    }

    private static Row Device(string name, string type, params (string Key, string Value)[] values)
    {
        return values.Append(("iface", name)).Append(("type", type)).ToDictionary(v => v.Item1, v => v.Item2);
    }
}
