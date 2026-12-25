using ProxmoxClient.UI.Localization;
using ProxmoxClient.UI.Views.Guest.Tabs;
using ProxmoxClient.UI.Views.Shared;
using ProxmoxClient.Core.Api;
using ProxmoxClient.Core.Api.Domains;
using ProxmoxClient.Core.Models;
using static ProxmoxClient.Presentation.Shared.ActionHelpers;
using static ProxmoxClient.Presentation.Shared.FormHelpers;
using Avalonia.Controls;

namespace ProxmoxClient.UI.Views.Datacenter;

/// <summary>데이터센터 방화벽 — 웹 UI 처럼 규칙·보안 그룹·별칭·IP 집합·옵션 하위 탭.</summary>
internal static class FirewallTabs
{
    private static readonly IReadOnlyList<TableColumn> GroupColumns =
    [
        new() { Key = "group", HeaderKey = "Table_Name", Width = 200 },
        new() { Key = "comment", HeaderKey = "Table_Comment", Width = 0 }
    ];

    private static readonly IReadOnlyList<TableColumn> AliasColumns =
    [
        new() { Key = "name", HeaderKey = "Table_Name", Width = 180 },
        new() { Key = "cidr", HeaderKey = "DcFirewall_Cidr", Width = 200 },
        new() { Key = "comment", HeaderKey = "Table_Comment", Width = 0 }
    ];

    private static readonly IReadOnlyList<TableColumn> IpSetColumns =
    [
        new() { Key = "name", HeaderKey = "Table_Name", Width = 200 },
        new() { Key = "comment", HeaderKey = "Table_Comment", Width = 0 }
    ];

    private static readonly IReadOnlyList<TableColumn> IpSetEntryColumns =
    [
        new() { Key = "cidr", HeaderKey = "DcFirewall_Cidr", Width = 200 },
        new() { Key = "nomatch", HeaderKey = "DcFirewall_NoMatch", Width = 80, Format = TableFormats.Flag },
        new() { Key = "comment", HeaderKey = "Table_Comment", Width = 0 }
    ];

    private static readonly (string, string)[] Policies =
        [("ACCEPT", "ACCEPT"), ("REJECT", "REJECT"), ("DROP", "DROP")];

    private static readonly (string, string)[] LogLevels =
    [
        ("nolog", "nolog"), ("emerg", "emerg"), ("alert", "alert"), ("crit", "crit"), ("err", "err"),
        ("warning", "warning"), ("notice", "notice"), ("info", "info"), ("debug", "debug")
    ];

    private static readonly (string, string)[] ForwardPolicies = [("ACCEPT", "ACCEPT"), ("DROP", "DROP")];

    /// <summary>켜고 끄는 옵션 — 실제 PVE 는 설정한 키만 돌려주므로, 없으면 서버가 쓰는 값(웹 UI 와 같다)을 보인다.</summary>
    private static GuestOption Flag(string key, string labelKey, bool on = false)
    {
        return new GuestOption
        {
            Key = key, LabelKey = labelKey, Kind = OptionKind.Bool, DefaultValue = on ? "1" : "0",
            EmptyLabelKey = on ? "GuestOptions_DefaultOn" : "GuestOptions_DefaultOff"
        };
    }

    private static GuestOption Pick(string key, string labelKey, (string, string)[] choices, string fallback)
    {
        return new GuestOption
        {
            Key = key, LabelKey = labelKey, Kind = OptionKind.Choice, Choices = choices, DefaultValue = fallback, EmptyLabelKey = DefaultIs(fallback)
        };
    }

    private static GuestOption LogLevel(string key, string labelKey) => Pick(key, labelKey, LogLevels, "nolog");

    private static GuestOption Number(string key, string labelKey, int min, int fallback)
    {
        return new GuestOption { Key = key, LabelKey = labelKey, Number = new NumberRange(min), EmptyLabelKey = DefaultIs($"{fallback}") };
    }

    private static string DefaultIs(string value) => Loc.T("DcFirewall_DefaultValue", value);

