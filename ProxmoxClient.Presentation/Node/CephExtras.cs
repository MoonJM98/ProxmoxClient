using ProxmoxClient.Core.Api;
using ProxmoxClient.Presentation.Shared;
using static ProxmoxClient.Presentation.Shared.ActionHelpers;
using static ProxmoxClient.Presentation.Shared.FormHelpers;

namespace ProxmoxClient.Presentation.Node;

/// <summary>Ceph 데몬 시작·중지·재시작과 클러스터 플래그(noout 등).</summary>
internal static class CephExtras
{
    private static readonly IReadOnlyList<TableColumn> FlagColumns =
    [
        new() { Key = "name", HeaderKey = "Table_Name", Width = 130 },
        new() { Key = "value", HeaderKey = "CephFlags_Set", Width = 70, Format = TableFormats.Flag, Mobile = MobileColumn.Status },
        new() { Key = "description", HeaderKey = "Table_Description", Width = 0 }
    ];

    /// <summary>
    ///     Ceph 데몬 시작·중지·재시작 — 고른 행의 데몬(mon.이름·mgr.이름·osd.번호)을 그 데몬이 있는 노드에 요청한다.
    ///     중지는 안전한지 먼저 알아보고 한 번만 묻는다.
    /// </summary>
    /// <param name="isUp">돌고 있는가 — 주면 상태에 맞는 단추만 켠다.</param>
    public static IReadOnlyList<TableAction> DaemonControls(ProxmoxApiClient api, string node,
        Func<IReadOnlyDictionary<string, string>, string> serviceOf, Func<IReadOnlyDictionary<string, string>, bool>? isUp = null)
    {
        string Question(IReadOnlyDictionary<string, string> row, string labelKey) =>
            UiText.T("CephDaemon_Confirm", UiText.T(labelKey), serviceOf(row));

        TableAction Control(string verb, string labelKey, string iconKey) => new()
        {
            LabelKey = labelKey, IconKey = iconKey, NeedsSelection = true,
            AppliesTo = isUp is null ? null : row => isUp(row) == (verb != "start"),
            Confirm = verb == "restart" ? row => Question(row!, labelKey) : null,
            Run = async (row, owner) =>
            {
                var host = CephManage.HostOf(row!, node);
                var service = serviceOf(row!);
                if (verb == "stop" && !await ConfirmSafeAsync(api, host, service, "stop", owner, Question(row!, labelKey)))
                    return null;

                using var flow = AppUi.BeginWrite(UiText.T(labelKey), confirmed: verb != "start");
                return await RunTaskAsync(api, api.Ceph.ServiceCommandAsync(host, verb, service), "CephDaemon_Done");
            }
        };

        return
        [
            Control("start", "NodeServices_Start", "IconPlay"),
            Control("stop", "NodeServices_Stop", "IconSquare"),
            Control("restart", "NodeServices_Restart", "IconRotate")
        ];
    }

    /// <summary>
    ///     멈추거나(stop) 없애도(destroy) 되는지 Ceph 에 먼저 묻는다(7.2+). 안전하지 않거나 확인하지 못하면 까닭을 보이고
    ///     위험 확인을 받는다. 서버가 확인해 주지 않는 데몬(mgr 등)과 옛 서버는 안전한 것과 같다.
    /// </summary>
    /// <param name="service">"osd.3"·"mon.pve1".</param>
    /// <param name="question">안전할 때 물을 말 — 없으면 묻지 않고 진행한다(이름을 적는 창이 뒤따른다).</param>
    internal static async Task<bool> ConfirmSafeAsync(ProxmoxApiClient api, string host, string service,
        string action, object? owner, string? question = null)
    {
        var stop = action == "stop";
        var title = stop ? "St_CephUnsafeStop" : "St_CephUnsafeDelete";
        string? reason;
        using (AppUi.ShowBusy(UiText.T("St_CheckingCeph")))
            try
            {
                reason = await UnsafeReasonAsync(api, host, service, action);
            }
            catch (ProxmoxApiException ex)
            {
                (title, reason) = ("St_CephUnchecked", ex.Message);
            }

        if (reason is not null)
            return await AppUi.ConfirmAsync(owner, $"{UiText.T("St_CephRisk", service)}\n\n{reason}".TrimEnd(),
                UiText.T(title), destructive: true, UiText.T(stop ? "St_StopAnyway" : "St_DeleteAnyway"));

        return question is null || await AppUi.ConfirmAsync(owner, question, UiText.T("TableTab_ConfirmTitle"),
            confirmText: UiText.T("NodeServices_Stop"));
    }

