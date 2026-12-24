using ProxmoxClient.Core.Api;
using ProxmoxClient.Core.Models;
using ProxmoxClient.Presentation.Guest;
using ProxmoxClient.Presentation.Shared;

namespace ProxmoxClient.Presentation.Datacenter;

/// <summary>데이터센터 접근 제어 화면의 표 — 사용자·그룹·역할·2단계 인증·권한·인증 영역·풀.</summary>
internal static partial class DatacenterTables
{
    private static readonly IReadOnlyList<TableColumn> UserColumns =
    [
        new() { Key = "userid", HeaderKey = "Table_UserId", Width = 130 },
        new() { Key = "enable", HeaderKey = "Table_Enabled", Width = 60, Format = TableFormats.Flag, Mobile = MobileColumn.Status,
            MobileText = CardText.Expired },
        new() { Key = "keys", HeaderKey = "Table_Tfa", Width = 80, Format = TfaState.InUse, Blank = _ => UiText.T("Sec_NotUsed") },
        TfaState.LockColumn,
        new() { Key = "expire", HeaderKey = "Table_Expires", Width = 120, Format = TableFormats.EpochMinutes, HideWhenEmpty = true },
        new() { Key = "firstname", HeaderKey = "Table_FirstName", Width = 70, HideWhenEmpty = true },
        new() { Key = "lastname", HeaderKey = "Table_LastName", Width = 60, HideWhenEmpty = true },
        new() { Key = "email", HeaderKey = "Table_Email", Width = 100, HideWhenEmpty = true, Mobile = MobileColumn.Summary },
        new() { Key = "groups", HeaderKey = "DcTab_Groups", Width = 80, Format = SpacedList, Mobile = MobileColumn.Summary },
        new() { Key = "comment", HeaderKey = "Table_Comment", Width = 0, Mobile = MobileColumn.Summary }
    ];

    private static readonly IReadOnlyList<TableColumn> GroupColumns =
    [
        new() { Key = "groupid", HeaderKey = "Table_Name", Width = 160 },
        new() { Key = "users", HeaderKey = "DcTab_Users", Width = 0, Format = SpacedList },
        new() { Key = "comment", HeaderKey = "Table_Comment", Width = 200 }
    ];

    private static readonly IReadOnlyList<TableColumn> RoleColumns =
    [
        new() { Key = "roleid", HeaderKey = "Table_Name", Width = 160 },
        new() { Key = "special", HeaderKey = "Table_BuiltIn", Width = 70, Format = TableFormats.Flag },
        new() { Key = "privs", HeaderKey = "Table_Privileges", Width = 0, Format = SpacedList, MobileText = CardText.Privileges }
    ];

    /// <summary>게스트 창의 권한 탭도 같은 열을 쓴다.</summary>
    internal static readonly IReadOnlyList<TableColumn> AclColumns =
    [
        new() { Key = "path", HeaderKey = "Table_Path", Width = 200, Mobile = MobileColumn.Summary },
        new() { Key = "type", HeaderKey = "Table_Type", Width = 80, Mobile = MobileColumn.Summary,
            Format = type => UiText.T(type switch { "group" => "Mb_AclGroup", "token" => "Main_AuthToken", _ => "Mb_AclUser" }) },
        new() { Key = "ugid", HeaderKey = "Table_UserOrGroup", Width = 180, Mobile = MobileColumn.Title },
        new() { Key = "roleid", HeaderKey = "Table_Role", Width = 0, Mobile = MobileColumn.Chip, MobileText = CardText.Role },
        new() { Key = "propagate", HeaderKey = "Table_Propagate", Width = 70, Format = TableFormats.Flag,
            Mobile = MobileColumn.Summary, MobileText = CardText.AclPropagate }
    ];

