using System.Text;
using ProxmoxClient.Core.Api;
using ProxmoxClient.Core.Models;
using ProxmoxClient.Presentation.Guest;
using ProxmoxClient.Presentation.Guest.Tabs;
using ProxmoxClient.Presentation.Shared;
using static ProxmoxClient.Presentation.Shared.ActionHelpers;
using static ProxmoxClient.Presentation.Shared.FormHelpers;

namespace ProxmoxClient.Presentation.Datacenter;

/// <summary>
///     알림 대상(Sendmail·SMTP·Gotify·Webhook) 추가·수정 — 웹 UI 의 proxmox-widget-toolkit Endpoint*Edit 와 같은 칸.
///     서버는 비밀(암호·토큰·Webhook 비밀 값)을 다시 주지 않는다. 비우면 그대로 둔다.
/// </summary>
internal static class NotificationActions
{
    private static readonly IReadOnlyList<(string, string)> TargetTypes =
        [("sendmail", "Mb_MailSendmail"), ("smtp", "Mb_MailSmtp"), ("gotify", "Gotify"), ("webhook", "Webhook")];

    public static IReadOnlyList<TableAction> Targets(ProxmoxApiClient api, PermissionsInfo permissions)
    {
        var lacking = permissions.MissingForNotificationTargets;
        return
        [
            new TableAction
            {
                LabelKey = "DcNotify_Test", IconKey = "IconCheck", NeedsSelection = true,
                Run = async (row, _) =>
                {
                    await api.Notifications.TestTargetAsync(row!["name"]);
                    return UiText.T("DcNotify_TestSent", row["name"]);
                }
            },
            new TableAction
            {
                LabelKey = "Action_Add", IconKey = "IconPlus", Lacks = _ => lacking, Run = (_, owner) => AddTargetAsync(api, owner)
            },
            new TableAction
            {
                LabelKey = "Action_Edit", IconKey = "IconPencil", NeedsSelection = true, Lacks = _ => lacking,
                Run = (row, owner) => EditTargetAsync(api, row!, owner)
            },
            .. RemoveActions(row => api.Notifications.DeleteEndpointAsync(row["type"], row["name"])).Needing(permissions.Missing("Mapping.Modify"))
        ];
    }

    /// <summary>직접 만든 것은 지우고, 고친 기본 제공 항목은 되돌린다 — 서버에는 같은 요청이고, 손대지 않은 기본 제공 항목은 서버가 막는다.</summary>
    public static IReadOnlyList<TableAction> RemoveActions(Func<IReadOnlyDictionary<string, string>, Task<string>> delete)
    {
        return
        [
            new TableAction
            {
                LabelKey = "Dc2_ResetBuiltIn", IconKey = "IconUndo", NeedsSelection = true, IsDanger = true,
                AppliesTo = row => Value(row, "origin") == "modified-builtin", BlockedKey = "Dc2_ResetOnlyModified",
                Confirm = row => UiText.T("Dc2_ResetConfirm", row!["name"]),
                Run = async (row, _) =>
                {
                    await delete(row!);
                    return UiText.T("Dc2_ResetDone");
                }
            },
            DeleteAction(row => UiText.T("DcNotify_DeleteConfirm", row["name"]), delete, "DcNotify_Deleted",
                row => !Value(row, "origin").EndsWith("builtin", StringComparison.Ordinal), "DcNotify_BuiltIn")
        ];
    }

    public static string TypeName(string type)
    {
        return TargetTypes.FirstOrDefault(t => t.Item1 == type) is { Item2: { } label } ? UiText.T(label) : type;
    }

    public static string OriginName(string origin)
    {
        return origin is "user-created" or "builtin" or "modified-builtin" ? UiText.T("Dc2_Origin_" + origin) : origin;
    }

    private static async Task<string?> AddTargetAsync(ProxmoxApiClient api, object? owner)
    {
        var picked = await AppUi.FormAsync(owner, UiText.T("DcNotify_AddTarget"),
        [
            new FormField
            {
                Key = "type", LabelKey = "Table_Type", Kind = FormFieldKind.Choice, Initial = "sendmail",
                // webhook 은 8.2+ — 서버가 모르는 종류는 고를 수 없게 한다
                Choices = TargetTypes.Where(t => api.Notifications.EndpointTypes.Contains(t.Item1)).ToList()
            }
        ]);
        if (picked is null) return null;

        var type = picked["type"];
        var users = await UsersAsync(api, type);
        return await SubmitAsync(owner, UiText.T("DcNotify_AddTypeTitle", TypeName(type)), TargetFields(type, null, users),
            values => api.Notifications.CreateEndpointAsync(type, NonEmpty(TargetForm(type, values))),
            "DcNotify_Added", titleIsKey: false,
            validate: v => ValidateTarget(type, v, string.Empty));
    }

