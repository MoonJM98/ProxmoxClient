using ProxmoxClient.Core.Api;
using ProxmoxClient.Core.Models;
using ProxmoxClient.Core.Profiles;
using ProxmoxClient.Presentation.Datacenter;

namespace ProxmoxClient.Core.Tests;

public class AccountActionsTests
{
    [Theory]
    [InlineData("root@pam", "DcUsers_Password DcTab_Tfa DcTokens_Button DcUsers_Permissions")]
    [InlineData("kim@corp-ldap", "DcTab_Tfa DcTokens_Button DcUsers_Permissions")] // 암호는 그 인증 시스템에 있다
    public void SignedInUser(string user, string expected)
    {
        Assert.Equal(expected, Labels(new ConnectionProfile { Host = "pve", UserName = user }));
    }

    [Fact]
    public void ApiTokenHasNoPasswordOrTwoFactor()
    {
        Assert.Equal("DcTokens_Button DcUsers_Permissions",
            Labels(new ConnectionProfile { Host = "pve", AuthMode = AuthMode.ApiToken, ApiTokenId = "root@pam!ci" }));
    }

    private static string Labels(ConnectionProfile profile)
    {
        using var api = new ProxmoxApiClient(profile);
        return string.Join(' ', AccountActions.Create(api, new PermissionsInfo()).Select(action => action.LabelKey));
    }
}