    private static GuestOption[] NodeOptions =>
    [
        Flag("enable", "FirewallWindow_03", on: true),
        LogLevel("log_level_in", "DcFirewall_LogIn"),
        LogLevel("log_level_out", "DcFirewall_LogOut"),
        LogLevel("log_level_forward", "DcFirewall_LogForward"),
        Flag("nftables", "DcFirewall_Nftables"),
        Flag("ndp", "DcFirewall_Ndp", on: true),
        Flag("nosmurfs", "DcFirewall_NoSmurfs", on: true),
        LogLevel("smurf_log_level", "Dc2_SmurfLog"),
        Flag("tcpflags", "DcFirewall_TcpFlags"),
        LogLevel("tcp_flags_log_level", "Dc2_TcpFlagsLog"),
        Flag("protection_synflood", "DcFirewall_SynFlood"),
        Number("nf_conntrack_max", "DcFirewall_ConntrackMax", 32768, 262144),
        Number("nf_conntrack_tcp_timeout_established", "Dc2_ConntrackTimeout", 7875, 432000)
    ];

    private static GuestOption[] GuestFirewallOptions =>
    [
        Flag("enable", "FirewallWindow_03"),
        Pick("policy_in", "DcFirewall_PolicyIn", Policies, "DROP"),
        Pick("policy_out", "DcFirewall_PolicyOut", Policies, "ACCEPT"),
        LogLevel("log_level_in", "DcFirewall_LogIn"),
        LogLevel("log_level_out", "DcFirewall_LogOut"),
        Flag("macfilter", "DcFirewall_MacFilter", on: true),
        Flag("ipfilter", "DcFirewall_IpFilter"),
        Flag("dhcp", "DcFirewall_Dhcp", on: true),
        Flag("ndp", "DcFirewall_Ndp", on: true),
        Flag("radv", "DcFirewall_Radv")
    ];

    private static GuestOption[] ClusterOptions =>
    [
        Flag("enable", "FirewallWindow_03"),
        Pick("policy_in", "DcFirewall_PolicyIn", Policies, "DROP"),
        Pick("policy_out", "DcFirewall_PolicyOut", Policies, "ACCEPT"),
        Pick("policy_forward", "DcFirewall_PolicyForward", ForwardPolicies, "ACCEPT"),
        Flag("ebtables", "DcFirewall_Ebtables", on: true),
        new()
        {
            Key = "log_ratelimit", LabelKey = "DcFirewall_LogRateLimit", Editor = DatacenterOptionEditors.LogRateLimit(),
            EmptyLabelKey = DefaultIs(Loc.T("Dc2_LogRateText", 1, Loc.T("Dc2_Per_second"), 5))
        }
    ];

    /// <summary>데이터센터 방화벽 — 규칙·보안 그룹·별칭·IP 집합·옵션.</summary>
    /// <param name="lacking">바꾸는 데 모자란 권한 — 있으면 단추를 까닭과 함께 끈다(아래 화면들도 같다).</param>
    public static SubTabsView Create(ProxmoxApiClient api, string? lacking)
    {
        return new SubTabsView(
        [
            ("DcFirewall_Rules", () => new FirewallTab(api, FirewallScope.Cluster, lacking: lacking)),
            ("DcFirewall_Groups", () => new TableTab(() => api.Firewall.ListGroupsAsync(), GroupColumns,
                "DcFirewall_GroupsHint", GroupActions(api, lacking))),
            ("DcFirewall_Aliases", () => Aliases(api, FirewallScope.Cluster, lacking)),
            ("DcFirewall_IpSets", () => IpSets(api, FirewallScope.Cluster, lacking)),
            ("GuestTab_Options", () => Options(api, FirewallScope.Cluster, ClusterOptions, lacking))
        ]);
    }

    private static GuestOption[] VnetOptions =>
    [
        Flag("enable", "FirewallWindow_03"),
        Pick("policy_forward", "DcFirewall_PolicyForward", ForwardPolicies, "ACCEPT"),
        LogLevel("log_level_forward", "DcFirewall_LogForward")
    ];

