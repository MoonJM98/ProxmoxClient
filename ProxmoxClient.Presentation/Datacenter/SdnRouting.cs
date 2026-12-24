using ProxmoxClient.Presentation.Guest;
using ProxmoxClient.Presentation.Guest.Tabs;
using ProxmoxClient.Presentation.Shared;
using ProxmoxClient.Core.Api;
using ProxmoxClient.Core.Api.Domains;
using ProxmoxClient.Core.Models;
using static ProxmoxClient.Presentation.Shared.ActionHelpers;
using static ProxmoxClient.Presentation.Shared.FormHelpers;
using Row = System.Collections.Generic.IReadOnlyDictionary<string, string>;

namespace ProxmoxClient.Presentation.Datacenter;

/// <summary>
///     SDN 라우팅 정책(9.1+) — 접두사 목록(항목: 순서·허용/거부·접두사·ge·le)과 라우트 맵 항목(조건·설정 줄).
///     바꾼 뒤 SDN 을 적용해야 노드에 반영된다.
/// </summary>
internal static class SdnRouting
{
    private static readonly IReadOnlyList<TableColumn> ListColumns =
    [
        new() { Key = "id", HeaderKey = "Table_Name", Width = 0 },
        ..SdnPending.StateColumns
    ];

    private static readonly IReadOnlyList<TableColumn> EntryColumns =
    [
        new() { Key = "seq", HeaderKey = "SdnRoute_Seq", Width = 70 },
        new() { Key = "action", HeaderKey = "FirewallWindow_08", Width = 80 },
        new() { Key = "prefix", HeaderKey = "SdnRoute_Prefix", Width = 0, Mobile = MobileColumn.Title },
        new() { Key = "ge", HeaderKey = "SdnRoute_Ge", Width = 60 },
        new() { Key = "le", HeaderKey = "SdnRoute_Le", Width = 60 }
    ];

    private static readonly IReadOnlyList<TableColumn> MapColumns =
    [
        new() { Key = "route-map-id", HeaderKey = "Table_Name", Width = 120 },
        new() { Key = "order", HeaderKey = "SdnRoute_Seq", Width = 70 },
        new() { Key = "action", HeaderKey = "FirewallWindow_08", Width = 80 },
        new() { Key = "match", HeaderKey = "SdnRoute_Match", Width = 0 },
        new() { Key = "set", HeaderKey = "SdnRoute_Set", Width = 200 },
        ..SdnPending.StateColumns
    ];

    private static readonly (string, string)[] Actions = [("permit", "permit"), ("deny", "deny")];

    private static readonly string[] MatchKeys =
    [
        "route-type", "vni", "ip-address-prefix-list", "ip6-address-prefix-list", "ip-next-hop-prefix-list", "ip6-next-hop-prefix-list",
        "ip-next-hop-address", "ip6-next-hop-address", "metric", "local-preference", "peer", "tag"
    ];

    /// <summary>값 없이 이름만 적는 설정.</summary>
    private static readonly string[] BareKeys =
        ["ip-next-hop-peer-address", "ip-next-hop-unchanged", "ip6-next-hop-peer-address", "ip6-next-hop-prefer-global"];

    private static readonly string[] SetKeys = ["ip-next-hop", "ip6-next-hop", ..BareKeys, "local-preference", "metric", "weight", "tag", "src"];

    private static readonly (string, string)[] ExitActions =
        [("", "StorageField_Default"), ("on-match-next", "on-match-next"), ("on-match-goto", "on-match-goto"), ("continue", "continue")];

    public static SubTabSpec Tab(ProxmoxApiClient api, string? lacking)
    {
        TableSpec Table(Func<Task<IReadOnlyList<Row>>> load, IReadOnlyList<TableColumn> columns, string hintKey,
            IReadOnlyList<TableAction> actions) =>
            new(() => SdnPending.RowsAsync(load()), columns, hintKey, SdnPending.Editable(actions))
            {
                Banner = SdnPending.Banner(api, lacking)
            };

        return new SubTabSpec("SdnRoute_Tab", () => new SubTabsSpec(
            [
                ("SdnRoute_PrefixLists", () => Table(() => api.SdnRouting.ListPrefixListsAsync(), ListColumns,
                    "SdnRoute_PrefixListsHint", PrefixListActions(api, lacking))),
                ("SdnRoute_RouteMaps", () => Table(() => api.SdnRouting.ListRouteMapEntriesAsync(), MapColumns,
                    "SdnRoute_RouteMapsHint", RouteMapActions(api).Needing(lacking)))
            ]),
            api.SdnRouting.Feature(nameof(SdnRoutingApi.ListPrefixListsAsync)));
    }

    // ------------------------------------------------------------ 접두사 목록

