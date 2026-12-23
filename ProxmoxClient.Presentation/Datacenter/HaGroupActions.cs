using ProxmoxClient.Presentation.Guest.Tabs;
using ProxmoxClient.Presentation.Shared;
using ProxmoxClient.Core.Api;
using static ProxmoxClient.Presentation.Shared.ActionHelpers;
using static ProxmoxClient.Presentation.Shared.FormHelpers;

namespace ProxmoxClient.Presentation.Datacenter;

/// <summary>
///     HA 그룹(PVE 8 방식) — 리소스를 어느 노드에서 우선 실행할지 정한다. PVE 9 에서는 HA 규칙으로 바뀌어
///     서버가 그룹 기능을 막을 수 있다(그때는 규칙 탭을 쓴다).
/// </summary>
internal static class HaGroupActions
{
    public static IReadOnlyList<TableColumn> Columns { get; } =
    [
        new() { Key = "group", HeaderKey = "Table_Name", Width = 140 },
        new() { Key = "nodes", HeaderKey = "Table_Nodes", Width = 0, Format = HaRuleActions.Nodes },
        new() { Key = "restricted", HeaderKey = "DcHaGroups_Restricted", Width = 80, Format = TableFormats.Flag },
        new() { Key = "nofailback", HeaderKey = "DcHaGroups_NoFailback", Width = 90, Format = TableFormats.Flag },
        new() { Key = "comment", HeaderKey = "Table_Comment", Width = 160 }
    ];

    public static IReadOnlyList<TableAction> Actions(ProxmoxApiClient api)
    {
        return
        [
            new TableAction
            {
                LabelKey = "Action_Add", IconKey = "IconPlus", Run = (_, owner) => EditAsync(api, null, owner)
            },
            new TableAction
            {
                LabelKey = "Action_Edit", IconKey = "IconPencil", NeedsSelection = true,
                Run = (row, owner) => EditAsync(api, row, owner)
            },
            DeleteAction(row => UiText.T("DcHaGroups_DeleteConfirm", row["group"]),
                row => api.Ha.DeleteGroupAsync(row["group"]), "DcHaGroups_Deleted")
        ];
    }

    private static Task<string?> EditAsync(ProxmoxApiClient api, IReadOnlyDictionary<string, string>? row,
        object? owner)
    {
        string Initial(string key, string fallback = "") => row is null ? fallback : Value(row, key);

        var fields = new List<FormField>();
        if (row is null) fields.Add(new FormField { Key = "group", LabelKey = "Table_Name", Required = true });
        fields.AddRange(
        [
            new FormField
            {
                Key = "nodes", LabelKey = "DcHaRules_NodesHint", Required = true, Initial = Initial("nodes")
            },
            new FormField
            {
                Key = "restricted", LabelKey = "DcHaGroups_Restricted", Kind = FormFieldKind.Bool,
                Initial = Initial("restricted", "0")
            },
            new FormField
            {
                Key = "nofailback", LabelKey = "DcHaGroups_NoFailback", Kind = FormFieldKind.Bool,
                Initial = Initial("nofailback", "0")
            },
            new FormField { Key = "comment", LabelKey = "Table_Comment", Initial = Initial("comment") }
        ]);

        var title = row is null ? UiText.T("DcHaGroups_AddTitle") : UiText.T("DcHaGroups_EditTitle", row["group"]);
        return SubmitAsync(owner, title, fields, values =>
        {
            if (row is not null)
                return api.Ha.UpdateGroupAsync(row["group"], UpdateForm(values), DigestGuard.Of(row));

            var form = NonEmpty(values);
            form["type"] = "group";
            return api.Ha.CreateGroupAsync(form);
        }, row is null ? "DcHaGroups_Added" : "DcHaGroups_Updated", titleIsKey: false);
    }
}
