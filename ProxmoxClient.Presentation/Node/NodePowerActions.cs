using ProxmoxClient.Core.Api;
using ProxmoxClient.Core.Api.Domains;
using ProxmoxClient.Core.Api.Versioning;
using ProxmoxClient.Core.Models;
using ProxmoxClient.Presentation.Shared;
using static ProxmoxClient.Presentation.Shared.ActionHelpers;
using static ProxmoxClient.Presentation.Shared.FormHelpers;

namespace ProxmoxClient.Presentation.Node;

/// <summary>
///     노드 요약 화면의 전원·일괄 작업 — 노드 재부팅/종료와 게스트 일괄 시작/정지/이전.
///     일괄 작업은 서버가 한 작업으로 묶어 처리하므로 시작만 확인하고, 진행은 작업 탭에서 본다.
/// </summary>
internal static class NodePowerActions
{
    /// <summary>게스트 일괄 시작·정지·일시 정지·이전은 웹 UI 처럼 '일괄 작업 ▾' 하나에 모은다.</summary>
    private const string BulkMenu = "NodePower_BulkMenu";

    public static IReadOnlyList<TableAction> Create(ProxmoxApiClient api, string node, PermissionsInfo permissions)
    {
        var actions = new List<TableAction>();

        if (permissions.CanPowerMgmt)
        {
            actions.Add(new TableAction
            {
                LabelKey = "NodePower_StartAll", IconKey = "IconPlay", MenuKey = BulkMenu,
                Run = (_, owner) => BulkAsync(api, node, owner, "NodePower_StartAll", g => g.Status == "stopped",
                [
                    new FormField
                    {
                        Key = "force", LabelKey = "NodePower_IgnoreOnboot", Kind = FormFieldKind.Bool, Initial = "1"
                    },
                    BulkFields.Workers
                ], form => api.Nodes.StartAllAsync(node, form), api.Nodes.Feature(nameof(NodesApi.StartAllAsync)))
            });
            actions.Add(new TableAction
            {
                LabelKey = "NodePower_StopAll", IconKey = "IconSquare", MenuKey = BulkMenu, IsDanger = true,
                Run = (_, owner) => BulkAsync(api, node, owner, "NodePower_StopAll", g => g.IsPoweredOn,
                [
                    new FormField { Key = "timeout", LabelKey = "NodePower_Timeout", Initial = "180",
                        Number = BulkFields.ShutdownTimeout },
                    new FormField
                    {
                        Key = "force-stop", LabelKey = "NodePower_ForceStop", Kind = FormFieldKind.Bool, Initial = "1"
                    },
                    BulkFields.Workers
                ], form => api.Nodes.StopAllAsync(node, form), api.Nodes.Feature(nameof(NodesApi.StopAllAsync)))
            });
            var suspendAll = api.Nodes.Feature(nameof(NodesApi.SuspendAllAsync));
            actions.Add(new TableAction
            {
                LabelKey = "NodePower_SuspendAll", IconKey = "IconPause", MenuKey = BulkMenu, Requires = suspendAll,
                Run = (_, owner) => BulkAsync(api, node, owner, "NodePower_SuspendAll",
                    g => g.IsRunning && g.Kind == ResourceKind.Qemu, [BulkFields.Workers],
                    form => api.Nodes.SuspendAllAsync(node, form), suspendAll)
            });
        }

        if (permissions.CanMigrate)
            actions.Add(new TableAction
            {
                LabelKey = "NodePower_MigrateAll", IconKey = "IconSwitch", MenuKey = BulkMenu,
                Run = async (_, owner) =>
                {
                    var targets = PlaceChoices.OnlineNodes(await api.GetNodesAsync(), except: node);
                    return await BulkAsync(api, node, owner, "NodePower_MigrateAll", _ => true,
                    [
                        new FormField
                        {
                            Key = "target", LabelKey = "Table_Target", Kind = FormFieldKind.Choice, Choices = targets,
                            Required = true
                        },
                        // 이 값이 비면 서버는 데이터센터 옵션에 정한 값을 찾고, 그것도 없으면 거절한다
                        new FormField { Key = "max-workers", LabelKey = "NodePower_MaxWorkers", Initial = "1", Required = true,
                            Number = new NumberRange(1, 64) },
                        BulkFields.LocalDisks
                    ], form => api.Nodes.MigrateAllAsync(node, form));
                }
            });

        if (permissions.CanSysPowerMgmt)
        {
            actions.Add(NodeCommand(api, node, "reboot", "NodePower_Reboot", "IconRotate"));
            actions.Add(NodeCommand(api, node, "shutdown", "NodePower_Shutdown", "IconPower"));
        }

        return actions;
    }

    /// <summary>노드 재부팅/종료 — 노드 이름을 직접 입력해야 실행된다(이 노드의 게스트가 모두 멈춘다).</summary>
    private static TableAction NodeCommand(ProxmoxApiClient api, string node, string command,
        string labelKey, string iconKey)
    {
        return new TableAction
        {
            LabelKey = labelKey, IconKey = iconKey, IsDanger = true,
            Run = (_, owner) => SubmitAsync(owner, UiText.T("NodePower_CommandTitle", UiText.T(labelKey), node),
                [TypeToConfirmField(labelKey, node)],
                _ => api.Nodes.PowerAsync(node, command),
                "NodePower_CommandSent", titleIsKey: false, validate: TypedMatches(node))
        };
    }

    /// <summary>이 노드의 게스트 중 조건에 맞는 것을 골라(기본 전부 선택) 일괄 작업을 시작한다.</summary>
    /// <param name="target">보낼 요청 — 서버가 모르는 칸(예: 7.4 전의 timeout)은 창에 두지 않는다.</param>
    private static async Task<string?> BulkAsync(ProxmoxApiClient api, string node, object? owner, string titleKey,
        Func<PveResource, bool> eligible, IReadOnlyList<FormField> extra,
        Func<IReadOnlyDictionary<string, string>, Task<string>> start, ApiFeature? target = null)
    {
        var guests = (await api.GetClusterResourcesAsync())
            .Where(r => r.Kind is ResourceKind.Qemu or ResourceKind.Lxc && r.Node == node && !r.IsTemplate)
            .Where(eligible)
            .OrderBy(r => r.VmId)
            .ToList();
        var choices = guests.Select(g => (g.VmId.ToString(), $"{g.VmId}  {g.Name}")).ToList();

        return await SubmitAsync(owner, titleKey,
        [
            new FormField
            {
                Key = "vms", LabelKey = "NodePower_Guests", Kind = FormFieldKind.MultiChoice, Choices = choices,
                Guests = guests, Initial = string.Join(",", choices.Select(c => c.Item1)), Required = true
            },
            ..titleKey == "NodePower_MigrateAll" ? [BulkFields.CtRestart(guests)] : Array.Empty<FormField>(),
            ..extra
        ], values => start(NonEmpty(values)), "NodePower_BulkStarted", target: target);
    }
}