    /// <summary>안전하면 null, 아니면 Ceph 이 알려 준 까닭(없을 수도 있다).</summary>
    private static async Task<string?> UnsafeReasonAsync(ProxmoxApiClient api, string host, string service, string action)
    {
        var parts = service.Split('.', 2);
        if (parts is not (["osd" or "mon", _] or ["mds", _]) || (parts[0], action) is ("mds", "destroy")
            || !api.Ceph.Feature(nameof(Core.Api.Domains.CephApi.CmdSafetyAsync)).IsAvailable)
            return null;

        var check = await api.Ceph.CmdSafetyAsync(host, parts[0], parts[1], action);
        return Value(check, "safe") is "1" or "true" ? null : Value(check, "status");
    }

    internal static readonly IReadOnlyList<TableColumn> ConfigDbColumns =
    [
        new() { Key = "section", HeaderKey = "CephCfg_Section", Width = 90, Mobile = MobileColumn.Summary },
        new() { Key = "name", HeaderKey = "Table_Name", Width = 220, Mobile = MobileColumn.Title },
        new() { Key = "value", HeaderKey = "NodeSubscription_Value", Width = 200, Mobile = MobileColumn.Summary },
        new() { Key = "level", HeaderKey = "CephCfg_Level", Width = 90 },
        new() { Key = "can_update_at_runtime", HeaderKey = "CephCfg_Runtime", Width = 0, Format = TableFormats.Flag }
    ];

    /// <summary>클러스터 전체 플래그 — 편집 권한이면 플래그 변경과 클러스터 순차 재시작·릴리스 보기(9.2+)도 둔다.</summary>
    public static TableSpec Flags(ProxmoxApiClient api, string node, bool canEdit)
    {
        return new TableSpec(async () => (await CephTabs.Guard(() => api.Ceph.FlagsAsync()))
                .Select(flag => new Dictionary<string, string>(flag) { ["description"] = FlagText(flag) }).ToList(), FlagColumns, "CephFlags_Hint",
            canEdit
                ?
                [
                    new TableAction
                    {
                        LabelKey = "CephFlags_Change", IconKey = "IconPencil",
                        Run = (_, owner) => ChangeFlagsAsync(api, owner)
                    },
                    ..CephMaintenance.ClusterActions(api, node)
                ]
                : null);
    }

    private static async Task<string?> ChangeFlagsAsync(ProxmoxApiClient api, object? owner)
    {
        var flags = (await api.Ceph.FlagsAsync()).Select(flag => new FormField
        {
            Key = Value(flag, "name"), LabelKey = Value(flag, "name"), Kind = FormFieldKind.Bool, Hint = FlagText(flag),
            Initial = Value(flag, "value") is "1" or "true" ? "1" : "0"
        }).ToList();
        return await SubmitTaskAsync(api, owner, UiText.T("CephFlags_Title"), flags, values =>
        {
            // 창을 연 뒤 다른 관리자가 바꾼 플래그를 되돌리지 않도록 이 창에서 바꾼 것만 보낸다
            var changed = flags.Where(flag => values[flag.Key] != flag.Initial).ToDictionary(flag => flag.Key, flag => values[flag.Key]);
            return changed.Count == 0 ? Task.FromResult(string.Empty) : api.Ceph.SetFlagsAsync(changed);
        }, "CephFlags_Changed");
    }

    /// <summary>플래그가 하는 일 — 앱이 모르는 새 플래그는 서버가 준 설명.</summary>
    private static string FlagText(IReadOnlyDictionary<string, string> flag)
    {
        var key = "St_CephFlag_" + Value(flag, "name");
        return UiText.T(key) is var text && text != key ? text : Value(flag, "description");
    }
}
