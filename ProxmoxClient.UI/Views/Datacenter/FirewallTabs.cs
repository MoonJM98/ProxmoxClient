using ProxmoxClient.UI.Localization;
using ProxmoxClient.UI.Views.Guest.Tabs;
using ProxmoxClient.UI.Views.Shared;
using ProxmoxClient.Core.Api;
using ProxmoxClient.Core.Api.Domains;
using ProxmoxClient.Core.Models;
using static ProxmoxClient.Presentation.Shared.ActionHelpers;
using static ProxmoxClient.Presentation.Shared.FormHelpers;
using ProxmoxClient.Core.Api.Versioning;
using Avalonia.Controls;

namespace ProxmoxClient.UI.Views.Datacenter;

/// <summary>데이터센터 방화벽 — 웹 UI 처럼 규칙·보안 그룹·별칭·IP 집합·옵션 하위 탭.</summary>
internal static class FirewallTabs
{
    /// <summary>옵션 입력 방식 — 게스트 옵션 화면(GuestOption)을 옮기기 전까지 이 파일의 최소 형태.</summary>
    private enum OptionInput
    {
        Text,
        Bool,
        Choice
    }

    /// <summary>방화벽 옵션 한 줄 — 키·이름·입력 방식·선택 목록(값, 표시 이름)과 비었을 때 보일 설명.</summary>
    private sealed class FirewallOption
    {
        public required string Key { get; init; }

        public required string LabelKey { get; init; }

        public OptionInput Input { get; init; } = OptionInput.Text;

        public (string Value, string Label)[]? Choices { get; init; }

        public string? EmptyLabelKey { get; init; }

        public NumberRange? Number { get; init; }

        /// <summary>
        ///     설정이 없을 때 서버가 쓰는 값(웹 UI FirewallOptions.js 와 같다). 실제 PVE 는 설정한 키만 돌려주므로
        ///     (아무것도 안 바꾼 서버는 digest 뿐) 이 값이 없으면 칸이 비어 보인다.
        /// </summary>
        public string? Default { get; init; }
    }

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

    private static readonly FirewallOption[] NodeOptions =
    [
        new() { Key = "enable", LabelKey = "FirewallWindow_03", Input = OptionInput.Bool, Default = "1" },
        new() { Key = "log_level_in", LabelKey = "DcFirewall_LogIn", Input = OptionInput.Choice, Choices = LogLevels, Default = "nolog" },
        new() { Key = "log_level_out", LabelKey = "DcFirewall_LogOut", Input = OptionInput.Choice, Choices = LogLevels, Default = "nolog" },
        new()
        {
            Key = "log_level_forward", LabelKey = "DcFirewall_LogForward", Input = OptionInput.Choice, Choices = LogLevels, Default = "nolog"
        },
        new() { Key = "nftables", LabelKey = "DcFirewall_Nftables", Input = OptionInput.Bool, Default = "0" },
        new() { Key = "ndp", LabelKey = "DcFirewall_Ndp", Input = OptionInput.Bool, Default = "1" },
        new() { Key = "nosmurfs", LabelKey = "DcFirewall_NoSmurfs", Input = OptionInput.Bool, Default = "1" },
        new() { Key = "tcpflags", LabelKey = "DcFirewall_TcpFlags", Input = OptionInput.Bool, Default = "0" },
        new() { Key = "protection_synflood", LabelKey = "DcFirewall_SynFlood", Input = OptionInput.Bool, Default = "0" },
        new()
        {
            Key = "nf_conntrack_max", LabelKey = "DcFirewall_ConntrackMax", Input = OptionInput.Text,
            EmptyLabelKey = "DcOptions_Default", Number = new NumberRange(32768)
        }
    ];

    private static readonly FirewallOption[] GuestFirewallOptions =
    [
        new() { Key = "enable", LabelKey = "FirewallWindow_03", Input = OptionInput.Bool, Default = "0" },
        new() { Key = "policy_in", LabelKey = "DcFirewall_PolicyIn", Input = OptionInput.Choice, Choices = Policies, Default = "DROP" },
        new() { Key = "policy_out", LabelKey = "DcFirewall_PolicyOut", Input = OptionInput.Choice, Choices = Policies, Default = "ACCEPT" },
        new() { Key = "log_level_in", LabelKey = "DcFirewall_LogIn", Input = OptionInput.Choice, Choices = LogLevels, Default = "nolog" },
        new() { Key = "log_level_out", LabelKey = "DcFirewall_LogOut", Input = OptionInput.Choice, Choices = LogLevels, Default = "nolog" },
        new() { Key = "macfilter", LabelKey = "DcFirewall_MacFilter", Input = OptionInput.Bool, Default = "1" },
        new() { Key = "ipfilter", LabelKey = "DcFirewall_IpFilter", Input = OptionInput.Bool, Default = "0" },
        new() { Key = "dhcp", LabelKey = "DcFirewall_Dhcp", Input = OptionInput.Bool, Default = "1" },
        new() { Key = "ndp", LabelKey = "DcFirewall_Ndp", Input = OptionInput.Bool, Default = "1" },
        new() { Key = "radv", LabelKey = "DcFirewall_Radv", Input = OptionInput.Bool, Default = "0" }
    ];

