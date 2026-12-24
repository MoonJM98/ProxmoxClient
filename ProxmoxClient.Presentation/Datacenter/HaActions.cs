using ProxmoxClient.Presentation.Guest;
using ProxmoxClient.Presentation.Guest.Tabs;
using ProxmoxClient.Presentation.Shared;
using ProxmoxClient.Core.Api;
using ProxmoxClient.Core.Api.Domains;
using ProxmoxClient.Core.Api.Versioning;
using ProxmoxClient.Core.Models;
using static ProxmoxClient.Presentation.Shared.ActionHelpers;
using static ProxmoxClient.Presentation.Shared.FormHelpers;

namespace ProxmoxClient.Presentation.Datacenter;

/// <summary>
///     HA 화면(웹 UI ha/*) — 서버 버전에 따라 탭이 다르다: PVE 9 는 규칙(rules), PVE 8 이하는 그룹(groups).
///     리소스는 게스트를 목록에서 고르고, PVE 8 은 그룹을 목록에서, PVE 9 는 되돌아가기(failback)를 정한다.
/// </summary>
internal static class HaActions
{
    private const int RulesMajorVersion = 9;
    private const int MaxRetries = 10;
    private const int MinVotes = 3; // 이보다 적으면 노드 하나가 고장 날 때 HA 도 멈출 수 있다

    private static readonly IReadOnlyList<(string, string)> HaStates =
    [
        ("started", "HaState_Started"), ("stopped", "HaState_Stopped"),
        ("disabled", "HaState_Disabled"), ("ignored", "HaState_Ignored")
    ];

    /// <summary>요청 상태의 이름 — 표와 편집 창이 같은 말을 쓴다.</summary>
    public static string RequestName(string state)
    {
        return HaStates.FirstOrDefault(s => s.Item1 == state).Item2 is { } key ? UiText.T(key) : state;
    }

    /// <summary>게스트의 HA 이름 — vm:100, ct:200.</summary>
    public static string SidOf(IReadOnlyDictionary<string, string> guest)
    {
        return $"{(Value(guest, "type") == "lxc" ? "ct" : "vm")}:{Value(guest, "vmid")}";
    }

    private static string SidOf(PveResource guest) => $"{(guest.Kind == ResourceKind.Lxc ? "ct" : "vm")}:{guest.VmId}";

    /// <summary>노드 부하를 고르게 맞출 때 이 게스트도 옮길지(9.2+).</summary>
    public static ApiFeature Rebalance(ProxmoxApiClient api)
    {
        return api.Ha.Feature(nameof(HaApi.UpdateResourceAsync), "auto-rebalance");
    }

    /// <summary>버전을 읽은 뒤 탭을 채운다 — 읽지 못하면 두 탭을 모두 보인다(서버가 알맞은 쪽만 응답).</summary>
    public static DeferredSpec View(ProxmoxApiClient api, PermissionsInfo permissions,
        Func<ProxmoxApiClient, string?, bool, ViewSpec> resources)
    {
        return new DeferredSpec(async () =>
        {
            // 접속 때 읽어 둔 서버 버전을 쓴다(없으면 한 번 읽고, 그래도 모르면 두 방식을 모두 보인다)
            var version = await api.GetServerVersionAsync();
            return Tabs(api, permissions, version?.Major, resources);
        });
    }

    /// <param name="major">서버 주 버전(모르면 null — 규칙·그룹 탭을 모두 둔다).</param>
    private static SubTabsSpec Tabs(ProxmoxApiClient api, PermissionsInfo permissions, int? major,
        Func<ProxmoxApiClient, string?, bool, ViewSpec> resources)
    {
        var lacking = permissions.Missing("Sys.Console");
        var hasRules = major is null or >= RulesMajorVersion;
        var hasGroups = major is null or < RulesMajorVersion;
        var tabs = new List<(string, Func<ViewSpec>)>
        {
            ("DcHa_Resources", () => resources(api, lacking, major >= RulesMajorVersion)),
            ("DcHa_Status", () => DatacenterTables.HaStatus(api, lacking, permissions.Missing("Sys.Modify")))
        };
        if (hasRules) tabs.Add(("DcTab_HaRules", () => HaRuleActions.Table(api, lacking)));
        if (hasGroups)
            tabs.Add(("DcHaGroups_Tab", () => new TableSpec(() => api.Ha.ListGroupsAsync(),
                HaGroupActions.Columns, "DcHaGroups_Hint", HaGroupActions.Actions(api).Needing(lacking))));
        return new SubTabsSpec(tabs);
    }

