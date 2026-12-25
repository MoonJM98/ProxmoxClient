using ProxmoxClient.Core.Api;
using ProxmoxClient.Core.Models;
using ProxmoxClient.Presentation.Shared;

namespace ProxmoxClient.Presentation.Datacenter;

/// <summary>사용자·토큰의 실제 권한 보기 — 권한마다 한 줄, 아래 경로까지 미치는지와 함께.</summary>
internal static class UserPermissions
{
    public static readonly IReadOnlyList<TableColumn> Columns =
    [
        new() { Key = "path", HeaderKey = "Table_Path", Width = 260 },
        new() { Key = "priv", HeaderKey = "DcRoles_Privs", Width = 260 },
        new() { Key = "reach", HeaderKey = "Sec_PermReach", Width = 0 }
    ];

    /// <param name="idOf">줄의 사용자(user@realm)나 토큰(user@realm!name).</param>
    public static TableAction Action(ProxmoxApiClient api, PermissionsInfo permissions, Func<IReadOnlyDictionary<string, string>, string> idOf)
    {
        return new TableAction
        {
            LabelKey = "DcUsers_Permissions", IconKey = "IconLockOpen", NeedsSelection = true,
            Lacks = row => row is null || AccountActions.IsSelf(api, row["userid"]) ? null : permissions.Missing("Sys.Audit"),
            Run = (row, owner) =>
            {
                var id = idOf(row!);
                return Task.FromResult(AppUi.ShowView(owner, UiText.T("DcUsers_PermissionsTitle", id),
                    AppParts.Current.Permissions(api, id)));
            }
        };
    }

    public static async Task<IReadOnlyList<EffectivePermission>> ReadAsync(ProxmoxApiClient api, string id)
    {
        return EffectivePermission.Parse(await api.Users.PermissionsAsync(id));
    }

    public static IReadOnlyList<IReadOnlyDictionary<string, string>> Rows(IEnumerable<EffectivePermission> permissions)
    {
        return permissions.Select(p => new Dictionary<string, string>
        {
            ["path"] = p.Path, ["priv"] = p.Privilege, ["reach"] = UiText.T(p.Propagates ? "Sec_AclBelowToo" : "Sec_AclPathOnly")
        }).ToList();
    }
}