    private static readonly FirewallOption[] ClusterOptions =
    [
        new() { Key = "enable", LabelKey = "FirewallWindow_03", Input = OptionInput.Bool, Default = "0" },
        new() { Key = "policy_in", LabelKey = "DcFirewall_PolicyIn", Input = OptionInput.Choice, Choices = Policies, Default = "DROP" },
        new() { Key = "policy_out", LabelKey = "DcFirewall_PolicyOut", Input = OptionInput.Choice, Choices = Policies, Default = "ACCEPT" },
        new()
        {
            Key = "policy_forward", LabelKey = "DcFirewall_PolicyForward", Input = OptionInput.Choice,
            Choices = [("ACCEPT", "ACCEPT"), ("DROP", "DROP")], Default = "ACCEPT"
        },
        new() { Key = "ebtables", LabelKey = "DcFirewall_Ebtables", Input = OptionInput.Bool, Default = "1" },
        new()
        {
            Key = "log_ratelimit", LabelKey = "DcFirewall_LogRateLimit", Input = OptionInput.Text,
            EmptyLabelKey = "DcOptions_Default"
        }
    ];

    /// <summary>데이터센터 방화벽 — 규칙·보안 그룹·별칭·IP 집합·옵션.</summary>
    public static SubTabsView Create(ProxmoxApiClient api, bool canEdit)
    {
        return new SubTabsView(
        [
            ("DcFirewall_Rules", () => new FirewallTab(api, FirewallScope.Cluster, canEdit)),
            ("DcFirewall_Groups", () => new TableTab(() => api.Firewall.ListGroupsAsync(), GroupColumns,
                "DcFirewall_GroupsHint", GroupActions(api, canEdit))),
            ("DcFirewall_Aliases", () => Aliases(api, FirewallScope.Cluster, canEdit)),
            ("DcFirewall_IpSets", () => IpSets(api, FirewallScope.Cluster, canEdit)),
            ("GuestTab_Options", () => Options(api, FirewallScope.Cluster, ClusterOptions, canEdit))
        ]);
    }

    private static readonly FirewallOption[] VnetOptions =
    [
        new() { Key = "enable", LabelKey = "FirewallWindow_03", Input = OptionInput.Bool, Default = "0" },
        new()
        {
            Key = "policy_forward", LabelKey = "DcFirewall_PolicyForward", Input = OptionInput.Choice,
            Choices = [("ACCEPT", "ACCEPT"), ("DROP", "DROP")], Default = "ACCEPT"
        },
        new()
        {
            Key = "log_level_forward", LabelKey = "DcFirewall_LogForward", Input = OptionInput.Choice, Choices = LogLevels, Default = "nolog"
        }
    ];

    /// <summary>SDN VNet 방화벽(8.3+) — 이 VNet 을 지나는(전달) 트래픽의 규칙과 옵션.</summary>
    public static SubTabsView ForVnet(ProxmoxApiClient api, string vnet, bool canEdit)
    {
        var scope = FirewallScope.ForVnet(vnet);
        return new SubTabsView(
        [
            ("DcFirewall_Rules", () => new FirewallTab(api, scope, canEdit)),
            ("GuestTab_Options", () => Options(api, scope, VnetOptions, canEdit))
        ]);
    }

    /// <summary>노드 방화벽 — 규칙·옵션(로그 수준·보호 기능)·로그. 별칭·IP 집합은 데이터센터 것을 쓴다.</summary>
    public static SubTabsView ForNode(ProxmoxApiClient api, string node, bool canEdit, bool canReadLog)
    {
        var scope = FirewallScope.ForNode(node);
        return new SubTabsView(
        [
            ("DcFirewall_Rules", () => new FirewallTab(api, scope, canEdit)),
            ("GuestTab_Options", () => Options(api, scope, NodeOptions, canEdit)),
            .. Log(api, scope, canReadLog)
        ]);
    }

