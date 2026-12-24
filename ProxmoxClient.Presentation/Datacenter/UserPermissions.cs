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

    /// <param name="user">토큰이면 그 주인.</param>
    public static TableAction Action(ProxmoxApiClient api, string idKey, string? user = null)
    {
        return new TableAction
        {
            LabelKey = "DcUsers_Permissions", IconKey = "IconLockOpen", NeedsSelection = true,
            Run = (row, owner) =>
            {
                var id = user is null ? row![idKey] : $"{user}!{row![idKey]}";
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