    /// <summary>SDN VNet 방화벽(8.3+) — 이 VNet 을 지나는(전달) 트래픽의 규칙과 옵션.</summary>
    public static SubTabsView ForVnet(ProxmoxApiClient api, string vnet, string? lacking)
    {
        var scope = FirewallScope.ForVnet(vnet);
        return new SubTabsView(
        [
            ("DcFirewall_Rules", () => new FirewallTab(api, scope, lacking: lacking)),
            ("GuestTab_Options", () => Options(api, scope, VnetOptions, lacking))
        ]);
    }

    /// <summary>노드 방화벽 — 규칙·옵션(로그 수준·보호 기능)·로그. 별칭·IP 집합은 데이터센터 것을 쓴다.</summary>
    public static SubTabsView ForNode(ProxmoxApiClient api, string node, string? lacking, bool canReadLog)
    {
        var scope = FirewallScope.ForNode(node);
        return new SubTabsView(
        [
            ("DcFirewall_Rules", () => new FirewallTab(api, scope, lacking: lacking)),
            ("GuestTab_Options", () => Options(api, scope, NodeOptions, lacking)),
            .. Log(api, scope, canReadLog)
        ]);
    }

    private static IEnumerable<(string, Func<Control>)> Log(ProxmoxApiClient api, FirewallScope scope, bool canRead)
    {
        return canRead ? [("DcFirewall_Log", () => FirewallLog.Create(api, scope))] : [];
    }

    /// <summary>게스트 방화벽 — 규칙·별칭·IP 집합·옵션(정책·MAC/IP 필터)·로그.</summary>
    public static SubTabsView ForGuest(ProxmoxApiClient api, PveResource guest, string? lacking, bool canReadLog)
    {
        var scope = FirewallScope.ForGuest(guest);
        return new SubTabsView(
        [
            ("DcFirewall_Rules", () => new FirewallTab(api, scope, true, guest, lacking)),
            ("DcFirewall_Aliases", () => Aliases(api, scope, lacking)),
            ("DcFirewall_IpSets", () => IpSets(api, scope, lacking)),
            ("GuestTab_Options", () => Options(api, scope, GuestFirewallOptions, lacking)),
            .. Log(api, scope, canReadLog)
        ]);
    }

    private static TableTab Aliases(ProxmoxApiClient api, FirewallScope scope, string? lacking)
    {
        return new TableTab(() => api.Firewall.ListAliasesAsync(scope), AliasColumns, "DcFirewall_AliasesHint",
            AliasActions(api, scope).Needing(lacking));
    }

    private static TableTab IpSets(ProxmoxApiClient api, FirewallScope scope, string? lacking)
    {
        // 주소 목록은 '항목' 버튼 대신 집합을 두 번 눌러 연다
        return new TableTab(() => api.Firewall.ListIpSetsAsync(scope), IpSetColumns, "DcFirewall_IpSetsHint",
            IpSetActions(api, scope).Needing(lacking),
            open: (row, owner) => ShowIpSetEntries(api, scope, lacking, row["name"], owner));
    }

    /// <summary>옵션 — 서버가 모르는 옵션(예: 8.3 전의 policy_forward)은 목록에 두지 않는다.</summary>
    private static OptionsTab Options(ProxmoxApiClient api, FirewallScope scope, IReadOnlyList<GuestOption> options, string? lacking)
    {
        return new OptionsTab(options, () => api.Firewall.GetOptionsAsync(scope),
            async changes => await api.Firewall.UpdateOptionsAsync(scope, UpdateForm(changes)),
            api.Firewall.Feature(nameof(FirewallApi.UpdateOptionsAsync))) { Lacks = _ => lacking };
    }