    private static IReadOnlyList<TableAction> PrefixListActions(ProxmoxApiClient api, string? lacking)
    {
        var entries = new TableAction
        {
            LabelKey = "SdnRoute_Entries", IconKey = "IconList", NeedsSelection = true, IsDefault = true,
            Run = (row, owner) =>
            {
                var id = row!["id"];
                return Task.FromResult(AppUi.ShowView(owner, UiText.T("SdnRoute_EntriesTitle", id),
                    new TableSpec(() => api.SdnRouting.ListPrefixEntriesAsync(id), EntryColumns,
                        "SdnRoute_EntriesHint", EntryActions(api, id).Needing(lacking)) { Banner = SdnPending.Banner(api, lacking) }));
            }
        };
        return
        [
            new TableAction
            {
                LabelKey = "Action_Add", IconKey = "IconPlus", Lacks = _ => lacking,
                Run = (_, owner) => SubmitAsync(owner, "SdnRoute_AddList",
                    [new FormField { Key = "id", LabelKey = "Table_Name", Required = true, Trim = true }],
                    async values =>
                    {
                        await api.SdnRouting.CreatePrefixListAsync(values["id"]);
                        return string.Empty;
                    }, "SdnRoute_Saved")
            },
            entries,
            DeleteAction(row => UiText.T("SdnRoute_DeleteListConfirm", row["id"]),
                row => api.SdnRouting.DeletePrefixListAsync(row["id"]), "SdnRoute_Deleted") with { Lacks = _ => lacking }
        ];
    }

    private static IReadOnlyList<TableAction> EntryActions(ProxmoxApiClient api, string id)
    {
        return
        [
            new TableAction
            {
                LabelKey = "Action_Add", IconKey = "IconPlus", Run = (_, owner) => EditEntryAsync(api, id, null, owner)
            },
            new TableAction
            {
                LabelKey = "Action_Edit", IconKey = "IconPencil", NeedsSelection = true,
                Run = (row, owner) => EditEntryAsync(api, id, row, owner)
            },
            DeleteAction(row => UiText.T("SdnRoute_DeleteEntryConfirm", Value(row, "seq")),
                row => api.SdnRouting.DeletePrefixEntryAsync(id, Value(row, "seq")), "SdnRoute_Deleted")
        ];
    }

    private static Task<string?> EditEntryAsync(ProxmoxApiClient api, string id,
        Row? row, object? owner)
    {
        string V(string key) => row is null ? string.Empty : Value(row, key);
        var fields = new List<FormField>();
        if (row is null)
            fields.Add(new FormField { Key = "seq", LabelKey = "SdnRoute_Seq", Trim = true,
                Hint = UiText.T("SdnRoute_SeqHint"), Number = new NumberRange(1, uint.MaxValue) });
        return SubmitAsync(owner, row is null ? UiText.T("SdnRoute_AddEntry") : UiText.T("SdnRoute_EditEntry", V("seq")),
        [
            ..fields,
            new FormField { Key = "action", LabelKey = "FirewallWindow_08", Kind = FormFieldKind.Choice,
                Choices = Actions, Initial = row is null ? "permit" : V("action") },
            new FormField { Key = "prefix", LabelKey = "SdnRoute_Prefix", Initial = V("prefix"), Required = true,
                Trim = true, Hint = UiText.T("SdnRoute_PrefixHint") },
            new FormField { Key = "ge", LabelKey = "SdnRoute_Ge", Initial = V("ge"), Trim = true, Advanced = true,
                Number = new NumberRange(0, 128) },
            new FormField { Key = "le", LabelKey = "SdnRoute_Le", Initial = V("le"), Trim = true, Advanced = true,
                Number = new NumberRange(0, 128) }
        ], async values =>
        {
            if (row is null) await api.SdnRouting.CreatePrefixEntryAsync(id, NonEmpty(values));
            else await api.SdnRouting.UpdatePrefixEntryAsync(id, V("seq"), UpdateForm(values), DigestGuard.Of(row));
            return string.Empty;
        }, "SdnRoute_Saved", titleIsKey: false);
    }

    // ------------------------------------------------------------ 라우트 맵

    private static IReadOnlyList<TableAction> RouteMapActions(ProxmoxApiClient api)
    {
        return
        [
            new TableAction
            {
                LabelKey = "Action_Add", IconKey = "IconPlus", Run = (_, owner) => EditMapAsync(api, null, owner)
            },
            new TableAction
            {
                LabelKey = "Action_Edit", IconKey = "IconPencil", NeedsSelection = true,
                Run = (row, owner) => EditMapAsync(api, row, owner)
            },
            DeleteAction(row => UiText.T("SdnRoute_DeleteMapConfirm", Value(row, "route-map-id"), Value(row, "order")),
                row => api.SdnRouting.DeleteRouteMapEntryAsync(Value(row, "route-map-id"), Value(row, "order")),
                "SdnRoute_Deleted")
        ];
    }

