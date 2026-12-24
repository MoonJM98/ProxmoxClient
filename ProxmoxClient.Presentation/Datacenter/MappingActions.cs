using ProxmoxClient.Core.Api;
using ProxmoxClient.Core.Models;
using ProxmoxClient.Presentation.Guest;
using ProxmoxClient.Presentation.Guest.Tabs;
using ProxmoxClient.Presentation.Shared;
using static ProxmoxClient.Presentation.Shared.ActionHelpers;
using static ProxmoxClient.Presentation.Shared.FormHelpers;

namespace ProxmoxClient.Presentation.Datacenter;

/// <summary>
///     리소스 매핑(PCI·USB·디렉터리) — 이름 하나로 여러 노드의 같은 장치를 묶어 게스트가 어느 노드에서든 쓰게 한다.
///     노드마다 한 줄씩 "node=…,path=…" 형식으로 적고, 고칠 때는 map 을 통째로 바꾼다.
/// </summary>
internal static class MappingActions
{
    private static readonly IReadOnlyList<TableColumn> Columns =
    [
        new() { Key = "id", HeaderKey = "Table_Name", Width = 160 },
        new() { Key = "_state", HeaderKey = "Table_State", Width = 150, Format = MappingHealth.StateName, Mobile = MobileColumn.Status },
        new() { Key = "_problem", HeaderKey = "Main2_Reason", Width = 220, MaxWidth = 300, HideWhenEmpty = true, Mobile = MobileColumn.Detail },
        new() { Key = "map", HeaderKey = "DcMapping_Map", Width = 0, Format = map => string.Join(", ", Devices(map)), MobileText = CardText.Mapping },
        new() { Key = "description", HeaderKey = "Table_Description", Width = 200 }
    ];

    /// <summary>노드마다 어떤 장치인지 — "pve1 0000:01:00.0".</summary>
    public static IReadOnlyList<string> Devices(string map)
    {
        return Entries(map).Select(entry => $"{entry.Get("node")} {entry.Get("path", entry.Get("id"))}").ToList();
    }

    public static IEnumerable<PropertyString> Entries(string map) =>
        map.Split(", ", StringSplitOptions.RemoveEmptyEntries).Select(entry => PropertyString.Parse(entry));

    public static TableSpec Table(ProxmoxApiClient api, string kind, string hintKey, string? lacking)
    {
        return new TableSpec(() => MappingHealth.ListAsync(api, kind), Columns, hintKey, Actions(api, kind).Needing(lacking));
    }

    private static IReadOnlyList<TableAction> Actions(ProxmoxApiClient api, string kind)
    {
        return
        [
            new TableAction
            {
                LabelKey = "Action_Add", IconKey = "IconPlus", Run = (_, owner) => EditAsync(api, kind, null, owner)
            },
            new TableAction
            {
                LabelKey = "Action_Edit", IconKey = "IconPencil", NeedsSelection = true,
                Run = (row, owner) => EditAsync(api, kind, row!["id"], owner)
            },
            DeleteAction(row => UiText.T("DcMapping_DeleteConfirm", row["id"]),
                row => api.Mappings.DeleteAsync(kind, row["id"]), "DcMapping_Deleted")
        ];
    }

    private static async Task<string?> EditAsync(ProxmoxApiClient api, string kind, string? id, object? owner)
    {
        var config = id is null ? new Dictionary<string, string>() : await api.Mappings.GetAsync(kind, id);
        var title = id is null ? UiText.T("DcMapping_AddTitle") : UiText.T("DcMapping_EditTitle", id);
        var fields = Fields(kind, config, await MappingPicker.FieldsAsync(api, kind), isCreate: id is null);
        return await SubmitAsync(owner, title, fields, async values =>
        {
            if (kind != "pci") return await SaveAsync(values);

            var check = await PciMapCheck.RunAsync(api, values["map"], Value(config, "map"), values["mdev"] == "1");
            values = new Dictionary<string, string>(values, StringComparer.Ordinal) { ["map"] = check.Map };
            if (check.Wrong.Count + check.Unknown.Count == 0) return await SaveAsync(values);

            var isWrong = check.Wrong.Count > 0;
            var question = UiText.T(isWrong ? "Dc2_PciWrongConfirm" : "Dc2_PciUnknownConfirm",
                string.Join('\n', check.Wrong.Concat(check.Unknown)));
            if (!await AppUi.ConfirmAsync(owner, question, title, destructive: isWrong))
                throw new WriteCancelledException("PUT", "cluster/mapping");

            using var flow = AppUi.BeginWrite(title, confirmed: true);
            return await SaveAsync(values);
        }, id is null ? "DcMapping_Added" : "DcMapping_Updated", titleIsKey: false);

        Task<string> SaveAsync(IReadOnlyDictionary<string, string> values) => id is null
            ? api.Mappings.CreateAsync(kind, values)
            : api.Mappings.UpdateAsync(kind, id, values, DigestGuard.Of(config));
    }

    private static List<FormField> Fields(string kind, IReadOnlyDictionary<string, string> config, IReadOnlyList<FormField> pickers, bool isCreate)
    {
        var fields = new List<FormField>();
        if (isCreate) fields.Add(new FormField { Key = "id", LabelKey = "Table_Name", Required = true });
        fields.AddRange(pickers);
        fields.Add(new FormField
        {
            Key = "map", LabelKey = "DcMapping_Map", Kind = FormFieldKind.Multiline, CanLoadFile = false, Required = true,
            Initial = Value(config, "map"), Check = LinePicker.MissingValue,
            Hint = UiText.T(kind switch
            {
                "pci" => "DcMapping_MapHintPci",
                "usb" => "DcMapping_MapHintUsb",
                _ => "DcMapping_MapHintDir"
            })
        });
        if (kind == "pci")
            fields.AddRange(
            [
                new FormField { Key = "mdev", LabelKey = "DcMapping_Mdev", Kind = FormFieldKind.Bool,
                    Initial = Value(config, "mdev"), Hint = UiText.T("DcMapping_MdevHint") },
                new FormField { Key = "live-migration-capable", LabelKey = "DcMapping_LiveMigration", Kind = FormFieldKind.Bool,
                    Initial = Value(config, "live-migration-capable"), Advanced = true,
                    Hint = UiText.T("DcMapping_LiveMigrationHint") }
            ]);
        fields.Add(new FormField { Key = "description", LabelKey = "Table_Description", Initial = Value(config, "description") });
        return fields;
    }
}