    /// <summary>HA 관리자 전체 상태(관리자·노드별 LRM·서비스) — 누구나 볼 수 있다.</summary>
    public static TableAction ManagerStatus(ProxmoxApiClient api)
    {
        return new TableAction
        {
            LabelKey = "DcHa_ManagerStatus", IconKey = "IconList",
            Run = async (_, owner) => AppUi.ShowText(owner, UiText.T("DcHa_ManagerStatus"),
                await api.Ha.ManagerStatusJsonAsync())
        };
    }

    /// <summary>HA 를 해제한다(9.1+) — 유지 보수 중 워치독이 노드를 재부팅하지 않도록 클러스터 전체에서 잠시 끈다.</summary>
    public static TableAction Disarm(ProxmoxApiClient api)
    {
        return new TableAction
        {
            LabelKey = "DcHa_Disarm", IconKey = "IconPause", IsDanger = true,
            Requires = api.Ha.Feature(nameof(HaApi.DisarmAsync)),
            Run = async (_, owner) => IsDisarmed(ArmedState(await api.Ha.StatusAsync()))
                ? UiText.T("Dc2_AlreadyDisarmed")
                : await SubmitTaskAsync(api, owner, UiText.T("DcHa_Disarm"),
                [
                    new FormField { Key = "_notice", LabelKey = "Dc2_DisarmNotice", Kind = FormFieldKind.Notice },
                    new FormField
                    {
                        Key = "resource-mode", LabelKey = "DcHa_DisarmMode", Kind = FormFieldKind.Choice,
                        Initial = "freeze", Choices = [("freeze", "DcHa_ModeFreeze"), ("ignore", "DcHa_ModeIgnore")],
                        Hint = UiText.T("DcHa_DisarmHint")
                    }
                ], values => api.Ha.DisarmAsync(values["resource-mode"]), "DcHa_Disarmed")
        };
    }

    /// <summary>해제한 HA 를 다시 켠다(9.1+).</summary>
    public static TableAction Arm(ProxmoxApiClient api)
    {
        return new TableAction
        {
            LabelKey = "DcHa_Arm", IconKey = "IconPlay", Requires = api.Ha.Feature(nameof(HaApi.ArmAsync)),
            Run = async (_, owner) =>
            {
                if (ArmedState(await api.Ha.StatusAsync()) is { Length: > 0 } armed && !IsDisarmed(armed))
                    return UiText.T("Dc2_AlreadyArmed");

                var title = UiText.T("DcHa_Arm");
                if (!await AppUi.ConfirmAsync(owner, UiText.T("DcHa_ArmConfirm"), title)) return null;

                using var flow = AppUi.BeginWrite(title, confirmed: true);
                return await RunTaskAsync(api, api.Ha.ArmAsync(), "DcHa_Armed");
            }
        };
    }

    /// <summary>노드 줄의 [유지 보수 켜기]·[끄기] — HA 를 해제해 둔 동안은 서버가 켜기를 거절한다.</summary>
    /// <param name="disarmed">지금 HA 를 해제해 두었는지.</param>
    public static IReadOnlyList<TableAction> Maintenance(ProxmoxApiClient api, Func<bool> disarmed)
    {
        return
        [
            Maintenance(api, true, "Dc2_MaintenanceOn", "IconPause", row => !IsMaintained(row) && !disarmed(), "Dc2_MaintenanceOnBlocked",
                row => UiText.T("Dc2_MaintenanceOnConfirm", row["node"])),
            Maintenance(api, false, "Dc2_MaintenanceOff", "IconPlay", IsMaintained, "Dc2_MaintenanceOffBlocked",
                row => UiText.T(disarmed() ? "Dc2_MaintenanceOffDisarmed" : "Dc2_MaintenanceOffConfirm", row["node"]))
        ];

        static bool IsMaintained(IReadOnlyDictionary<string, string> row) => Value(row, "maintenance-requested") == "1";
    }

