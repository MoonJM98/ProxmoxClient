using System.Globalization;
using System.Text.Json;
using ProxmoxClient.Core.Api;
using ProxmoxClient.Core.Api.Domains;
using ProxmoxClient.Presentation.Shared;
using static ProxmoxClient.Presentation.Shared.ActionHelpers;
using static ProxmoxClient.Presentation.Shared.FormHelpers;
using Row = System.Collections.Generic.IReadOnlyDictionary<string, string>;

namespace ProxmoxClient.Presentation.Node;

/// <summary>노드 Ceph 의 OSD 탭 — 목록과 만들기·넣기·빼기·스크럽·시작·중지·삭제, 자세한 정보.</summary>
internal static class CephOsds
{
    private static readonly IReadOnlyList<TableColumn> Columns =
    [
        new() { Key = "name", HeaderKey = "Table_Name", Width = 60 },
        new() { Key = "host", HeaderKey = "Table_Node", Width = 60, Mobile = MobileColumn.Summary },
        new() { Key = "_state", HeaderKey = "Table_State", Width = 70, Mobile = MobileColumn.Status },
        new() { Key = "in", HeaderKey = "CephTab_In", Width = 50, Format = TableFormats.Flag },
        new() { Key = "_class", HeaderKey = "CephTab_Class", Width = 60, Mobile = MobileColumn.Summary },
        new() { Key = "total_space", HeaderKey = "Table_Size", Width = 80, Format = TableFormats.Bytes, Mobile = MobileColumn.Summary },
        new() { Key = "_used", HeaderKey = "CephTab_UsedPercent", Width = 80, Format = TableFormats.Percent, Mobile = MobileColumn.Summary,
            MobileText = CardText.Named("_used", "NodeDisks_Used", TableFormats.Percent) },
        new() { Key = "pgs", HeaderKey = "CephTab_PgNum", Width = 50 },
        new() { Key = "_latency", HeaderKey = "St_OsdLatency", Width = 70 },
        new() { Key = "_weight", HeaderKey = "St_OsdWeight", Width = 70 },
        new() { Key = "ceph_version_short", HeaderKey = "CephTab_Version", Width = 0 }
    ];

    public static TableSpec Create(ProxmoxApiClient api, string node, bool canEdit)
    {
        return new TableSpec(async () => (await CephTabs.Guard(() => api.GetCephOsdsAsync(node))).Select(Shown).ToList(),
            Columns, "CephTab_OsdHint", canEdit
                ?
                [
                    ..CephManage.OsdLifecycle(api, node), ..Commands(api, node),
                    ..CephExtras.DaemonControls(api, node, row => $"osd.{Value(row, "id")}", row => IsUp(row)),
                    Details(api, node), CephRestart.NodeOsds(api, node)
                ]
                : [Details(api, node)]) { IsLive = true };
    }

    internal static bool IsUp(Row osd) => Value(osd, "status") == "up";

    internal static bool IsIn(Row osd) => Value(osd, "in") != "0";

    /// <summary>목록에 보일 값 — 떠 있어도 빠져 있으면(in=0) 데이터를 담지 않으므로 상태는 'out'.</summary>
    internal static Row Shown(Row osd)
    {
        string[] apart = [Label("DB", "dbdev"), Label("WAL", "waldev")]; // 따로 둔 장치가 있을 때만
        var used = Number(osd, "percent_used") / 100;
        return new Dictionary<string, string>(osd)
        {
            ["_state"] = IsUp(osd) && !IsIn(osd) ? "out" : Value(osd, "status"),
            ["_class"] = string.Join(" · ", apart.Prepend(Value(osd, "device_class")).Where(text => text.Length > 0)),
            ["_used"] = used?.ToString(CultureInfo.InvariantCulture) ?? string.Empty,
            ["_latency"] = Latency(Value(osd, "apply_latency_ms"), Value(osd, "commit_latency_ms")),
            ["_weight"] = Weight(Number(osd, "crush_weight"), Number(osd, "reweight"))
        };

        string Label(string name, string key) => Value(osd, key) is { Length: > 0 } device ? $"{name} {device}" : string.Empty;
    }

    /// <summary>적용과 커밋이 다를 때만 둘 다 — "3 ms", "3 / 5 ms".</summary>
    private static string Latency(string apply, string commit)
    {
        if (apply.Length == 0 || commit.Length == 0) return string.Empty;
        return apply == commit ? $"{apply} ms" : $"{apply} / {commit} ms";
    }

    /// <summary>재가중치는 바꿨을 때(1 이 아닐 때)만 — 빠진 OSD 의 0 은 상태가 이미 말해 준다.</summary>
    private static string Weight(double? weight, double? reweight)
    {
        if (weight is null) return string.Empty;
        var text = weight.Value.ToString("0.00", CultureInfo.CurrentCulture);
        return reweight is null or 0 or >= 1 ? text
            : $"{text} ({UiText.T("St_OsdReweight", reweight.Value.ToString("0.00", CultureInfo.CurrentCulture))})";
    }

    private static double? Number(Row row, string key)
    {
        return double.TryParse(Value(row, key), NumberStyles.Float, CultureInfo.InvariantCulture, out var number) ? number : null;
    }

