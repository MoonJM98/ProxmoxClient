using ProxmoxClient.Presentation.Shared;
using ProxmoxClient.Core.Api;
using static ProxmoxClient.Presentation.Shared.ActionHelpers;
using static ProxmoxClient.Presentation.Shared.FormHelpers;

namespace ProxmoxClient.Presentation.Datacenter;

/// <summary>
///     데이터센터 접근 제어·풀 화면의 추가/수정/삭제 버튼. 권한 검사는 서버가 다시 하므로
///     여기서는 권한이 없을 게 뻔한 버튼만 숨긴다.
/// </summary>
internal static class AccessActions
{
    public static IReadOnlyList<TableAction> Groups(ProxmoxApiClient api)
    {
        return
        [
            new TableAction
            {
                LabelKey = "Action_Add", IconKey = "IconPlus",
                Run = (_, owner) => SubmitAsync(owner, "DcGroups_AddTitle",
                [
                    new FormField { Key = "groupid", LabelKey = "Table_Name", Required = true },
                    new FormField { Key = "comment", LabelKey = "Table_Comment" }
                ], values => api.Access.CreateGroupAsync(NonEmpty(values)), "DcGroups_Added")
            },
            new TableAction
            {
                LabelKey = "Action_Edit", IconKey = "IconPencil", NeedsSelection = true,
                Run = (row, owner) => SubmitAsync(owner, UiText.T("DcGroups_EditTitle", row!["groupid"]),
                [
                    new FormField { Key = "comment", LabelKey = "Table_Comment",
                        Initial = row.TryGetValue("comment", out var c) ? c : "" }
                ], values => api.Access.UpdateGroupAsync(row["groupid"], values), // delete 없음
                    "DcGroups_Updated", titleIsKey: false)
            },
            DeleteAction(row => UiText.T("DcGroups_DeleteConfirm", row["groupid"]),
                row => api.Access.DeleteGroupAsync(row["groupid"]), "DcGroups_Deleted")
        ];
    }

    public static IReadOnlyList<TableAction> Pools(ProxmoxApiClient api)
    {
        return
        [
            new TableAction
            {
                LabelKey = "Action_Add", IconKey = "IconPlus",
                Run = (_, owner) => SubmitAsync(owner, "DcPools_AddTitle",
                [
                    new FormField { Key = "poolid", LabelKey = "Table_Name", Required = true },
                    new FormField { Key = "comment", LabelKey = "Table_Comment" }
                ], values => api.Pools.CreateAsync(NonEmpty(values)), "DcPools_Added")
            },
            new TableAction
            {
                LabelKey = "Action_Edit", IconKey = "IconPencil", NeedsSelection = true,
                // 설명만 바꾼다 — 구성원 추가·삭제와 같은 수정 요청(서버 버전에 맞는 경로는 Core 가 고른다)
                Run = (row, owner) => SubmitAsync(owner, UiText.T("DcPools_EditTitle", row!["poolid"]),
                [
                    new FormField { Key = "comment", LabelKey = "Table_Comment",
                        Initial = row.TryGetValue("comment", out var c) ? c : "" }
                ], values => api.Pools.UpdateAsync(row["poolid"],
                    new Dictionary<string, string> { ["comment"] = values["comment"] }), "DcPools_Updated",
                    titleIsKey: false)
            },
            DeleteAction(row => UiText.T("DcPools_DeleteConfirm", row["poolid"]),
                row => api.Pools.DeleteAsync(row["poolid"]), "DcPools_Deleted"),
            new TableAction
            {
                LabelKey = "DcPools_Members", IconKey = "IconList", NeedsSelection = true,
                Run = (row, owner) => Task.FromResult(AppUi.ShowView(owner,
                    UiText.T("DcPools_MembersTitle", row!["poolid"]), PoolMembers.Create(api, row["poolid"])))
            }
        ];
    }