    private static TableAction Maintenance(ProxmoxApiClient api, bool enable, string labelKey, string iconKey,
        Func<IReadOnlyDictionary<string, string>, bool> applies, string blockedKey, Func<IReadOnlyDictionary<string, string>, string> confirm)
    {
        return new TableAction
        {
            LabelKey = labelKey, IconKey = iconKey, NeedsSelection = true, Requires = api.Ha.Feature(nameof(HaApi.SetMaintenanceAsync)),
            AppliesTo = row => Value(row, "type") == "lrm" && Value(row, "maintenance-request-queued") != "1" && applies(row),
            BlockedKey = blockedKey, Confirm = row => confirm(row!),
            Run = async (row, _) =>
            {
                await api.Ha.SetMaintenanceAsync(row!["node"], enable);
                return UiText.T(enable ? "Dc2_MaintenanceRequested" : "Dc2_MaintenanceEndRequested");
            }
        };
    }

    /// <summary>HA 를 켜 뒀는지(armed·standby) 해제했는지(disarming·disarmed) — 알려 주지 않는 서버면 빈 글.</summary>
    public static string ArmedState(IReadOnlyList<IReadOnlyDictionary<string, string>> status)
    {
        return status.Select(row => Value(row, "armed-state")).FirstOrDefault(state => state.Length > 0) ?? string.Empty;
    }

    public static bool IsDisarmed(string armed) => armed is "disarming" or "disarmed";

    /// <summary>해제해 둔 동안 표 위에 두는 안내와 [HA 다시 켜기].</summary>
    public static TableBanner? DisarmedBanner(ProxmoxApiClient api, string? lacking,
        IReadOnlyList<IReadOnlyDictionary<string, string>> status)
    {
        var armed = ArmedState(status);
        return IsDisarmed(armed)
            ? new TableBanner(UiText.T("Dc2_ProblemHa_" + armed), IsError: armed == "disarmed", Arm(api) with { Lacks = _ => lacking })
            : null;
    }

    /// <param name="rules">PVE 9 이상 — 그룹 대신 failback.</param>
    public static IReadOnlyList<TableAction> Resources(ProxmoxApiClient api, bool rules)
    {
        return
        [
            new TableAction
            {
                LabelKey = "Action_Add", IconKey = "IconPlus",
                Run = (_, owner) => EditAsync(api, null, rules, owner)
            },
            new TableAction
            {
                LabelKey = "Action_Edit", IconKey = "IconPencil", NeedsSelection = true,
                Run = (row, owner) => EditAsync(api, row, rules, owner)
            },
            MoveAction(api, "DcHa_Migrate", "IconSwitch", api.Ha.MigrateResourceAsync),
            MoveAction(api, "DcHa_Relocate", "IconRotate", api.Ha.RelocateResourceAsync),
            new TableAction
            {
                LabelKey = "Dc2_HaRemove", IconKey = "IconTrash", NeedsSelection = true,
                Run = (row, owner) => RemoveAsync(api, row!, rules, owner)
            }
        ];
    }

    /// <summary>게스트 화면의 [HA 관리] — HA 에 없으면 넣는 창, 있으면 설정을 고치거나 빼는 창.</summary>
    public static TableAction ForGuest(ProxmoxApiClient api, PveResource guest)
    {
        return new TableAction
        {
            LabelKey = "Gs_ManageHa", IconKey = "IconRotate", Run = (_, owner) => ManageAsync(api, guest, owner)
        };
    }

    private static async Task<string?> ManageAsync(ProxmoxApiClient api, PveResource guest, object? owner)
    {
        var sid = SidOf(guest);
        var name = $"{guest.VmId} {guest.Name}";
        var rules = api.Ha.UsesRules == true;
        var row = (await api.Ha.ListResourcesAsync()).FirstOrDefault(r => Value(r, "sid") == sid);
        if (row is null)
        {
            return await SubmitAsync(owner, UiText.T("Gs_HaAdd", name),
                [.. await FewVotesAsync(api), .. await SettingsAsync(api, null, rules, await NewStateAsync(api, guest))],
                values => api.Ha.CreateResourceAsync(new Dictionary<string, string>(NonEmpty(values)) { ["sid"] = sid }),
                "DcHa_Added", titleIsKey: false, validate: Validate);
        }

        var sent = await AppUi.SubmitFormAsync(owner, UiText.T("Gs_HaEdit", name),
        [
            .. await SettingsAsync(api, row, rules),
            new FormField { Key = "remove", LabelKey = "Dc2_HaRemove", Kind = FormFieldKind.Submit },
            new FormField { Key = "save", LabelKey = "Common_Save", Kind = FormFieldKind.Submit }
        ], async values =>
        {
            if (values["remove"] == "1") return; // 이 창을 닫고 묻는다

            var form = UpdateForm(values.Where(value => value.Key is not ("remove" or "save")).ToDictionary());
            await api.Ha.UpdateResourceAsync(sid, form, DigestGuard.Of(row));
        }, Validate);
        if (sent is null) return null;
        if (sent["remove"] != "1") return UiText.T("DcHa_Updated");

        return await RemoveAsync(api, new Dictionary<string, string>(row) { ["_name"] = guest.Name }, rules, owner);
    }