    private static async Task<string?> EditTargetAsync(ProxmoxApiClient api, IReadOnlyDictionary<string, string> row,
        object? owner)
    {
        var type = Value(row, "type");
        var config = await api.Notifications.GetEndpointAsync(type, row["name"]);
        var users = await UsersAsync(api, type);
        var secrets = Webhook.DecodeLines(Value(config, "secret"));
        return await SubmitAsync(owner, UiText.T("DcNotify_EditTarget", row["name"]), TargetFields(type, config, users),
            values =>
            {
                var form = TargetForm(type, values);
                foreach (var secret in new[] { "password", "token" })
                    if (form.TryGetValue(secret, out var v) && v.Length == 0) form.Remove(secret);
                if (values.GetValueOrDefault("secrets") == secrets) form.Remove("secret");
                return api.Notifications.UpdateEndpointAsync(type, row["name"], UpdateForm(form), DigestGuard.Of(config));
            }, "DcNotify_Updated", titleIsKey: false, validate: v => ValidateTarget(type, v, secrets));
    }

    /// <summary>메일을 받을 수 있는 사용자 — 읽을 수 없으면 null 이고, 그때는 글자로 적는다.</summary>
    private static async Task<IReadOnlyList<(string, string)>?> UsersAsync(ProxmoxApiClient api, string type)
    {
        if (type is not ("sendmail" or "smtp")) return null;

        try
        {
            return (await api.Users.ListAsync()).Select(user => (user["userid"],
                $"{user["userid"]} - {(Value(user, "email") is { Length: > 0 } mail ? mail : UiText.T("Dc2_NoMailAddress"))}")).ToList();
        }
        catch (ProxmoxApiException ex)
        {
            PresentationLog.Warn($"[알림] 사용자 목록을 읽지 못함: {ex.Message}");
            return null;
        }
    }

    private static List<FormField> TargetFields(string type, IReadOnlyDictionary<string, string>? config,
        IReadOnlyList<(string, string)>? users)
    {
        var isCreate = config is null;
        string V(string key, string fallback = "") =>
            config is null ? fallback : config.TryGetValue(key, out var v) ? v : string.Empty;
        FormField Text(string key, string labelKey, bool required = false, string? hint = null) =>
            new() { Key = key, LabelKey = labelKey, Required = required, Initial = V(key), Trim = true,
                Hint = hint is null ? null : UiText.T(hint) };
        FormField Lines(string key, string labelKey, string initial, string hint) =>
            new() { Key = key, LabelKey = labelKey, Kind = FormFieldKind.Multiline, CanLoadFile = false, Initial = initial,
                Hint = UiText.T(hint) };
        FormField Secret(string key, string labelKey, bool required = false) =>
            new() { Key = key, LabelKey = labelKey, Kind = FormFieldKind.Password, Required = required && isCreate,
                Hint = isCreate ? null : UiText.T("StorageHint_KeepSecret") };

        var fields = new List<FormField>();
        if (isCreate) fields.Add(new FormField { Key = "name", LabelKey = "Table_Name", Required = true, Trim = true });
        fields.Add(new FormField { Key = "enable", LabelKey = "Table_Enabled", Kind = FormFieldKind.Bool,
            Initial = V("disable") is "1" ? "0" : "1" });
        switch (type)
        {
            case "gotify":
                fields.AddRange([Text("server", "DcStorage_Server", true, "DcNotify_UrlHint"),
                    Secret("token", "DcMetrics_Token", true)]);
                break;
            case "webhook":
                fields.AddRange(
                [
                    new FormField { Key = "method", LabelKey = "DcNotify_Method", Kind = FormFieldKind.Choice,
                        Initial = V("method", "post"), Choices = [("post", "POST"), ("put", "PUT"), ("get", "GET")] },
                    Text("url", "StorageDownload_Url", true, "DcNotify_UrlHint"),
                    Lines("headers", "DcNotify_Headers", Webhook.DecodeLines(V("header")), "DcNotify_HeadersHint"),
                    Lines("body-text", "DcNotify_Body", Webhook.Decode(V("body")), "DcNotify_BodyHint"),
                    Lines("secrets", "Dc2_Secrets", Webhook.DecodeLines(V("secret")),
                        isCreate ? "Dc2_SecretsHint" : "Dc2_SecretsEditHint")
                ]);
                break;
            case "smtp":
                fields.AddRange(
                [
                    Text("server", "DcStorage_Server", true),
                    new FormField { Key = "mode", LabelKey = "DcRealms_Mode", Kind = FormFieldKind.Choice,
                        Initial = V("mode", "tls"),
                        Choices = [("tls", "TLS"), ("starttls", "STARTTLS"), ("insecure", "DcNotify_Insecure")] },
                    new FormField { Key = "port", LabelKey = "DcRealms_Port", Initial = V("port"), Trim = true,
                        Hint = UiText.T("DcNotify_SmtpPortHint"), Number = NumberRange.Port },
                    Text("username", "DcUsers_UserName"), Secret("password", "DcStorage_Password"),
                    Text("from-address", "DcOptions_EmailFrom", true)
                ]);
                fields.AddRange(MailFields());
                break;
            default:
                fields.AddRange(MailFields());
                fields.Add(Text("from-address", "DcOptions_EmailFrom", hint: "DcOpt_EmailHint"));
                break;
        }

        if (type is "sendmail" or "smtp")
            fields.Add(new FormField { Key = "author", LabelKey = "DcNotify_Author", Initial = V("author"),
                Trim = true, Advanced = true, Hint = UiText.T("DcNotify_AuthorHint") });
        fields.Add(new FormField { Key = "comment", LabelKey = "Table_Comment", Initial = V("comment") });
        return fields;

        IEnumerable<FormField> MailFields()
        {
            var toUsers = V("mailto-user", "root@pam");
            yield return users is null
                ? Lines("mailto-user", "Dc2_MailToUsers", toUsers, "DcNotify_OnePerLine")
                : new FormField { Key = "mailto-user", LabelKey = "Dc2_MailToUsers", Kind = FormFieldKind.MultiChoice,
                    Choices = users, Initial = toUsers.Replace('\n', ',') };
            yield return Lines("mailto", "Dc2_MailTo", V("mailto"), "DcNotify_OnePerLine");
        }
    }

