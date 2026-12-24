using System.Net.Http;
using ProxmoxClient.Presentation.Guest;
using ProxmoxClient.Presentation.Shared;
using ProxmoxClient.Core.Api;
using ProxmoxClient.Core.Models;
using static ProxmoxClient.Presentation.Shared.ActionHelpers;
using static ProxmoxClient.Presentation.Shared.FormHelpers;

namespace ProxmoxClient.Presentation.Datacenter;

/// <summary>데이터센터 메트릭 서버(외부 모니터링으로 수치 보내기)와 알림(대상·규칙).</summary>
internal static class MonitoringTabs
{
    private static readonly IReadOnlyList<TableColumn> MetricColumns =
    [
        new() { Key = "id", HeaderKey = "Table_Name", Width = 160 },
        new() { Key = "type", HeaderKey = "Table_Type", Width = 100, Format = MetricType },
        new() { Key = "server", HeaderKey = "DcStorage_Server", Width = 0 },
        new() { Key = "port", HeaderKey = "DcRealms_Port", Width = 80 },
        new() { Key = "disable", HeaderKey = "Table_Enabled", Width = 60, Format = TableFormats.InverseFlag, Mobile = MobileColumn.Status }
    ];

    private static readonly IReadOnlyList<TableColumn> TargetColumns =
    [
        new() { Key = "name", HeaderKey = "Table_Name", Width = 180 },
        new() { Key = "type", HeaderKey = "Table_Type", Width = 100, Format = NotificationActions.TypeName, Mobile = MobileColumn.Summary },
        new() { Key = "origin", HeaderKey = "DcNotify_Origin", Width = 110, Format = NotificationActions.OriginName,
            Mobile = MobileColumn.Summary },
        new() { Key = "disable", HeaderKey = "Table_Enabled", Width = 60, Format = TableFormats.InverseFlag, Mobile = MobileColumn.Status },
        new() { Key = "comment", HeaderKey = "Table_Comment", Width = 0 }
    ];

    // ------------------------------------------------------------ 메트릭 서버

    /// <summary>
    ///     메트릭 서버(웹 UI dc/MetricServerView.js) — Graphite·InfluxDB 추가·수정. 수정은 서버 설정을 읽어
    ///     모든 칸을 채우고(토큰은 비우면 그대로), 비운 칸은 기본값으로 돌린다.
    /// </summary>
    public static TableSpec Metrics(ProxmoxApiClient api, PermissionsInfo permissions)
    {
        IReadOnlyList<TableAction> actions =
        [
            new TableAction
            {
                LabelKey = "Action_Add", IconKey = "IconPlus", Run = (_, owner) => AddMetricAsync(api, owner)
            },
            new TableAction
            {
                LabelKey = "Action_Edit", IconKey = "IconPencil", NeedsSelection = true,
                Run = (row, owner) => EditMetricAsync(api, row!["id"], owner)
            },
            DeleteAction(row => UiText.T("DcMetrics_DeleteConfirm", row["id"]),
                row => api.Metrics.DeleteAsync(row["id"]), "DcMetrics_Deleted")
        ];
        return new TableSpec(() => api.Metrics.ListAsync(), MetricColumns, "DcMetrics_Hint", actions.Needing(permissions.Missing("Sys.Modify")));
    }

    private static readonly (string, string)[] MetricTypes =
        [("influxdb", "InfluxDB"), ("graphite", "Graphite"), ("opentelemetry", "OpenTelemetry")];

    private static string MetricType(string type) => MetricTypes.FirstOrDefault(t => t.Item1 == type).Item2 ?? type;

    private static async Task<string?> AddMetricAsync(ProxmoxApiClient api, object? owner)
    {
        var picked = await AppUi.FormAsync(owner, UiText.T("DcMetrics_AddTitle"),
        [
            new FormField
            {
                Key = "type", LabelKey = "Table_Type", Kind = FormFieldKind.Choice, Initial = "influxdb",
                // OpenTelemetry 는 9.0+ — 서버가 모르는 종류는 고를 수 없게 한다
                Choices = MetricTypes.Where(t => api.Metrics.Types.Contains(t.Item1)).ToList()
            }
        ]);
        if (picked is null) return null;

        var type = picked["type"];
        return await SubmitAsync(owner, UiText.T("DcMetrics_AddTypeTitle", MetricType(type)), MetricFields(type, null), values =>
        {
            var form = NonEmpty(MetricForm(values));
            form.Remove("id");
            form["type"] = type;
            return api.Metrics.CreateAsync(values["id"], form);
        }, "DcMetrics_Added", titleIsKey: false, validate: values => MetricOtel.Validate(values));
    }

    private static async Task<string?> EditMetricAsync(ProxmoxApiClient api, string id, object? owner)
    {
        var config = await api.Metrics.GetAsync(id);
        var type = config.TryGetValue("type", out var t) ? t : "influxdb";
        return await SubmitAsync(owner, UiText.T("DcMetrics_EditTitle", id), MetricFields(type, config), values =>
        {
            var form = MetricForm(values);
            if (form.TryGetValue("token", out var token) && token.Length == 0) form.Remove("token");
            return api.Metrics.UpdateAsync(id, UpdateForm(form));
        }, "DcMetrics_Updated", titleIsKey: false, validate: values => MetricOtel.Validate(values, config));
    }