    /// <summary>넣을 때의 요청 상태 — 꺼 둔 게스트가 켜지지는 않게. 방금 켠 것은 목록이 늦어 다시 묻는다.</summary>
    private static async Task<string> NewStateAsync(ProxmoxApiClient api, PveResource guest)
    {
        return guest.Status == "stopped" && await api.GetGuestCurrentStatusAsync(guest.Node, guest.Kind, guest.VmId) == "stopped"
            ? "stopped"
            : "started";
    }

    /// <summary>HA 에서 뺀다 — 이 게스트가 든 규칙이 있으면 규칙에서도 뺄지 고른다.</summary>
    private static async Task<string?> RemoveAsync(ProxmoxApiClient api, IReadOnlyDictionary<string, string> row,
        bool rules, object? owner)
    {
        var sid = row["sid"];
        var name = Value(row, "_name") is { Length: > 0 } guest && guest != sid ? $"{guest} ({sid})" : sid;
        var affected = !rules ? [] : (await api.Ha.ListRulesAsync())
            .Where(rule => Resources(rule).Contains(sid)).Select(rule => (Name: rule["rule"], Left: Resources(rule).Length - 1,
                IsPair: Value(rule, "type") == HaRuleActions.ResourceAffinity)).ToList();
        var question = UiText.T("DcHa_DeleteConfirm", name);
        if (affected.Count == 0 || !api.Ha.SupportsParam(nameof(HaApi.DeleteResourceAsync), "purge"))
        {
            if (affected.Count > 0) question += "\n\n" + UiText.T("Dc2_HaInRules", string.Join(", ", affected.Select(r => r.Name)));
            if (!await AppUi.ConfirmAsync(owner, question, UiText.T("Dc2_HaRemove"), destructive: true)) return null;

            using var flow = AppUi.BeginWrite(UiText.T("Dc2_HaRemove"), confirmed: true);
            await api.Ha.DeleteResourceAsync(sid);
            return UiText.T("DcHa_Deleted");
        }

        return await SubmitAsync(owner, "Dc2_HaRemove",
        [
            new FormField { Key = "_question", LabelKey = question, Kind = FormFieldKind.Notice },
            new FormField
            {
                Key = "purge", LabelKey = "Dc2_HaPurge", Kind = FormFieldKind.Bool, Initial = "1",
                Hint = string.Join('\n', affected.Select(r => UiText.T(r.Left == 0 ? "Dc2_HaPurgeAlone"
                    : r.IsPair && r.Left == 1 ? "Dc2_HaPurgePair" : "Dc2_HaPurgeRule", r.Name)))
            }
        ], async values =>
        {
            using var flow = AppUi.BeginWrite(UiText.T("Dc2_HaRemove"), confirmed: true); // 이 창이 물었다
            return await api.Ha.DeleteResourceAsync(sid, values["purge"] == "1");
        }, "DcHa_Deleted");

        static string[] Resources(IReadOnlyDictionary<string, string> rule) =>
            Value(rule, "resources").Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
    }

