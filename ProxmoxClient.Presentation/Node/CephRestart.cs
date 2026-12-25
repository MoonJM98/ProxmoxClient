using ProxmoxClient.Core.Api;
using ProxmoxClient.Core.Api.Domains;
using ProxmoxClient.Core.Models;
using ProxmoxClient.Presentation.Shared;
using static ProxmoxClient.Presentation.Shared.ActionHelpers;
using static ProxmoxClient.Presentation.Shared.FormHelpers;
using Row = System.Collections.Generic.IReadOnlyDictionary<string, string>;

namespace ProxmoxClient.Presentation.Node;

/// <summary>Ceph 데몬 순차 재시작(9.2+) — 서버가 거절할 경고와 재시작할 OSD 수를 창에서 먼저 보인다.</summary>
internal static class CephRestart
{
    private const int MinutesPerOsd = 2;

    /// <summary>클러스터의 데몬을 종류별로.</summary>
    public static TableAction Cluster(ProxmoxApiClient api, string node)
    {
        return new TableAction
        {
            LabelKey = "CephRestart_Cluster", IconKey = "IconRotate",
            Requires = api.Ceph.Feature(nameof(CephApi.ClusterRestartBulkAsync)),
            Run = (_, owner) => RunAsync(api, node, owner, "CephRestart_Cluster", ["osd", "mon", "mgr", "mds"])
        };
    }

    /// <summary>이 노드의 OSD 만.</summary>
    public static TableAction NodeOsds(ProxmoxApiClient api, string node)
    {
        return new TableAction
        {
            LabelKey = "CephRestart_NodeOsd", IconKey = "IconRotate",
            Requires = api.Ceph.Feature(nameof(CephApi.NodeRestartBulkAsync)),
            Run = (_, owner) => RunAsync(api, node, owner, "CephRestart_NodeOsd", ["osd"])
        };
    }