    /// <param name="fixedPath">주면 그 경로의 권한만 다룬다(게스트 창의 권한 탭 — /vms/{vmid}).</param>
    public static IReadOnlyList<TableAction> Acl(ProxmoxApiClient api, string? fixedPath = null)
    {
        return
        [
            new TableAction
            {
                LabelKey = "Action_Add", IconKey = "IconPlus", Run = (_, owner) => AddAclAsync(api, owner, fixedPath)
            },
            DeleteAction(row => UiText.T("DcAcl_DeleteConfirm", row["path"], row["ugid"], row["roleid"]),
                row => api.Access.UpdateAclAsync(new Dictionary<string, string>
                {
                    ["path"] = row["path"],
                    ["roles"] = row["roleid"],
                    [AclTargetKey(row["type"])] = row["ugid"],
                    ["delete"] = "1"
                }), "DcAcl_Deleted")
        ];
    }

    /// <summary>
    ///     권한 추가(PUT access/acl) — 경로와 대상을 적거나 고른다. 처음에는 비워 두어, 엉뚱한 곳이나 사람에게 주지 않는다.
    ///     역할은 NoAccess 로 시작한다(첫 항목 Administrator 가 실수로 부여되지 않게).
    /// </summary>
    private static async Task<string?> AddAclAsync(ProxmoxApiClient api, object? owner, string? fixedPath)
    {
        var roles = (await api.Access.ListRolesAsync()).ToDictionary(r => r["roleid"], r => Value(r, "privs"));
        List<FormField> fields = [];
        if (fixedPath is null)
            fields.Add(new FormField
            {
                Key = "path", LabelKey = "Table_Path", Required = true, Choices = await AclChoices.PathsAsync(api),
                Hint = UiText.T("Sec_AclPathHint"), Check = path => path.StartsWith('/') ? null : UiText.T("Sec_AclPathSlash")
            });
        fields.AddRange(
        [
            new FormField
            {
                Key = "who", LabelKey = "Table_UserOrGroup", Required = true, Choices = await AclChoices.PrincipalsAsync(api)
            },
            new FormField
            {
                Key = "roles", LabelKey = "Table_Role", Kind = FormFieldKind.Choice, Required = true,
                Choices = roles.Keys.Order(StringComparer.OrdinalIgnoreCase).Select(r => (r, r)).ToList(),
                Initial = roles.ContainsKey("NoAccess") ? "NoAccess" : "",
                HintFor = role => roles.TryGetValue(role, out var privs) ? RoleHint(privs) : null
            },
            new FormField { Key = "propagate", LabelKey = "Table_Propagate", Kind = FormFieldKind.Bool, Initial = "1" }
        ]);

        var title = UiText.T("DcAcl_AddTitle");
        return await SubmitAsync(owner, title, fields, async values =>
        {
            var path = fixedPath ?? values["path"];
            var (parameter, who) = AclChoices.Kind(values["who"]);
            var question = UiText.T("Sec_AclConfirm", path, UiText.T(who, values["who"]), values["roles"],
                UiText.T(values["propagate"] == "1" ? "Sec_AclBelowToo" : "Sec_AclPathOnly"));
            if (!await AppUi.ConfirmAsync(owner, question, title)) throw new WriteCancelledException("PUT", "access/acl");

            using var flow = AppUi.BeginWrite(title, confirmed: true);
            return await api.Access.UpdateAclAsync(new Dictionary<string, string>
            {
                ["path"] = path,
                ["roles"] = values["roles"],
                [parameter] = values["who"],
                ["propagate"] = values["propagate"]
            });
        }, "DcAcl_Added", titleIsKey: false);
    }

    /// <summary>역할이 허락하는 것 — 권한이 없는 역할은 이어받은 권한까지 막는다.</summary>
    private static string RoleHint(string privileges)
    {
        var names = privileges.Split(',', StringSplitOptions.RemoveEmptyEntries);
        return names.Length == 0 ? UiText.T("Sec_RoleNothing") : UiText.T("Sec_RolePrivileges", names.Length, string.Join(", ", names));
    }

    private static string AclTargetKey(string type)
    {
        return type switch
        {
            "group" => "groups",
            "token" => "tokens",
            _ => "users"
        };
    }
}