    private static IReadOnlyList<TableAction> GroupActions(ProxmoxApiClient api, string? lacking)
    {
        return
        [
            new TableAction
            {
                LabelKey = "DcFirewall_Rules", IconKey = "IconList", NeedsSelection = true,
                Run = (row, owner) => Task.FromResult(TableWindow.ShowModal(owner,
                    Loc.T("DcFirewall_GroupRulesTitle", row!["group"]),
                    new FirewallTab(api, FirewallScope.ForSecurityGroup(row["group"]), lacking: lacking)))
            },
            new TableAction
            {
                LabelKey = "Action_Add", IconKey = "IconPlus", Lacks = _ => lacking,
                Run = (_, owner) => SubmitAsync(owner, "DcFirewall_AddGroup",
                [
                    new FormField { Key = "group", LabelKey = "Table_Name", Required = true },
                    new FormField { Key = "comment", LabelKey = "Table_Comment" }
                ], values => api.Firewall.SaveGroupAsync(NonEmpty(values)), "DcFirewall_Added")
            },
            new TableAction
            {
                LabelKey = "Action_Edit", IconKey = "IconPencil", NeedsSelection = true, Lacks = _ => lacking,
                Run = (row, owner) => SubmitAsync(owner, Loc.T("DcFirewall_EditGroup", row!["group"]),
                    RenameFields("group", row["group"], Value(row, "comment")),
                    values => api.Firewall.SaveGroupAsync(RenameForm("group", row["group"], values), DigestGuard.Of(row)),
                    "DcFirewall_Updated", titleIsKey: false)
            },
            DeleteAction(row => Loc.T("DcFirewall_DeleteConfirm", row["group"]),
                row => api.Firewall.DeleteGroupAsync(row["group"]), "DcFirewall_Deleted") with { Lacks = _ => lacking }
        ];
    }

    private static IReadOnlyList<TableAction> AliasActions(ProxmoxApiClient api, FirewallScope scope)
    {
        return
        [
            new TableAction
            {
                LabelKey = "Action_Add", IconKey = "IconPlus",
                Run = (_, owner) => SubmitAsync(owner, "DcFirewall_AddAlias",
                [
                    new FormField { Key = "name", LabelKey = "Table_Name", Required = true },
                    new FormField { Key = "cidr", LabelKey = "DcFirewall_Cidr", Required = true },
                    new FormField { Key = "comment", LabelKey = "Table_Comment" }
                ], values => api.Firewall.CreateAliasAsync(scope, NonEmpty(values)), "DcFirewall_Added")
            },
            new TableAction
            {
                LabelKey = "Action_Edit", IconKey = "IconPencil", NeedsSelection = true,
                Run = (row, owner) => SubmitAsync(owner, Loc.T("DcFirewall_EditAlias", row!["name"]),
                [
                    new FormField { Key = "name", LabelKey = "Table_Name", Required = true, Initial = row["name"],
                        Trim = true },
                    new FormField
                    {
                        Key = "cidr", LabelKey = "DcFirewall_Cidr", Required = true, Initial = Value(row, "cidr")
                    },
                    new FormField { Key = "comment", LabelKey = "Table_Comment", Initial = Value(row, "comment") }
                ], values =>
                {
                    // 이름을 바꾸면 rename 으로 새 이름을 준다(웹 UI 와 같다)
                    var form = new Dictionary<string, string>
                    {
                        ["cidr"] = values["cidr"], ["comment"] = values["comment"]
                    };
                    if (values["name"] != row["name"]) form["rename"] = values["name"];
                    return api.Firewall.UpdateAliasAsync(scope, row["name"], form, DigestGuard.Of(row));
                }, "DcFirewall_Updated", titleIsKey: false)
            },
            DeleteAction(row => Loc.T("DcFirewall_DeleteConfirm", row["name"]),
                row => api.Firewall.DeleteAliasAsync(scope, row["name"]), "DcFirewall_Deleted")
        ];
    }

    /// <summary>IP 집합의 주소 목록 창 — 목록에서 집합을 두 번 누르면 연다(웹 UI 오른쪽 IP/CIDR 표).</summary>
    private static void ShowIpSetEntries(ProxmoxApiClient api, FirewallScope scope, string? lacking, string name, object? owner)
    {
        TableWindow.ShowModal(owner, Loc.T("DcFirewall_EntriesTitle", name),
            new TableTab(() => api.Firewall.ListIpSetEntriesAsync(scope, name), IpSetEntryColumns,
                "DcFirewall_EntriesHint", IpSetEntryActions(api, scope, name).Needing(lacking)));
    }