    /// <param name="types">고를 수 있는 데몬 종류 — 하나면 이 노드의 것만 재시작한다.</param>
    private static async Task<string?> RunAsync(ProxmoxApiClient api, string node, object? owner, string titleKey, string[] types)
    {
        var everywhere = types.Length > 1;
        IReadOnlyList<CephCheck> checks = [];
        string? unread = null;
        (int All, int? Outdated)? osds;
        using (AppUi.ShowBusy(UiText.T("St_CheckingCeph")))
        {
            try
            {
                checks = CephStatus.Parse(await api.Cluster.CephStatusJsonAsync()).Checks;
            }
            catch (ProxmoxApiException ex)
            {
                unread = ex.Message; // 상태를 볼 권한이 없어도 재시작은 할 수 있다
            }

            osds = await CountOsdsAsync(api, node, everywhere);
        }

        var blocking = types.ToDictionary(type => type, type => checks.Where(check => check.Blocks.Split(',').Contains(type)).ToList());
        List<FormField> fields = [];
        if (unread is not null)
            fields.Add(new FormField { Key = "unread", LabelKey = "St_RestartUnread", Kind = FormFieldKind.Notice,
                Hint = unread });
        foreach (var (type, found) in blocking.Where(type => type.Value.Count > 0))
            fields.Add(new FormField
            {
                Key = "blocked-" + type, Kind = FormFieldKind.Notice, LabelKey = IsFatal(found) ? "St_RestartBlocked" : "St_RestartWarned",
                Hint = string.Join('\n', found.Select(check => "• " + check.Message)),
                IsBlocking = IsFatal(found),
                VisibleWhen = values => TypeOf(values) == type && !IsOn(values, "dry-run")
            });
        if (everywhere)
            fields.Add(new FormField
            {
                Key = "service-type", LabelKey = "Table_Type", Kind = FormFieldKind.Choice, Initial = "osd",
                Choices = [("osd", "OSD"), ("mon", "CephTab_Monitors"), ("mgr", "CephTab_Managers"), ("mds", "MDS")]
            });
        fields.Add(new FormField
        {
            Key = "only-outdated", LabelKey = "CephRestart_OnlyOutdated", Kind = FormFieldKind.Bool, Initial = "1",
            Hint = UiText.T("St_RestartOutdatedHint"), VisibleWhen = values => TypeOf(values) == "osd"
        });
        if (osds is var (all, outdated))
        {
            AddCount("count", outdatedOnly: false, UiText.T("St_RestartCount", all, all * MinutesPerOsd), "St_RestartCountHint");
            var (text, hint) = outdated switch
            {
                null => (UiText.T("St_RestartAtMost", all, all * MinutesPerOsd), "St_RestartAtMostHint"),
                0 => (UiText.T("St_RestartNone", all), "St_RestartNoneHint"),
                { } some => (UiText.T("St_RestartOutdated", some, all, some * MinutesPerOsd), "St_RestartCountHint")
            };
            AddCount("count-outdated", outdatedOnly: true, text, hint);
        }

        if (!everywhere)
            fields.Add(new FormField { Key = "set-noout", LabelKey = "CephRestart_SetNoout", Kind = FormFieldKind.Bool, Initial = "1",
                Hint = UiText.T("St_RestartNooutHint") });
        fields.Add(new FormField { Key = "dry-run", LabelKey = "CephRestart_DryRun", Kind = FormFieldKind.Bool,
            Hint = UiText.T("CephRestart_DryRunHint") });
        fields.Add(new FormField { Key = "force", LabelKey = "St_RestartForce", Kind = FormFieldKind.Bool,
            VisibleWhen = values => NeedsForce(values) || (unread is not null && !IsOn(values, "dry-run")) });
        fields.Add(new FormField { Key = "timeout", LabelKey = "CephRestart_Timeout", Advanced = true,
            Number = new NumberRange(30, 1800, 30), Hint = UiText.T("St_RestartTimeoutHint") });

        return await SubmitTaskAsync(api, owner, UiText.T(titleKey), fields,
            values => everywhere
                ? api.Ceph.ClusterRestartBulkAsync(NonEmpty(values))
                : api.Ceph.NodeRestartBulkAsync(node, NonEmpty(values)),
            "CephRestart_Done", values => NeedsForce(values) && !IsOn(values, "force") ? UiText.T("St_RestartNeedsForce") : null);

        string TypeOf(Row values) => everywhere ? Value(values, "service-type") : "osd";

        // 시험 실행이면 서버가 Ceph 상태를 보지 않는다
        bool NeedsForce(Row values) => blocking[TypeOf(values)] is { Count: > 0 } found && !IsFatal(found) && !IsOn(values, "dry-run");

        void AddCount(string key, bool outdatedOnly, string text, string hintKey) => fields.Add(new FormField
        {
            Key = key, LabelKey = text, Kind = FormFieldKind.Section, Hint = UiText.T(hintKey),
            VisibleWhen = values => TypeOf(values) == "osd" && IsOn(values, "only-outdated") == outdatedOnly
        });
    }

    /// <summary>강제(force)로도 넘길 수 없는 문제가 있는가.</summary>
    private static bool IsFatal(List<CephCheck> checks) => checks.Exists(check => check.Severity == "HEALTH_ERR");

    private static bool IsOn(Row values, string key) => Value(values, key) == "1";

    /// <summary>재시작할 OSD 수 — 버전을 못 읽으면 Outdated 가 null, OSD 목록도 못 읽으면 전체가 null.</summary>
    private static async Task<(int All, int? Outdated)?> CountOsdsAsync(ProxmoxApiClient api, string node, bool everywhere)
    {
        int all;
        try
        {
            all = (await api.GetCephOsdsAsync(node)).Count(osd => everywhere || CephManage.HostOf(osd, node) == node);
        }
        catch (ProxmoxApiException)
        {
            return null;
        }

        try
        {
            var versions = CephVersions.Osds(await api.Ceph.ClusterMetadataJsonAsync());
            return (all, versions.Count(osd => osd.IsOutdated != false && (everywhere || osd.Host == node))); // 서버도 모르면 재시작한다
        }
        catch (ProxmoxApiException)
        {
            return (all, null);
        }
    }
}