    private static IEnumerable<(string, Func<Control>)> Log(ProxmoxApiClient api, FirewallScope scope, bool canRead)
    {
        return canRead ? [("DcFirewall_Log", () => FirewallLog.Create(api, scope))] : [];
    }

    /// <summary>게스트 방화벽 — 규칙·별칭·IP 집합·옵션(정책·MAC/IP 필터)·로그.</summary>
    /// <param name="lacking">바꾸는 데 모자란 권한 — 있으면 단추를 까닭과 함께 끈다.</param>
    public static SubTabsView ForGuest(ProxmoxApiClient api, PveResource guest, string? lacking, bool canReadLog)
    {
        var scope = FirewallScope.ForGuest(guest);
        return new SubTabsView(
        [
            ("DcFirewall_Rules", () => new FirewallTab(api, scope, true, guest, lacking)),
            ("DcFirewall_Aliases", () => Aliases(api, scope, true, lacking)),
            ("DcFirewall_IpSets", () => IpSets(api, scope, true, lacking)),
            ("GuestTab_Options", () => Options(api, scope, GuestFirewallOptions, true, lacking)),
            .. Log(api, scope, canReadLog)
        ]);
    }

    private static TableTab Aliases(ProxmoxApiClient api, FirewallScope scope, bool canEdit, string? lacking = null)
    {
        return new TableTab(() => api.Firewall.ListAliasesAsync(scope), AliasColumns, "DcFirewall_AliasesHint",
            canEdit ? AliasActions(api, scope).Needing(lacking) : null);
    }

    private static TableTab IpSets(ProxmoxApiClient api, FirewallScope scope, bool canEdit, string? lacking = null)
    {
        // 주소 목록은 '항목' 버튼 대신 집합을 두 번 눌러 연다
        return new TableTab(() => api.Firewall.ListIpSetsAsync(scope), IpSetColumns, "DcFirewall_IpSetsHint",
            IpSetActions(api, scope, canEdit).Needing(lacking),
            open: (row, owner) => ShowIpSetEntries(api, scope, canEdit, lacking, row["name"], owner));
    }

    /// <summary>
    ///     옵션 — 서버가 모르는 옵션(예: 8.3 전의 policy_forward)은 목록에 두지 않는다. 한 줄을 눌러 그 옵션만 고친다.
    ///     (WPF 는 게스트 옵션 화면 OptionsTab 을 쓰지만, 그 화면은 아직 옮기지 않아 여기서는 최소 형태로 둔다.)
    /// </summary>
    private static TableTab Options(ProxmoxApiClient api, FirewallScope scope, IReadOnlyList<FirewallOption> options, bool canEdit,
        string? lacking = null)
    {
        var target = api.Firewall.Feature(nameof(FirewallApi.UpdateOptionsAsync));
        var shown = options.Where(o => target?.Accepts(o.Key) ?? true).ToList();
        return new TableTab(() => OptionRowsAsync(api, scope, shown), OptionColumns, "DcFirewall_OptionsHint",
            !canEdit ? null :
            [
                new TableAction
                {
                    LabelKey = "Action_Edit", IconKey = "IconPencil", NeedsSelection = true, Lacks = _ => lacking,
                    Run = (row, owner) => EditOptionAsync(api, scope,
                        shown.First(o => o.Key == row!["key"]), target, owner)
                }
            ]);
    }

    private static readonly IReadOnlyList<TableColumn> OptionColumns =
    [
        new() { Key = "label", HeaderKey = "Table_Name", Width = 260 },
        new() { Key = "value", HeaderKey = "DcFirewall_OptionValue", Width = 0 }
    ];

