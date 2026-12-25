using ProxmoxClient.Core.Api;
using ProxmoxClient.Core.Api.Domains;
using ProxmoxClient.Core.Api.Versioning;
using ProxmoxClient.Core.Models;
using ProxmoxClient.Presentation.Guest;
using ProxmoxClient.Presentation.Shared;
using static ProxmoxClient.Presentation.Shared.ActionHelpers;
using static ProxmoxClient.Presentation.Shared.FormHelpers;

namespace ProxmoxClient.Presentation.Datacenter;

/// <summary>
///     클러스터 전체 게스트 일괄 작업(9.0+, 웹 UI 데이터센터의 Bulk Actions) — 노드와 상관없이 고른 게스트를
///     한 번에 시작·종료·일시 중지·이전한다. 서버가 한 작업으로 묶어 처리하므로 진행은 작업 탭에서 본다.
/// </summary>
internal static class ClusterBulkActions
{
    private const string BulkMenu = "NodePower_BulkMenu";

    public static IReadOnlyList<TableAction> Create(ProxmoxApiClient api, PermissionsInfo permissions)
    {
        return Create(api, permissions, ofPool: false);
    }

    /// <summary>표에서 고른 풀의 게스트만 — 모두 고른 채로 연다.</summary>
    public static IEnumerable<TableAction> ForPool(ProxmoxApiClient api, PermissionsInfo permissions)
    {
        return Create(api, permissions, ofPool: true).Select(action => action with { NeedsSelection = true, MenuKey = BulkMenu });
    }

    private static IReadOnlyList<TableAction> Create(ProxmoxApiClient api, PermissionsInfo permissions, bool ofPool)
    {
        var feature = api.Cluster.Feature(nameof(ClusterApi.BulkGuestAsync));
        TableAction[] power =
        [
            Bulk(api, feature, ofPool, "start", "DcBulk_Start", "IconPlay", g => g.Status == "stopped",
            [
                new FormField { Key = "timeout", LabelKey = "Dc2_StartTimeout", Number = new NumberRange(0),
                    Hint = UiText.T("Dc2_StartTimeoutHint") }
            ]),
            Bulk(api, feature, ofPool, "shutdown", "DcBulk_Shutdown", "IconPower", g => g.IsPoweredOn,
            [
                new FormField { Key = "timeout", LabelKey = "NodePower_Timeout", Initial = "180",
                    Number = BulkFields.ShutdownTimeout },
                new FormField
                {
                    Key = "force-stop", LabelKey = "NodePower_ForceStop", Kind = FormFieldKind.Bool, Initial = "1"
                }
            ]),
            Bulk(api, feature, ofPool, "suspend", "DcBulk_Suspend", "IconPause",
                g => g.IsRunning && g.Kind == ResourceKind.Qemu,
            [
                new FormField { Key = "to-disk", LabelKey = "DcBulk_ToDisk", Kind = FormFieldKind.Bool }
            ])
        ];
        return
        [
            ..power.Needing(permissions.Missing("VM.PowerMgmt")),
            Migrate(api, feature, ofPool) with { Lacks = _ => permissions.Missing("VM.Migrate") }
        ];
    }

    /// <summary>일괄 이전 — 목적지 노드에 이미 있는 게스트는 서버가 건너뛴다.</summary>
    private static TableAction Migrate(ProxmoxApiClient api, ApiFeature feature, bool ofPool)
    {
        return new TableAction
        {
            LabelKey = "DcBulk_Migrate", IconKey = "IconSwitch", Requires = feature,
            Run = async (row, owner) =>
            {
                var targets = PlaceChoices.OnlineNodes(await api.GetNodesAsync());
                return await RunAsync(api, owner, ofPool ? row!["poolid"] : null, "migrate", "DcBulk_Migrate", _ => true,
                [
                    new FormField
                    {
                        Key = "target", LabelKey = "Table_Target", Kind = FormFieldKind.Choice,
                        Choices = targets, Required = true, Hint = UiText.T("DcBulk_MigrateHint")
                    },
                    new FormField { Key = "online", LabelKey = "GuestLife_Online", Kind = FormFieldKind.Bool,
                        Initial = "1", Hint = UiText.T("Dc2_OnlineHint") },
                    BulkFields.LocalDisks
                ]);
            }
        };
    }

    private static TableAction Bulk(ProxmoxApiClient api, ApiFeature feature, bool ofPool, string action,
        string labelKey, string iconKey, Func<PveResource, bool> eligible, IReadOnlyList<FormField> extra)
    {
        return new TableAction
        {
            LabelKey = labelKey, IconKey = iconKey, Requires = feature,
            Run = (row, owner) => RunAsync(api, owner, ofPool ? row!["poolid"] : null, action, labelKey, eligible, extra)
        };
    }

    /// <summary>조건에 맞는 게스트(템플릿 제외) 가운데 고르게 하고 일괄 작업을 시작한다.</summary>
    private static async Task<string?> RunAsync(ProxmoxApiClient api, object? owner, string? pool, string action,
        string labelKey, Func<PveResource, bool> eligible, IReadOnlyList<FormField> extra)
    {
        var guests = (await api.GetClusterResourcesAsync())
            .Where(r => r.Kind is ResourceKind.Qemu or ResourceKind.Lxc && !r.IsTemplate)
            .Where(r => pool is null || r.Pool == pool)
            .Where(eligible)
            .OrderBy(r => r.VmId)
            .ToList();
        if (guests.Count == 0) return UiText.T("DcBulk_NoGuests");

        var choices = guests.Select(g => (g.VmId.ToString(), $"{g.VmId}  {g.Name} - {g.Node}")).ToList();
        return await SubmitTaskAsync(api, owner, pool is null ? UiText.T(labelKey) : $"{UiText.T(labelKey)} - {pool}",
        [
            new FormField
            {
                Key = "vms", LabelKey = "NodePower_Guests", Kind = FormFieldKind.MultiChoice, Choices = choices,
                Guests = guests, Required = true,
                // 클러스터 전체면 미리 고르지 않는다 — 한 번의 확인으로 모든 게스트가 멈추거나 옮겨지지 않게
                Initial = pool is null ? "" : string.Join(",", guests.Select(g => g.VmId))
            },
            ..action == "migrate" ? [BulkFields.CtRestart(guests)] : Array.Empty<FormField>(),
            ..extra,
            BulkFields.Workers
        ], values => api.Cluster.BulkGuestAsync(action, NonEmpty(values)), "DcBulk_Started");
    }
}