    /// <summary>
    ///     HA 자원 옮기기 — 이전(migrate)은 켜진 채로, 재배치(relocate)는 멈췄다가 다른 노드에서 다시 시작한다.
    ///     HA 관리자가 요청을 받아 처리하므로 실제 이동은 조금 뒤에 보인다. 규칙에 막히면 옮겨지지 않으니 창에서 알린다.
    /// </summary>
    private static TableAction MoveAction(ProxmoxApiClient api, string labelKey, string iconKey,
        Func<string, string, CancellationToken, Task<HaMove>> move)
    {
        return new TableAction
        {
            LabelKey = labelKey, IconKey = iconKey, NeedsSelection = true,
            Run = async (row, owner) =>
            {
                var sid = row!["sid"];
                if (Value(row, "_state") == "error") throw new InvalidOperationException(UiText.T("Dc2_HaMoveInError"));

                var nodes = PlaceChoices.OnlineNodes(await api.GetNodesAsync(), except: Value(row, "node"));
                var names = (await api.Cluster.ResourcesAsync("vm")).ToLookup(SidOf, guest => Value(guest, "name"));
                string Name(string other) => names[other].FirstOrDefault() is { Length: > 0 } name ? $"{name} ({other})" : other;
                IReadOnlyList<string> together = [];
                var sent = await AppUi.SubmitFormAsync(owner, UiText.T("DcHa_MoveTitle", UiText.T(labelKey), Name(sid)),
                [
                    new FormField { Key = "node", LabelKey = "Table_Target", Kind = FormFieldKind.Choice,
                        Choices = nodes, Required = true }
                ], async values =>
                {
                    var answer = await move(sid, values["node"], CancellationToken.None);
                    if (answer.Blocking.Count > 0)
                        throw new InvalidOperationException(UiText.T("Dc2_HaMoveBlocked", string.Join(", ", answer.Blocking.Select(b =>
                            UiText.T(b.Cause == "node-affinity" ? "Dc2_HaBlockNode" : "Dc2_HaBlockApart", Name(b.Sid))))));

                    together = answer.Together;
                });
                if (sent is null) return null;

                var done = UiText.T("DcHa_MoveRequested");
                return together.Count == 0 ? done : $"{done} {UiText.T("Dc2_HaMovedTogether", string.Join(", ", together.Select(Name)))}";
            }
        };
    }

    private static async Task<string?> EditAsync(ProxmoxApiClient api, IReadOnlyDictionary<string, string>? row,
        bool rules, object? owner)
    {
        var fields = new List<FormField>();
        ChoiceSource? states = null;
        if (row is null)
        {
            fields.AddRange(await FewVotesAsync(api));
            var managed = (await api.Ha.ListResourcesAsync()).Select(r => Value(r, "sid")).ToHashSet();
            var guests = (await api.GetClusterResourcesAsync())
                .Where(g => !g.IsTemplate && !managed.Contains(SidOf(g))).OrderBy(g => g.VmId).ToList();
            fields.Add(new FormField { Key = "sid", LabelKey = "Table_Guest", Kind = FormFieldKind.Choice, Required = true,
                Choices = guests.Select(g => (SidOf(g), $"{SidOf(g)} ({g.Name}) - {g.Node}{(g.Status == "stopped" ? $" · {UiText.T("Status_Stopped")}" : "")}")).ToList(),
                Hint = UiText.T("DcHa_GuestHint") });
            states = new ChoiceSource("sid", async sid =>
            {
                var first = await NewStateAsync(api, guests.First(g => SidOf(g) == sid));
                return HaStates.OrderBy(state => state.Item1 != first).ToList();
            });
        }

        fields.AddRange(await SettingsAsync(api, row, rules, states: states));
        return await SubmitAsync(owner, row is null ? UiText.T("DcHa_AddTitle") : UiText.T("DcHa_EditTitle", row["sid"]),
            fields, values => row is null
                ? api.Ha.CreateResourceAsync(NonEmpty(values))
                : api.Ha.UpdateResourceAsync(row["sid"], UpdateForm(values), DigestGuard.Of(row)),
            row is null ? "DcHa_Added" : "DcHa_Updated", titleIsKey: false, validate: Validate);
    }

