using System.Text.RegularExpressions;
using ProxmoxClient.Core.Api;
using ProxmoxClient.Core.Api.Versioning;
using ProxmoxClient.Core.Models;
using ProxmoxClient.Presentation.Shared;
using static ProxmoxClient.Presentation.Shared.ActionHelpers;
using static ProxmoxClient.Presentation.Shared.FormHelpers;

namespace ProxmoxClient.Presentation.Datacenter;

/// <summary>풀 표의 작업 — 만들기·설명 수정·삭제, 구성원과 권한 보기, 풀의 게스트 일괄 작업.</summary>
internal static partial class PoolActions
{
    /// <summary>풀 안의 풀은 세 단계(a/b/c)까지다.</summary>
    private const int MaxDepth = 3;

    /// <param name="open">구성원을 두 번 눌렀을 때 그 게스트·저장소를 여는 동작.</param>
    public static IReadOnlyList<TableAction> Create(ProxmoxApiClient api, PermissionsInfo permissions,
        Action<IReadOnlyDictionary<string, string>, object?>? open)
    {
        var canEdit = permissions.Has("Pool.Allocate");
        var actions = new List<TableAction>();
        if (canEdit)
        {
            actions.Add(new TableAction
            {
                LabelKey = "Action_Add", IconKey = "IconPlus", Run = (_, owner) => AddAsync(api, owner)
            });
            actions.Add(new TableAction
            {
                LabelKey = "Action_Edit", IconKey = "IconPencil", NeedsSelection = true,
                Run = (row, owner) => SubmitAsync(owner, UiText.T("DcPools_EditTitle", row!["poolid"]),
                [
                    new FormField { Key = "comment", LabelKey = "Table_Comment", Initial = Value(row, "comment") }
                ], values => api.Pools.UpdateAsync(row["poolid"], values), "DcPools_Updated", titleIsKey: false)
            });
        }

        actions.Add(new TableAction
        {
            LabelKey = "DcPools_Members", IconKey = "IconList", NeedsSelection = true, IsDefault = true,
            Run = (row, owner) => Task.FromResult(AppUi.ShowView(owner,
                UiText.T("DcPools_MembersTitle", row!["poolid"]), PoolMembers.Create(api, row["poolid"], canEdit, open)))
        });
        if (permissions.CanAuditPermissions)
            actions.Add(new TableAction
            {
                LabelKey = "DcTab_Permissions", IconKey = "IconCheck", NeedsSelection = true,
                Run = (row, owner) => Task.FromResult(AppUi.ShowView(owner, UiText.T("Dc2_PoolAclTitle", row!["poolid"]),
                    DatacenterTables.AclAt(api, $"/pool/{row["poolid"]}", "Dc2_PoolAclHint", permissions.Has("Permissions.Modify"))))
            });
        actions.AddRange(ClusterBulkActions.ForPool(api, permissions));
        if (canEdit)
            actions.Add(DeleteAction(row => UiText.T("DcPools_DeleteConfirm", row["poolid"]),
                row => api.Pools.DeleteAsync(row["poolid"]), "DcPools_Deleted"));
        return actions;
    }

    private static async Task<string?> AddAsync(ProxmoxApiClient api, object? owner)
    {
        var parents = (await api.Pools.ListAsync()).Select(pool => pool["poolid"])
            .Where(id => id.Split('/').Length < MaxDepth).Select(id => (id, id));
        return await SubmitAsync(owner, "DcPools_AddTitle",
        [
            new FormField
            {
                Key = "poolid", LabelKey = "Table_Name", Required = true, Hint = UiText.T("Dc2_PoolName"),
                Check = name => PoolName().IsMatch(name) ? null : UiText.T("Dc2_PoolName")
            },
            new FormField
            {
                Key = "parent", LabelKey = "Dc2_PoolParent", Kind = FormFieldKind.Choice, Choices = [("", "Common_None"), ..parents],
                Requires = new ApiFeature(() => api.Supports(new PveApiVersion(8, 1)))
            },
            new FormField { Key = "comment", LabelKey = "Table_Comment" }
        ], values => api.Pools.CreateAsync(CreateForm(values)), "DcPools_Added");
    }

    /// <summary>서버는 부모를 따로 받지 않는다 — 이름 앞에 붙인다.</summary>
    internal static Dictionary<string, string> CreateForm(IReadOnlyDictionary<string, string> values)
    {
        var form = NonEmpty(values);
        if (form.Remove("parent", out var parent)) form["poolid"] = $"{parent}/{form["poolid"]}";
        return form;
    }

    [GeneratedRegex("^[A-Za-z][A-Za-z0-9._-]*$")]
    private static partial Regex PoolName();
}