    /// <summary>사용 칸 → disable, Webhook 머리글·본문·비밀 값 → 서버 형식(base64).</summary>
    internal static Dictionary<string, string> TargetForm(string type, IReadOnlyDictionary<string, string> values)
    {
        var form = values.Where(kv => kv.Key is not ("enable" or "headers" or "body-text" or "secrets"))
            .ToDictionary(kv => kv.Key, kv => kv.Value, StringComparer.Ordinal);
        form["disable"] = values["enable"] == "1" ? "0" : "1";
        if (type == "webhook")
        {
            form["header"] = Webhook.EncodeLines(values["headers"]) ?? string.Empty;
            form["body"] = Webhook.Encode(values["body-text"]);
            form["secret"] = Webhook.EncodeLines(values["secrets"], keepEmpty: true) ?? string.Empty;
        }

        return form;
    }

    /// <param name="secrets">서버에 있는 비밀 값의 이름들("이름:" 줄).</param>
    private static string? ValidateTarget(string type, IReadOnlyDictionary<string, string> values, string secrets)
    {
        if (type is "sendmail" or "smtp"
            && values["mailto"].Trim().Length == 0 && values["mailto-user"].Trim().Length == 0)
            return UiText.T("DcNotify_NeedRecipient");
        if (values.TryGetValue("port", out var port) && port.Length > 0
            && !(int.TryParse(port, out var p) && p is >= 1 and <= 65535))
            return UiText.T("DcStorage_BadPort");
        if (type != "webhook") return null;

        if (Webhook.EncodeLines(values["headers"]) is null) return UiText.T("DcNotify_HeadersHint");

        var hasNoValue = values["secrets"].Split('\n', StringSplitOptions.TrimEntries).Any(line => line.EndsWith(':') && !secrets.Split('\n').Contains(line));
        return hasNoValue || Webhook.EncodeLines(values["secrets"]) is null ? UiText.T("Dc2_SecretsBad") : null;
    }

    /// <summary>Webhook 의 머리글·비밀 값 — 창에는 "이름: 값" 줄로, 서버에는 "name=이름,value=base64" 로.</summary>
    internal static class Webhook
    {
        public static string Encode(string text)
        {
            return Convert.ToBase64String(Encoding.UTF8.GetBytes(text));
        }

        public static string Decode(string base64)
        {
            try
            {
                return Encoding.UTF8.GetString(Convert.FromBase64String(base64));
            }
            catch (FormatException)
            {
                return base64;
            }
        }

        /// <param name="keepEmpty">값을 비운 줄은 이름만 보낸다 — 서버가 가진 값을 그대로 둔다.</param>
        /// <returns>콜론이 없거나 이름이 겹치는 줄이 있으면 null.</returns>
        public static string? EncodeLines(string lines, bool keepEmpty = false)
        {
            var result = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var line in lines.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                var colon = line.IndexOf(':');
                if (colon <= 0) return null;

                var (name, value) = (line[..colon].Trim(), line[(colon + 1)..].Trim());
                if (!result.TryAdd(name, keepEmpty && value.Length == 0 ? $"name={name}" : $"name={name},value={Encode(value)}"))
                    return null;
            }

            return string.Join('\n', result.Values);
        }

        public static string DecodeLines(string lines)
        {
            return string.Join('\n', lines.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(line =>
            {
                var item = PropertyString.Parse(line);
                return $"{item.Get("name")}: {Decode(item.Get("value"))}".TrimEnd();
            }));
        }
    }
}