    /// <summary>종류와 고른 프로토콜에 맞는 칸만 — InfluxDB 의 조직·버킷·토큰은 HTTP(S) 에서만 쓴다.</summary>
    private static List<FormField> MetricFields(string type, IReadOnlyDictionary<string, string>? config)
    {
        string V(string key, string fallback = "") =>
            config is null ? fallback : config.TryGetValue(key, out var v) ? v : string.Empty;
        FormField Text(string key, string labelKey, bool required = false, string fallback = "",
            Func<IReadOnlyDictionary<string, string>, bool>? when = null, bool adv = false) =>
            new() { Key = key, LabelKey = labelKey, Required = required, Initial = V(key, fallback), VisibleWhen = when,
                Advanced = adv };
        FormField Number(string key, string labelKey, NumberRange range, string hintKey,
            Func<IReadOnlyDictionary<string, string>, bool> when) =>
            new() { Key = key, LabelKey = labelKey, Initial = V(key), Number = range, Hint = UiText.T(hintKey),
                VisibleWhen = when, Advanced = true };

        var fields = new List<FormField>();
        if (config is null) fields.Add(Text("id", "Table_Name", true));
        fields.AddRange(
        [
            Text("server", "DcStorage_Server", true),
            new FormField { Key = "port", LabelKey = "DcRealms_Port", Required = true, Number = new NumberRange(1, 65535),
                Initial = V("port", type switch { "graphite" => "2003", "opentelemetry" => "4318", _ => "8089" }) },
            new FormField { Key = "enable", LabelKey = "Table_Enabled", Kind = FormFieldKind.Bool,
                Initial = V("disable") is "1" ? "0" : "1" }
        ]);
        if (type == "opentelemetry")
            return [..fields, ..MetricOtel.Fields(config)];
        if (type is not ("graphite" or "influxdb"))
            return fields; // 이 앱이 모르는 유형 — 모르는 칸을 보내 거절당하지 않게 공통 칸만 고친다

        var protocolKey = type == "graphite" ? "proto" : "influxdbproto";
        bool IsUdp(IReadOnlyDictionary<string, string> values) => values[protocolKey] == "udp";
        bool IsNotUdp(IReadOnlyDictionary<string, string> values) => !IsUdp(values);
        fields.Add(new FormField { Key = protocolKey, LabelKey = "DcMetrics_Protocol", Kind = FormFieldKind.Choice,
            Initial = V(protocolKey) is { Length: > 0 } protocol ? protocol : "udp",
            Choices = type == "graphite" ? [("udp", "UDP"), ("tcp", "TCP")] : [("udp", "UDP"), ("http", "HTTP"), ("https", "HTTPS")] });
        if (type == "graphite")
            fields.Add(Text("path", "DcMetrics_Path", fallback: "proxmox"));
        else
            fields.AddRange(
            [
                Text("organization", "DcMetrics_Organization", when: IsNotUdp),
                Text("bucket", "DcMetrics_Bucket", when: IsNotUdp),
                new FormField { Key = "token", LabelKey = "DcMetrics_Token", Kind = FormFieldKind.Password, VisibleWhen = IsNotUdp,
                    Hint = config is null ? null : UiText.T("StorageHint_KeepSecret") },
                Text("api-path-prefix", "DcMetrics_ApiPrefix", when: IsNotUdp, adv: true),
                Number("max-body-size", "DcMetrics_MaxBody", new NumberRange(1), "DcMetrics_MaxBodyHint", IsNotUdp),
                new FormField { Key = "verify-certificate", LabelKey = "DcRealms_Verify", Kind = FormFieldKind.Bool,
                    Initial = V("verify-certificate", "1") is "0" ? "0" : "1", Advanced = true,
                    VisibleWhen = values => values["influxdbproto"] == "https" }
            ]);

        fields.Add(Number("mtu", "NodeNetwork_Mtu", new NumberRange(512, 65536), "DcMetrics_MtuHint", IsUdp));
        fields.Add(Number("timeout", "DcMetrics_Timeout", new NumberRange(0), "DcMetrics_TimeoutHint", IsNotUdp));
        return fields;
    }

    internal static Dictionary<string, string> MetricForm(IReadOnlyDictionary<string, string> values)
    {
        var form = values.Where(kv => kv.Key != "enable")
            .ToDictionary(kv => kv.Key, kv => kv.Value, StringComparer.Ordinal);
        form["disable"] = values["enable"] == "1" ? "0" : "1";
        // 숨은 확인 칸은 '끔'으로 온다 — 나중에 HTTPS 로 바꿨을 때 인증서를 확인하지 않는 일이 없게 기본값(확인)으로 둔다
        if (form.ContainsKey("verify-certificate") && form["influxdbproto"] != "https") form["verify-certificate"] = string.Empty;
        return MetricOtel.Encode(form);
    }

    // ------------------------------------------------------------ 알림

    public static SubTabsSpec Notifications(ProxmoxApiClient api, PermissionsInfo permissions)
    {
        return new SubTabsSpec(
        [
            ("DcNotify_TargetsTab", () => new TableSpec(() => api.Notifications.ListTargetsAsync(),
                TargetColumns, "DcNotify_TargetsHint", NotificationActions.Targets(api, permissions))),
            ("DcNotify_MatchersTab", () => NotificationMatchers.Table(api, permissions.Missing("Mapping.Modify")))
        ]);
    }
}