    private static IReadOnlyList<TableAction> IpSetActions(ProxmoxApiClient api, FirewallScope scope)
    {
        return
        [
            new TableAction
            {
                LabelKey = "Action_Add", IconKey = "IconPlus",
                Run = (_, owner) => SubmitAsync(owner, "DcFirewall_AddIpSet",
                [
                    new FormField { Key = "name", LabelKey = "Table_Name", Required = true },
                    new FormField { Key = "comment", LabelKey = "Table_Comment" }
                ], values => api.Firewall.SaveIpSetAsync(scope, NonEmpty(values)), "DcFirewall_Added")
            },
            new TableAction
            {
                LabelKey = "Action_Edit", IconKey = "IconPencil", NeedsSelection = true,
                Run = (row, owner) => SubmitAsync(owner, Loc.T("DcFirewall_EditIpSet", row!["name"]),
                    RenameFields("name", row["name"], Value(row, "comment")),
                    values => api.Firewall.SaveIpSetAsync(scope, RenameForm("name", row["name"], values), DigestGuard.Of(row)),
                    "DcFirewall_Updated", titleIsKey: false)
            },
            DeleteAction(row => Loc.T("DcFirewall_DeleteIpSetConfirm", row["name"]),
                row => api.Firewall.DeleteIpSetAsync(scope, row["name"]), "DcFirewall_Deleted")
        ];
    }

    private static IReadOnlyList<TableAction> IpSetEntryActions(ProxmoxApiClient api, FirewallScope scope,
        string name)
    {
        return
        [
            new TableAction
            {
                LabelKey = "Action_Add", IconKey = "IconPlus",
                Run = (_, owner) => SubmitAsync(owner, "DcFirewall_AddEntry",
                [
                    new FormField { Key = "cidr", LabelKey = "DcFirewall_Cidr", Required = true },
                    new FormField { Key = "nomatch", LabelKey = "DcFirewall_NoMatch", Kind = FormFieldKind.Bool },
                    new FormField { Key = "comment", LabelKey = "Table_Comment" }
                ], values => api.Firewall.AddIpSetEntryAsync(scope, name, NonEmpty(values)), "DcFirewall_Added")
            },
            new TableAction
            {
                LabelKey = "Action_Edit", IconKey = "IconPencil", NeedsSelection = true,
                Run = (row, owner) => SubmitAsync(owner, Loc.T("DcFirewall_EditEntry", row!["cidr"]),
                [
                    new FormField { Key = "nomatch", LabelKey = "DcFirewall_NoMatch", Kind = FormFieldKind.Bool,
                        Initial = Value(row, "nomatch") is "1" ? "1" : "0" },
                    new FormField { Key = "comment", LabelKey = "Table_Comment", Initial = Value(row, "comment") }
                ], values => api.Firewall.UpdateIpSetEntryAsync(scope, name, row["cidr"], values, DigestGuard.Of(row)),
                    "DcFirewall_Updated", titleIsKey: false)
            },
            DeleteAction(row => Loc.T("DcFirewall_DeleteConfirm", row["cidr"]),
                row => api.Firewall.DeleteIpSetEntryAsync(scope, name, row["cidr"]), "DcFirewall_Deleted")
        ];
    }

    /// <summary>이름·설명 칸 — 보안 그룹·IP 집합 수정 창.</summary>
    private static List<FormField> RenameFields(string key, string name, string comment)
    {
        return
        [
            new FormField { Key = key, LabelKey = "Table_Name", Required = true, Initial = name, Trim = true },
            new FormField { Key = "comment", LabelKey = "Table_Comment", Initial = comment }
        ];
    }

    /// <summary>
    ///     보안 그룹·IP 집합 수정은 만들기와 같은 POST 에 rename=옛 이름을 붙인다(웹 UI 와 같다).
    ///     이름이 그대로면 설명만 바뀐다.
    /// </summary>
    private static Dictionary<string, string> RenameForm(string key, string oldName,
        IReadOnlyDictionary<string, string> values)
    {
        return new Dictionary<string, string>
        {
            [key] = values[key], ["rename"] = oldName, ["comment"] = values["comment"]
        };
    }
}
