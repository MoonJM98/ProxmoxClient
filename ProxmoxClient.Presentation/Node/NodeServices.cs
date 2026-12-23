using ProxmoxClient.Core.Api;
using ProxmoxClient.Presentation.Shared;
using static ProxmoxClient.Presentation.Shared.ActionHelpers;
using static ProxmoxClient.Presentation.Shared.FormHelpers;
using Row = System.Collections.Generic.IReadOnlyDictionary<string, string>;

namespace ProxmoxClient.Presentation.Node;

/// <summary>
///     노드 시스템 서비스(웹 UI 시스템 → 서비스) — 상태 보기, 로그, 시작·중지·재시작·다시 읽기.
/// </summary>
internal static class NodeServices
{
    /// <summary>서버가 중지를 거절하는 서비스 — 멈추면 서버를 관리할 길이 없어진다.</summary>
    private static readonly string[] AlwaysOn = ["pveproxy", "pvedaemon", "pve-cluster"];

    private static readonly IReadOnlyList<TableColumn> Columns =
    [
        new() { Key = "name", HeaderKey = "Table_Name", Width = 150 },
        new() { Key = "active-state", HeaderKey = "Table_State", Width = 90 },
        new() { Key = "unit-state", HeaderKey = "NodeServices_UnitState", Width = 90, Format = Startup, Mobile = MobileColumn.Summary },
        new() { Key = "desc", HeaderKey = "Table_Description", Width = 0, Mobile = MobileColumn.Summary }
    ];

    /// <param name="openLog">서비스 이름을 받아 그 로그를 연다. 볼 권한이 없으면 null.</param>
    public static TableSpec Create(ProxmoxApiClient api, string node, bool canEdit, Action<string>? openLog = null)
    {
        var actions = new List<TableAction>();
        if (openLog is not null)
            actions.Add(new TableAction
            {
                LabelKey = "Nh_ServiceLog", IconKey = "IconFile", NeedsSelection = true, IsDefault = true,
                Run = (row, _) =>
                {
                    openLog(Name(row!));
                    return Task.FromResult<string?>(null);
                }
            });
        if (canEdit)
            actions.AddRange([
                Command(api, node, "start", "NodeServices_Start", "IconPlay", row => !IsOn(row) && IsInstalled(row), "Nh_ServiceNoStart"),
                Command(api, node, "restart", "NodeServices_Restart", "IconRotate", IsOn, "Nh_ServiceOff"),
                Command(api, node, "reload", "NodeServices_Reload", "IconRefresh", IsOn, "Nh_ServiceOff"),
                Command(api, node, "stop", "NodeServices_Stop", "IconSquare", row => IsOn(row) && !AlwaysOn.Contains(Name(row)), "Nh_ServiceNoStop")
            ]);
        return new TableSpec(() => api.Nodes.ServicesAsync(node), Columns, "NodeServices_Hint", actions)
        {
            IsLive = true, Hidden = ("Nh_ShowMissingServices", row => Value(row, "unit-state") == "not-found")
        };
    }

    private static TableAction Command(ProxmoxApiClient api, string node, string verb, string labelKey,
        string iconKey, Func<Row, bool> appliesTo, string blockedKey)
    {
        return new TableAction
        {
            LabelKey = labelKey, IconKey = iconKey, NeedsSelection = true, AppliesTo = appliesTo, BlockedKey = blockedKey,
            Confirm = row => verb == "reload"
                ? UiText.T("Nh_ServiceReloadConfirm", Name(row!), node)
                : UiText.T("NodeServices_Confirm", UiText.T(labelKey), Name(row!), node),
            Run = async (row, _) => await RunTaskAsync(api,
                api.Nodes.ServiceCommandAsync(node, Name(row!), verb), "NodeServices_Done")
        };
    }

    private static bool IsOn(Row service)
    {
        return Value(service, "active-state") is { Length: > 0 } active ? active == "active" : Value(service, "state") == "running";
    }

    /// <summary>시작할 수 있는 서비스인지 — 설치되지 않았거나 쓰지 않게 막아 둔 것은 서버가 켜지 못한다.</summary>
    private static bool IsInstalled(Row service) => Value(service, "unit-state") is not ("masked" or "unknown" or "not-found");

    /// <summary>노드가 켜질 때 어떻게 시작하는지(systemd 의 유닛 파일 상태). 모르는 말은 그대로 보인다.</summary>
    private static string Startup(string unitState)
    {
        return unitState switch
        {
            "enabled" or "enabled-runtime" => UiText.T("Nh_UnitEnabled"),
            "disabled" => UiText.T("Nh_UnitDisabled"),
            "static" => UiText.T("Nh_UnitStatic"),
            "masked" or "masked-runtime" => UiText.T("Nh_UnitMasked"),
            "not-found" => UiText.T("Nh_UnitMissing"),
            "unknown" => UiText.T("Nh_UnitUnknown"),
            _ => unitState
        };
    }

    /// <summary>서비스 이름 — 목록의 service(없으면 name) 값을 그대로 요청 경로에 쓴다.</summary>
    private static string Name(Row row)
    {
        return Value(row, "service") is { Length: > 0 } service ? service : row["name"];
    }
}