    /// <summary>넣는 창과 고치는 창이 함께 쓰는 칸.</summary>
    /// <param name="newState">새로 넣을 때의 요청 상태.</param>
    /// <param name="states">게스트를 이 창에서 고를 때 — 고른 게스트의 요청 상태를 맨 앞에 둔다. 못 읽어 비면 서버가 '시작'으로 넣으므로 꼭 고르게 한다.</param>
    private static async Task<List<FormField>> SettingsAsync(ProxmoxApiClient api, IReadOnlyDictionary<string, string>? row, bool rules,
        string newState = "started", ChoiceSource? states = null)
    {
        // 서버는 기본값인 칸을 보내지 않는다 — 빈칸이면 기본값이다
        string Initial(string key, string fallback = "") => row is not null && Value(row, key) is { Length: > 0 } value ? value : fallback;
        var fields = new List<FormField>();
        if (rules)
            fields.Add(new FormField { Key = "failback", LabelKey = "DcHa_Failback", Kind = FormFieldKind.Bool,
                Initial = Initial("failback", "1") is "0" ? "0" : "1", Hint = UiText.T("DcHa_FailbackHint") });
        else
            fields.Add(new FormField { Key = "group", LabelKey = "Table_Group", Kind = FormFieldKind.Choice,
                Initial = Initial("group"), Choices = await GroupChoicesAsync(api) });

        fields.Add(new FormField { Key = "auto-rebalance", LabelKey = "Dc2_HaRebalance", Kind = FormFieldKind.Bool,
            Initial = Initial("auto-rebalance", "1") is "0" ? "0" : "1", Hint = UiText.T("Dc2_HaRebalanceHint"),
            Requires = Rebalance(api) });
        fields.AddRange(
        [
            new FormField { Key = "max_restart", LabelKey = "Table_MaxRestart", Initial = Initial("max_restart", "1"),
                Trim = true, Hint = "0–10", Number = new NumberRange(0, MaxRetries) },
            new FormField { Key = "max_relocate", LabelKey = "Table_MaxRelocate",
                Initial = Initial("max_relocate", "1"), Trim = true, Hint = "0–10",
                Number = new NumberRange(0, MaxRetries) },
            new FormField { Key = "state", LabelKey = "DcHa_Requested", Kind = FormFieldKind.Choice, Required = true, Choices = HaStates,
                Initial = Initial("state", newState), ChoicesFrom = states },
            new FormField { Key = "_disabled", LabelKey = "Dc2_HaDisabledNotice", Kind = FormFieldKind.Notice,
                VisibleWhen = values => values["state"] == "disabled" },
            new FormField { Key = "_ignored", LabelKey = "Dc2_HaIgnoredNotice", Kind = FormFieldKind.Notice,
                VisibleWhen = values => values["state"] == "ignored" },
            new FormField { Key = "comment", LabelKey = "Table_Comment", Initial = Initial("comment") }
        ]);
        return fields;
    }

    internal static string? Validate(IReadOnlyDictionary<string, string> values)
    {
        if (values.TryGetValue("sid", out var sid) && sid.Length == 0) return UiText.T("DcHa_PickGuest");
        return new[] { "max_restart", "max_relocate" }.All(k =>
            int.TryParse(values[k], out var n) && n is >= 0 and <= MaxRetries)
            ? null
            : UiText.T("DcHa_BadRetries", MaxRetries);
    }

    /// <summary>투표가 적어 HA 가 안전하지 않으면 알린다.</summary>
    private static async Task<FormField[]> FewVotesAsync(ProxmoxApiClient api)
    {
        return await VotesAsync(api) is > 0 and < MinVotes and var votes
            ? [new FormField { Key = "_votes", LabelKey = UiText.T("Dc2_FewVotes", votes), Kind = FormFieldKind.Notice }]
            : [];
    }

    /// <summary>클러스터의 투표 수 — 못 읽으면 0.</summary>
    private static async Task<int> VotesAsync(ProxmoxApiClient api)
    {
        try
        {
            return (await api.Cluster.ConfigNodesAsync()).Sum(node => int.TryParse(Value(node, "quorum_votes"), out var votes) ? votes : 0);
        }
        catch (ProxmoxApiException)
        {
            return 0; // 안내일 뿐이라 없어도 추가할 수 있다
        }
    }

    private static async Task<IReadOnlyList<(string, string)>> GroupChoicesAsync(ProxmoxApiClient api)
    {
        var list = new List<(string, string)> { ("", "DcHa_NoGroup") };
        try
        {
            list.AddRange((await api.Ha.ListGroupsAsync()).Select(g => Value(g, "group"))
                .Where(g => g.Length > 0).Order(StringComparer.OrdinalIgnoreCase).Select(g => (g, g)));
        }
        catch (ProxmoxApiException)
        {
            // 그룹 목록을 못 읽어도(권한·버전) 그룹 없이 추가할 수 있다
        }

        return list;
    }
}