    private static async Task<IReadOnlyList<IReadOnlyDictionary<string, string>>> OptionRowsAsync(
        ProxmoxApiClient api, FirewallScope scope, IReadOnlyList<FirewallOption> options)
    {
        var current = await api.Firewall.GetOptionsAsync(scope);
        return options.Select(o => (IReadOnlyDictionary<string, string>)new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["key"] = o.Key,
            ["label"] = Loc.T(o.LabelKey),
            ["value"] = OptionText(o, Value(current, o.Key))
        }).ToList();
    }

    private static string OptionText(FirewallOption option, string raw)
    {
        if (raw.Length == 0 && option.Default is { } fallback)
            return option.Input == OptionInput.Bool
                ? Loc.T(fallback == "1" ? "GuestOptions_DefaultOn" : "GuestOptions_DefaultOff")
                : Loc.T("DcFirewall_DefaultValue", fallback);
        if (raw.Length == 0) return option.EmptyLabelKey is null ? string.Empty : Loc.T(option.EmptyLabelKey);
        return option.Input == OptionInput.Bool ? Loc.T(raw is "1" ? "Common_Enabled" : "Common_Disabled") : raw;
    }

    /// <summary>한 옵션의 편집 칸 하나 — 확인하면 그 옵션만 서버로 보낸다(비우면 서버 기본값으로 되돌린다).</summary>
    private static async Task<string?> EditOptionAsync(ProxmoxApiClient api, FirewallScope scope,
        FirewallOption option, ApiFeature? target, object? owner)
    {
        var all = await api.Firewall.GetOptionsAsync(scope);
        var current = Value(all, option.Key);
        var field = new FormField
        {
            Key = option.Key, LabelKey = option.LabelKey,
            Kind = option.Input switch
            {
                OptionInput.Bool => FormFieldKind.Bool,
                OptionInput.Choice => FormFieldKind.Choice,
                _ => FormFieldKind.Text
            },
            Choices = option.Choices,
            // 설정이 없으면 서버가 실제로 쓰는 값으로 시작한다(기본값이 켜짐인 칸을 꺼짐으로 보이면 그대로 확인만 해도 꺼진다)
            Initial = current.Length > 0 ? current : option.Default ?? (option.Input == OptionInput.Bool ? "0" : current),
            Hint = option.EmptyLabelKey is null ? null : Loc.T(option.EmptyLabelKey),
            Number = option.Number
        };
        return await SubmitAsync(owner, Loc.T(option.LabelKey), [field],
            values =>
            {
                // 읽을 때 받은 digest 로 그 사이 다른 곳에서 바뀐 옵션을 덮어쓰지 않게 한다
                var form = UpdateForm(values);
                if (Value(all, "digest") is { Length: > 0 } digest) form["digest"] = digest;
                return api.Firewall.UpdateOptionsAsync(scope, form);
            }, "DcFirewall_Updated",
            titleIsKey: false, target: target);
    }

    private static IReadOnlyList<TableAction> GroupActions(ProxmoxApiClient api, bool canEdit)
    {
        var rules = new TableAction
        {
            LabelKey = "DcFirewall_Rules", IconKey = "IconList", NeedsSelection = true,
            Run = (row, owner) => Task.FromResult(TableWindow.ShowModal(owner,
                Loc.T("DcFirewall_GroupRulesTitle", row!["group"]),
                new FirewallTab(api, FirewallScope.ForSecurityGroup(row["group"]), canEdit)))
        };
        if (!canEdit) return [rules];

        return
        [
            rules,
            new TableAction
            {
                LabelKey = "Action_Add", IconKey = "IconPlus",
                Run = (_, owner) => SubmitAsync(owner, "DcFirewall_AddGroup",
                [
                    new FormField { Key = "group", LabelKey = "Table_Name", Required = true },
                    new FormField { Key = "comment", LabelKey = "Table_Comment" }
                ], values => api.Firewall.SaveGroupAsync(NonEmpty(values)), "DcFirewall_Added")
            },
            new TableAction
            {
                LabelKey = "Action_Edit", IconKey = "IconPencil", NeedsSelection = true,
                Run = (row, owner) => SubmitAsync(owner, Loc.T("DcFirewall_EditGroup", row!["group"]),
                    RenameFields("group", row["group"], Value(row, "comment")),
                    values => api.Firewall.SaveGroupAsync(RenameForm("group", row["group"], values), DigestGuard.Of(row)),
                    "DcFirewall_Updated", titleIsKey: false)
            },
            DeleteAction(row => Loc.T("DcFirewall_DeleteConfirm", row["group"]),
                row => api.Firewall.DeleteGroupAsync(row["group"]), "DcFirewall_Deleted")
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
    private static void ShowIpSetEntries(ProxmoxApiClient api, FirewallScope scope, bool canEdit, string? lacking, string name,
        object? owner)
    {
        TableWindow.ShowModal(owner, Loc.T("DcFirewall_EntriesTitle", name),
            new TableTab(() => api.Firewall.ListIpSetEntriesAsync(scope, name), IpSetEntryColumns,
                "DcFirewall_EntriesHint", canEdit ? IpSetEntryActions(api, scope, name).Needing(lacking) : null));
    }

    private static IReadOnlyList<TableAction> IpSetActions(ProxmoxApiClient api, FirewallScope scope, bool canEdit)
    {
        if (!canEdit) return [];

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
