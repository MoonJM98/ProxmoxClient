using ProxmoxClient.Core.Profiles;

namespace ProxmoxClient.Core.Tests;

/// <summary>서버 주소 칸 — 붙여 넣은 웹 주소에서 호스트와 포트만 남긴다.</summary>
public sealed class ServerAddressTests
{
    [Theory]
    [InlineData("pve.example.com", "pve.example.com", null)]
    [InlineData("  192.168.0.10  ", "192.168.0.10", null)]
    [InlineData("192.168.0.10:8007", "192.168.0.10", 8007)]
    [InlineData("https://pve.example.com:8006/", "pve.example.com", 8006)]
    [InlineData("https://pve.example.com:8006/#v1:0:18:4:::::::", "pve.example.com", 8006)]
    [InlineData("https://pve.example.com", "pve.example.com", null)]
    [InlineData("https://pve.example.com:443/pve2/", "pve.example.com", 443)]
    [InlineData("HTTPS://root@pve:8006?x=1", "pve", 8006)]
    [InlineData("https://[fe80::1]:8006/", "[fe80::1]", 8006)]
    [InlineData("[2001:443::1]", "[2001:443::1]", null)]
    [InlineData("fe80::1%eth0", "fe80::1%eth0", null)] // 대괄호 없는 IPv6 는 그대로
    [InlineData("2001:db8::21", "2001:db8::21", null)]
    [InlineData("1:2:3:4:5:6:7:8", "1:2:3:4:5:6:7:8", null)]
    [InlineData("", "", null)]
    public void Parse(string text, string host, int? port)
    {
        Assert.Equal((host, port), ServerAddress.Parse(text));
    }
}
