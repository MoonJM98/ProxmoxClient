using System.Text.RegularExpressions;
using ProxmoxClient.Core.Api;
using ProxmoxClient.Presentation.Shared;
using static ProxmoxClient.Presentation.Shared.ActionHelpers;

namespace ProxmoxClient.Presentation.Node;

/// <summary>CephFS 를 돌리는 메타데이터 서버(MDS) — CephFS 하나에 하나씩 일하고, 나머지는 대기하다가 이어받는다.</summary>
internal static partial class CephMds
{
    private static readonly IReadOnlyList<TableColumn> Columns =
    [
        new() { Key = "name", HeaderKey = "Table_Name", Width = 140 },
        new() { Key = "host", HeaderKey = "Table_Node", Width = 120 },
        new() { Key = "state", HeaderKey = "Table_State", Width = 110, Format = StateName },
        new() { Key = "fs_name", HeaderKey = "CephTab_CephFs", Width = 140, MobileText = CardText.Named("fs_name", "CephTab_CephFs") },
        new() { Key = "addr", HeaderKey = "Table_Address", Width = 0 },
        new() { Key = "ceph_version_short", HeaderKey = "CephTab_Version", Width = 100 }
    ];

    public static TableSpec Table(ProxmoxApiClient api, string node, bool canEdit)
    {
        return new TableSpec(() => CephTabs.Guard(() => api.Ceph.ListServicesAsync(node, "mds")), Columns, "Nd_MdsHint",
            [Create(api, node).NeedingModify(canEdit), ..CephManage.ServiceControls(api, node, "mds").NeedingModify(canEdit)]) { IsLive = true };
    }

    /// <summary>대기 중인 것이 없으면 서버가 CephFS 를 만들지 못한다. 목록을 못 읽으면 막지 않는다.</summary>
    public static async Task<bool> HasNoStandbyAsync(ProxmoxApiClient api, string node)
    {
        try
        {
            return (await api.Ceph.ListServicesAsync(node, "mds")).All(mds => mds["state"] != "up:standby");
        }
        catch (ProxmoxApiException)
        {
            return false;
        }
    }

    /// <summary>노드와 이름을 골라 만든다 — 이름이 다르면 한 노드에 여럿 둘 수 있다.</summary>
    public static TableAction Create(ProxmoxApiClient api, string node)
    {
        return new TableAction
        {
            LabelKey = "CephTab_CreateMds", IconKey = "IconPlus",
            Run = async (_, owner) =>
            {
                var used = (await api.Ceph.ListServicesAsync(node, "mds")).Select(mds => mds["name"]).ToHashSet();
                var suggested = FreeName(node, used);
                return await SubmitTaskAsync(api, owner, UiText.T("CephTab_CreateMds"),
                [
                    new FormField
                    {
                        Key = "host", LabelKey = "Table_Node", Kind = FormFieldKind.Choice, Initial = node, Required = true,
                        Choices = PlaceChoices.OnlineNodes(await api.GetNodesAsync()),
                        FillOthers = values => values["name"] == suggested // 직접 적은 이름은 그대로 둔다
                            ? new Dictionary<string, string> { ["name"] = suggested = FreeName(values["host"], used) }
                            : new Dictionary<string, string>()
                    },
                    new FormField
                    {
                        Key = "name", LabelKey = "Table_Name", Initial = suggested, Required = true, Hint = UiText.T("Nd_MdsNameHint"),
                        Check = name => used.Contains(name) ? UiText.T("Nd_MdsNameUsed") : NamePattern().IsMatch(name) ? null : UiText.T("Nd_MdsNameBad")
                    }
                ], values => api.Ceph.CreateServiceAsync(values["host"], "mds", values["name"]), "CephTab_ServiceCreated");
            }
        };
    }

    /// <summary>노드 이름, 이미 있으면 뒤에 번호를 붙인다.</summary>
    internal static string FreeName(string host, IReadOnlySet<string> used)
    {
        return Enumerable.Range(1, used.Count + 1).Select(n => n == 1 ? host : $"{host}-{n}").First(name => !used.Contains(name));
    }

    /// <summary>"up:active" 등 — 모르는 말(이어받는 중의 여러 단계)은 그대로 보인다.</summary>
    private static string StateName(string state)
    {
        return state switch
        {
            "up:active" => UiText.T("Tables_State_active"),
            "up:standby" => UiText.T("Tables_State_standby"),
            "up:standby-replay" => UiText.T("Nd_MdsStandbyReplay"),
            "stopped" => UiText.T("Status_Stopped"),
            "unknown" => UiText.T("Status_Unknown"),
            _ => state
        };
    }

    [GeneratedRegex("^[a-zA-Z]([-a-zA-Z0-9]*[a-zA-Z0-9])?$")]
    private static partial Regex NamePattern();
}