    /// <summary>넣기(in)·빼기(out)·스크럽 — 빼면 데이터가 다른 OSD 로 옮겨지기 시작한다.</summary>
    private static IReadOnlyList<TableAction> Commands(ProxmoxApiClient api, string node)
    {
        return
        [
            Command("CephTab_OsdIn", "IconPlay", "in", null, row => !IsIn(row)),
            Command("CephTab_OsdOut", "IconSquare", "out", "CephTab_OsdOutConfirm", IsIn),
            Command("CephTab_Scrub", "IconRefresh", "scrub", null, IsUp),
            Command("St_DeepScrub", "IconRefresh", "scrub", "St_DeepScrubConfirm", IsUp, deep: true)
        ];

        TableAction Command(string labelKey, string iconKey, string verb, string? confirmKey, Func<Row, bool> applies, bool deep = false)
        {
            return new TableAction
            {
                LabelKey = labelKey, IconKey = iconKey, NeedsSelection = true, AppliesTo = applies,
                Confirm = confirmKey is null ? null : row => UiText.T(confirmKey, Value(row!, "name")),
                Run = async (row, _) =>
                {
                    await api.Ceph.OsdCommandAsync(node, Value(row!, "id"), verb, deep);
                    return UiText.T("CephTab_OsdDone", Value(row!, "name"));
                }
            };
        }
    }

    private static TableAction Details(ProxmoxApiClient api, string node)
    {
        return new TableAction
        {
            LabelKey = "CephOsd_Details", IconKey = "IconList", NeedsSelection = true, IsDefault = true,
            Requires = api.Ceph.Feature(nameof(CephApi.OsdMetadataJsonAsync)),
            Run = (row, owner) =>
            {
                var (host, id) = (CephManage.HostOf(row!, node), Value(row!, "id"));
                return Task.FromResult(AppUi.ShowView(owner, UiText.T("CephOsd_DetailsTitle", Value(row!, "name")),
                    new CardsSpec(() => DetailsAsync(api, host, id)) { Raw = () => api.Ceph.OsdMetadataJsonAsync(host, id) }));
            }
        };
    }

    private static async Task<IReadOnlyList<InfoCard>> DetailsAsync(ProxmoxApiClient api, string host, string id)
    {
        using var metadata = JsonDocument.Parse(await api.Ceph.OsdMetadataJsonAsync(host, id));
        var osd = metadata.RootElement.TryGetProperty("osd", out var general) ? general : default;
        List<InfoCard> cards =
        [
            new("St_OsdGeneral",
            [
                ("CephTab_Version", Text(osd, "version")), ("Table_Node", Text(osd, "hostname")),
                ("St_OsdStore", Text(osd, "osd_objectstore")),
                ("CephTab_Encrypted", Text(osd, "encrypted") switch
                {
                    "" => string.Empty, // 9.1.18 보다 낮은 서버는 알려 주지 않는다
                    "1" or "true" => UiText.T("GuestOptions_Yes"),
                    _ => UiText.T("GuestOptions_No")
                }),
                ("St_OsdMemory", TableFormats.Bytes(Text(osd, "mem_usage"))), ("PID", Text(osd, "pid")),
                ("Table_Path", Text(osd, "osd_data"))
            ]),
            new("St_OsdNetwork",
            [
                ("St_OsdFront", Addresses(Text(osd, "front_addr"))), ("St_OsdBack", Addresses(Text(osd, "back_addr"))),
                ("St_OsdHeartbeatFront", Addresses(Text(osd, "hb_front_addr"))),
                ("St_OsdHeartbeatBack", Addresses(Text(osd, "hb_back_addr")))
            ])
        ];
        if (metadata.RootElement.TryGetProperty("devices", out var devices) && devices.ValueKind == JsonValueKind.Array)
            cards.AddRange(await Task.WhenAll(devices.EnumerateArray().Select(device => DeviceAsync(api, host, id, device))));
        return cards;
    }

    /// <summary>장치 하나(block·db·wal)와 그 LVM 볼륨 — 볼륨 정보를 못 읽으면 그 까닭을 적는다.</summary>
    private static async Task<InfoCard> DeviceAsync(ProxmoxApiClient api, string host, string id, JsonElement device)
    {
        var kind = Text(device, "device");
        List<(string, string)> lines =
        [
            ("Table_Device", Text(device, "physical_device")), ("Table_Size", TableFormats.Bytes(Text(device, "size"))),
            ("CephTab_Class", Text(device, "type"))
        ];
        try
        {
            var volume = await api.Ceph.OsdLvInfoAsync(host, id, kind);
            lines.AddRange([("St_LvName", Value(volume, "lv_name")), ("DcStorage_VolumeGroup", Value(volume, "vg_name")),
                ("Table_Path", Value(volume, "lv_path")), ("BackupList_Created", Value(volume, "creation_time"))]);
        }
        catch (ProxmoxApiException ex)
        {
            lines.Add(("St_LvName", ex.Message));
        }

        return new InfoCard(kind switch { "block" => "St_OsdBlock", "db" => "St_OsdDb", "wal" => "St_OsdWal", _ => kind }, lines);
    }

    /// <summary>"[v2:10.0.0.1:6802/123,v1:10.0.0.1:6803/123]" → 한 줄에 하나씩.</summary>
    private static string Addresses(string raw) => raw.Trim('[', ']').Replace(",v", "\nv", StringComparison.Ordinal);

    private static string Text(JsonElement element, string key)
    {
        return element.ValueKind == JsonValueKind.Object && element.TryGetProperty(key, out var value) ? value.ToString() : string.Empty;
    }
}
