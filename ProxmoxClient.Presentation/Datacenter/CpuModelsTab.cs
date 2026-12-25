using ProxmoxClient.Core.Api;
using ProxmoxClient.Core.Api.Domains;
using ProxmoxClient.Core.Models;
using ProxmoxClient.Presentation.Guest;
using ProxmoxClient.Presentation.Guest.Tabs;
using ProxmoxClient.Presentation.Shared;
using static ProxmoxClient.Presentation.Shared.ActionHelpers;
using static ProxmoxClient.Presentation.Shared.FormHelpers;

namespace ProxmoxClient.Presentation.Datacenter;

/// <summary>
///     사용자 CPU 모델(9.2+, 웹 UI 데이터센터 → Custom CPU Models) — 기준 모델에 플래그를 더하거나 빼서 이름을 붙인다.
///     VM 설정에는 "custom-이름" 으로 적힌다.
/// </summary>
internal static class CpuModelsTab
{
    private const string Prefix = "custom-";

    private static readonly IReadOnlyList<TableColumn> Columns =
    [
        new() { Key = "cputype", HeaderKey = "Table_Name", Width = 150, Format = ShortName },
        new() { Key = "reported-model", HeaderKey = "CpuModel_Base", Width = 150 },
        new() { Key = "flags", HeaderKey = "CpuModel_Flags", Width = 0 },
        new() { Key = "hidden", HeaderKey = "CpuModel_Hidden", Width = 70, Format = TableFormats.Flag },
        new() { Key = "phys-bits", HeaderKey = "CpuModel_PhysBits", Width = 90 }
    ];

    public static TableSpec Create(ProxmoxApiClient api, PermissionsInfo permissions)
    {
        IReadOnlyList<TableAction> actions =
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
            DeleteAction(row => UiText.T("CpuModel_DeleteConfirm", ShortName(row["cputype"])),
                row => api.Cluster.DeleteCpuModelAsync(row["cputype"]), "CpuModel_Deleted")
        ];
        return new TableSpec(() => api.Cluster.CpuModelsAsync(), Columns, "CpuModel_Hint",
            [..actions.Needing(permissions.Missing("Mapping.Modify")), CpuFlags(api)]);
    }

    /// <summary>서버는 VM 설정에 적히는 이름(custom-이름)으로 준다.</summary>
    private static string ShortName(string cpuType)
    {
        return cpuType.StartsWith(Prefix, StringComparison.Ordinal) ? cpuType[Prefix.Length..] : cpuType;
    }

    private static readonly IReadOnlyList<TableColumn> FlagColumns =
    [
        new() { Key = "name", HeaderKey = "Table_Name", Width = 160 },
        new() { Key = "description", HeaderKey = "Table_Description", Width = 0 },
        new() { Key = "supported-on", HeaderKey = "CpuFlag_SupportedOn", Width = 160 }
    ];

    /// <summary>켜고 끌 수 있는 CPU 플래그(플래그 칸에 +이름·-이름 으로 적는다).</summary>
    private static TableAction CpuFlags(ProxmoxApiClient api)
    {
        return new TableAction
        {
            LabelKey = "CpuFlag_Show", IconKey = "IconList",
            Requires = api.Nodes.Feature(nameof(NodesApi.CpuFlagsAsync)),
            // localhost = 연결된 노드(웹 UI 와 같다) — 버전·CPU 가 다른 노드를 고르지 않게
            Run = (_, owner) => Task.FromResult(AppUi.ShowView(owner, UiText.T("CpuFlag_Show"),
                new TableSpec(() => api.Nodes.CpuFlagsAsync("localhost"), FlagColumns, "CpuModel_FlagsHint")))
        };
    }

    /// <summary>기준으로 쓸 수 있는 모델 — 사용자 모델과 추상 모델(x86-64-v2 등)은 서버가 받지 않는다.</summary>
    private static async Task<IReadOnlyList<(string, string)>> BaseModelsAsync(ProxmoxApiClient api)
    {
        return (await api.Guests.CpuModelsAsync("localhost"))
            .Where(m => Value(m, "custom") is not "1" && !m["name"].StartsWith("x86-64-v", StringComparison.Ordinal))
            .Select(m => (m["name"], Value(m, "vendor")))
            .OrderBy(m => m.Item1, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private static async Task<string?> EditAsync(ProxmoxApiClient api, IReadOnlyDictionary<string, string>? row,
        object? owner)
    {
        string V(string key) => row is null ? string.Empty : Value(row, key);
        var fields = new List<FormField>();
        if (row is null)
            fields.Add(new FormField { Key = "cputype", LabelKey = "Table_Name", Required = true, Trim = true,
                Hint = UiText.T("CpuModel_NameHint") });
        fields.AddRange(
        [
            new FormField { Key = "reported-model", LabelKey = "CpuModel_Base", Initial = V("reported-model"),
                Required = true, Trim = true, Hint = UiText.T("CpuModel_BaseHint"), Suggest = _ => BaseModelsAsync(api) },
            new FormField { Key = "flags", LabelKey = "CpuModel_Flags", Initial = V("flags"), Trim = true,
                Hint = UiText.T("CpuModel_FlagsHint") },
            new FormField { Key = "hidden", LabelKey = "CpuModel_Hidden", Kind = FormFieldKind.Bool,
                Initial = V("hidden") is "1" ? "1" : "0" },
            new FormField { Key = "phys-bits", LabelKey = "CpuModel_PhysBits", Initial = V("phys-bits"), Trim = true,
                Advanced = true, Hint = UiText.T("CpuModel_PhysBitsHint") },
            new FormField { Key = "guest-phys-bits", LabelKey = "CpuModel_GuestPhysBits",
                Initial = V("guest-phys-bits"), Trim = true, Advanced = true, Number = new NumberRange(32, 64) },
            new FormField { Key = "hv-vendor-id", LabelKey = "CpuModel_HvVendor", Initial = V("hv-vendor-id"),
                Trim = true, Advanced = true },
            new FormField { Key = "level", LabelKey = "CpuModel_Level", Initial = V("level"), Trim = true,
                Advanced = true, Number = new NumberRange(0, uint.MaxValue) }
        ]);

        return await SubmitAsync(owner, row is null ? UiText.T("CpuModel_AddTitle") : UiText.T("CpuModel_EditTitle",
                ShortName(row["cputype"])), fields, values => row is null
                ? api.Cluster.CreateCpuModelAsync(NonEmpty(values))
                : api.Cluster.UpdateCpuModelAsync(row["cputype"], UpdateForm(values), DigestGuard.Of(row)),
            row is null ? "CpuModel_Added" : "CpuModel_Updated", titleIsKey: false);
    }
}