    private static readonly IReadOnlyList<TableColumn> RealmColumns =
    [
        new() { Key = "realm", HeaderKey = "Table_Name", Width = 140 },
        new() { Key = "type", HeaderKey = "Table_Type", Width = 120, Format = RealmActions.TypeName, Mobile = MobileColumn.Summary,
            MobileText = CardText.RealmKind },
        new() { Key = "tfa", HeaderKey = "Table_Tfa", Width = 90, Format = TfaState.TypeName, Mobile = MobileColumn.Summary,
            MobileText = CardText.RealmTfa },
        new() { Key = "comment", HeaderKey = "Table_Comment", Width = 0, Mobile = MobileColumn.Summary }
    ];

    private static readonly IReadOnlyList<TableColumn> PoolColumns =
    [
        new() { Key = "poolid", HeaderKey = "Table_Name", Width = 200 },
        new() { Key = "comment", HeaderKey = "Table_Comment", Width = 0 }
    ];

    /// <summary>서버가 쉼표로만 이어 준 목록을 읽기 좋게 띄운다.</summary>
    private static string SpacedList(string list) => list.Replace(",", ", ");

    public static TableSpec Users(ProxmoxApiClient api, PermissionsInfo permissions)
    {
        // full=1 — 그룹·토큰까지 받는다(웹 UI 와 같다)
        return new TableSpec(() => TfaState.WithLockAsync(api.Users.ListAsync(full: true)), UserColumns, "DcUsers_Hint",
            UserActions.Actions(api, permissions));
    }

    public static TableSpec Groups(ProxmoxApiClient api, PermissionsInfo permissions)
    {
        return new TableSpec(() => api.Access.ListGroupsAsync(), GroupColumns, "DcGroups_Hint",
            AccessActions.Groups(api).Needing(permissions.Missing("Group.Allocate")));
    }

    public static TableSpec Roles(ProxmoxApiClient api, PermissionsInfo permissions)
    {
        return new TableSpec(() => api.Access.ListRolesAsync(), RoleColumns, "DcRoles_Hint",
            AccessExtras.RoleActions(api).Needing(permissions.Missing("Sys.Modify")));
    }

    /// <summary>누구나 자기 2단계 인증을 등록·관리하고, 남의 것은 권한이 있어야 한다.</summary>
    public static TableSpec Tfa(ProxmoxApiClient api, PermissionsInfo permissions)
    {
        return new TableSpec(() => TfaState.WithLockAsync(api.Tfa.ListAsync()), AccessExtras.TfaColumns,
            "DcTfa_Hint", [..AppParts.Current.TfaRegistration(api), ..AccessExtras.TfaActions(api, permissions.Missing("User.Modify"))]);
    }

    public static TableSpec Acl(ProxmoxApiClient api, PermissionsInfo permissions)
    {
        return new TableSpec(() => api.Access.ListAclAsync(), AclColumns, "DcAcl_Hint",
            AccessActions.Acl(api).Needing(permissions.Missing("Permissions.Modify")));
    }

    public static TableSpec Realms(ProxmoxApiClient api, PermissionsInfo permissions)
    {
        return new TableSpec(() => api.Realms.ListAsync(), RealmColumns, "DcRealms_Hint",
            RealmActions.Actions(api, permissions));
    }

    /// <summary>그 경로에 직접 준 권한만 — VLAN 이 있는 VNet 이면 그 VLAN 에 준 것도.</summary>
    public static TableSpec AclAt(ProxmoxApiClient api, string path, string hintKey, PermissionsInfo permissions, bool hasVlans = false)
    {
        return new TableSpec(async () => (await api.Access.ListAclAsync())
                .Where(entry => entry["path"] == path || hasVlans && entry["path"].StartsWith(path + "/", StringComparison.Ordinal)).ToList(),
            AclColumns, hintKey, AccessActions.Acl(api, path, hasVlans).Needing(permissions.Missing("Permissions.Modify")));
    }

    public static TableSpec Pools(ProxmoxApiClient api, PermissionsInfo permissions,
        Action<IReadOnlyDictionary<string, string>, object?>? open = null)
    {
        return new TableSpec(() => api.Pools.ListAsync(), PoolColumns, "DcPools_Hint", PoolActions.Create(api, permissions, open));
    }
}