    private static Task<string?> EditMapAsync(ProxmoxApiClient api, Row? row,
        object? owner)
    {
        string V(string key) => row is null ? string.Empty : Value(row, key);
        var exit = PropertyString.Parse(V("exit-action"));
        var fields = new List<FormField>();
        if (row is null)
            fields.AddRange(
            [
                new FormField { Key = "route-map-id", LabelKey = "Table_Name", Required = true, Trim = true },
                new FormField { Key = "order", LabelKey = "SdnRoute_Seq", Required = true, Trim = true,
                    Number = new NumberRange(0, 65535) }
            ]);
        fields.AddRange(
        [
            new FormField { Key = "action", LabelKey = "FirewallWindow_08", Kind = FormFieldKind.Choice,
                Choices = Actions, Initial = row is null ? "permit" : V("action") },
            PickRule("match", "Dc2_RoutePickMatch", MatchKeys),
            new FormField { Key = "match", LabelKey = "SdnRoute_Match", Kind = FormFieldKind.Multiline, Check = LinePicker.MissingValue,
                CanLoadFile = false, Initial = Lines(V("match")), Hint = UiText.T("SdnRoute_MatchHint") },
            PickRule("set", "Dc2_RoutePickSet", SetKeys),
            new FormField { Key = "set", LabelKey = "SdnRoute_Set", Kind = FormFieldKind.Multiline, Check = LinePicker.MissingValue,
                CanLoadFile = false, Initial = Lines(V("set")), Hint = UiText.T("SdnRoute_SetHint") },
            new FormField { Key = "call", LabelKey = "SdnRoute_Call", Initial = V("call"), Trim = true,
                Advanced = true },
            new FormField { Key = "exit-action", LabelKey = "SdnRoute_ExitAction", Kind = FormFieldKind.Choice, Choices = ExitActions,
                Initial = exit.Get("key"), Advanced = true },
            new FormField { Key = "_target", LabelKey = "Dc2_RouteTarget", Initial = exit.Get("value"), Advanced = true,
                Number = new NumberRange(0, 65535), VisibleWhen = values => values["exit-action"] is not ("" or "on-match-next") }
        ]);

        return SubmitAsync(owner, row is null
            ? UiText.T("SdnRoute_AddMap")
            : UiText.T("SdnRoute_EditMap", V("route-map-id"), V("order")), fields, async values =>
        {
            var match = LinePicker.Lines(values["match"]);
            var set = LinePicker.Lines(values["set"]);
            var form = values.Where(kv => kv.Key is not ("match" or "set") && !kv.Key.StartsWith('_'))
                .ToDictionary(kv => kv.Key, kv => kv.Value, StringComparer.Ordinal);
            form["exit-action"] = PropertyString.Empty.With("key", values["exit-action"]).With("value", values["_target"]).Format();
            if (row is null)
            {
                await api.SdnRouting.CreateRouteMapEntryAsync(NonEmpty(form), match, set);
                return string.Empty;
            }

            // 비운 칸은 서버 기본값으로(match·set 을 모두 지웠으면 그것도)
            var delete = form.Where(kv => kv.Value.Length == 0).Select(kv => kv.Key)
                .Concat(match.Count == 0 ? ["match"] : Array.Empty<string>())
                .Concat(set.Count == 0 ? ["set"] : Array.Empty<string>())
                .ToList();
            await api.SdnRouting.UpdateRouteMapEntryAsync(V("route-map-id"), V("order"), NonEmpty(form), match,
                set, delete, DigestGuard.Of(row));
            return string.Empty;
        }, "SdnRoute_Saved", titleIsKey: false, validate: values => values["exit-action"] == "on-match-goto" && values["_target"].Length == 0
            ? UiText.T("FormDialog_Required", UiText.T("Dc2_RouteTarget"))
            : null);
    }

    private static FormField PickRule(string target, string labelKey, string[] keys) =>
        LinePicker.Create(target, labelKey, "Dc2_RoutePickHint", (_, key) => BareKeys.Contains(key) ? $"key={key}" : $"key={key},value=",
            [("", "FormDialog_Pick"), .. keys.Select(key => (key, key))]);

    /// <summary>서버가 쉼표로 이어 준 목록 값을 줄마다 하나로 — 항목 안의 쉼표(key=…,value=…)는 key= 로 나눈다.</summary>
    private static string Lines(string joined)
    {
        return string.Join('\n', joined.Split(", key=").Select((part, i) => i == 0 ? part : "key=" + part));
    }
}
