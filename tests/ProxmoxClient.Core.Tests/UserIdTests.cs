using ProxmoxClient.Core.Profiles;

namespace ProxmoxClient.Core.Tests;

/// <summary>로그인 아이디 — 이름에 @ 가 들어도 영역을 바로 나누고 붙인다.</summary>
public sealed class UserIdTests
{
    [Theory]
    [InlineData("root@pam", "root", "pam")]
    [InlineData("kim@example.com@corp-ad", "kim@example.com", "corp-ad")]
    [InlineData("root", "root", "")]
    [InlineData("", "", "")]
    public void Split(string userId, string name, string realm)
    {
        Assert.Equal((name, realm), UserId.Split(userId));
    }

    [Theory]
    [InlineData("root", "root@corp-ad")]
    [InlineData("kim@example.com", "kim@example.com@corp-ad")] // 없는 영역이면 이름의 일부다
    [InlineData("alice@pve", "alice@pve")] // 영역까지 적음
    [InlineData("kim@example.com@corp-ad", "kim@example.com@corp-ad")]
    public void JoinsPickedRealm(string typed, string expected)
    {
        Assert.Equal(expected, UserId.Join(typed, "corp-ad", ["pam", "pve", "corp-ad"], ""));
    }

    [Fact]
    public void TrustsTypedRealmWithoutServerList()
    {
        Assert.Equal("kim@corp-ad", UserId.Join("kim@corp-ad", "pam", null, "root@pam"));
        Assert.Equal("kim@example.com@corp-ad", UserId.Join("kim@example.com", "corp-ad", null, "kim@example.com@corp-ad"));
    }
}
