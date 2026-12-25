using ProxmoxClient.Presentation.Shared;
using static ProxmoxClient.Presentation.Shared.ActionHelpers;
using static ProxmoxClient.Presentation.Shared.FormHelpers;

namespace ProxmoxClient.Presentation.Datacenter;

/// <summary>저장소 창 결과 → 서버 요청 값, 입력 검사.</summary>
internal static partial class StorageActions
{
    /// <summary>추가(POST storage) — 빈 칸은 보내지 않는다.</summary>
    internal static Dictionary<string, string> CreateForm(StorageType type, IReadOnlyDictionary<string, string> values)
    {
        var settings = Settings(type, values);
        PbsEncryption.Add(settings, values);
        var form = NonEmpty(settings);
        foreach (var key in form.Where(kv => kv.Value == "0" && IsFlag(type, kv.Key)).Select(kv => kv.Key).ToList())
            form.Remove(key); // 끈 체크 칸은 서버 기본값(0)이라 보내지 않는다
        form["type"] = type.Type;
        return form;
    }

    /// <summary>
    ///     수정(PUT storage/{id}) — 창에서 바꾼 것만 보내고, 비운 칸은 delete 로 기본값에 둔다. 비밀(암호·키링)은
    ///     처음부터 비어 있으므로 적지 않으면 그대로다.
    /// </summary>
    /// <param name="fields">창을 채운 칸 — 처음 값과 견준다.</param>
    internal static Dictionary<string, string> EditForm(StorageType type, IReadOnlyDictionary<string, string> config,
        IReadOnlyList<FormField> fields, IReadOnlyDictionary<string, string> values)
    {
        var options = Value(config, "options");
        var before = Settings(type, fields.Where(f => f.IsInput)
            .ToDictionary(f => f.Key, f => f.Initial, StringComparer.Ordinal), options);
        var changed = Settings(type, values, options).Where(kv => Value(before, kv.Key) != kv.Value)
            .ToDictionary(StringComparer.Ordinal);
        PbsEncryption.Add(changed, values, config);
        return UpdateForm(changed);
    }

    /// <summary>창의 값 → 서버 설정. 사용 끔은 disable, 보존은 prune-backups 하나로.</summary>
    private static Dictionary<string, string> Settings(StorageType type, IReadOnlyDictionary<string, string> values,
        string mountOptions = "")
    {
        var form = values.Where(kv => !IsLocal(kv.Key)).ToDictionary(StringComparer.Ordinal);
        form["content"] = type switch
        {
            { FixedContent: { } only } => only,
            { Type: "iscsi" } => Value(values, "content") == "1" ? "images" : "none",
            _ => Sorted(Value(values, "content"))
        };
        if (Value(form, "snapshot-as-volume-chain") == "0") form["snapshot-as-volume-chain"] = string.Empty; // 끄면 설정에서 지운다(웹 UI 와 같게)
        form["nodes"] = Sorted(Value(values, "nodes"));
        form["disable"] = Value(values, "enable") == "1" ? "0" : "1";
        if (type.HasRetention) form["prune-backups"] = PruneBackups(values);
        if (type.Type == "nfs")
            form["options"] = NfsOptions.Join(mountOptions, Value(values, NfsOptions.VersionKey),
                Value(values, NfsOptions.OthersKey));
        return form;
    }

    /// <summary>화면 전용 칸 — 서버로 보내지 않고 다른 값으로 바꾼다.</summary>
    private static bool IsLocal(string key)
    {
        return key is "enable" or "keep-all" or NfsOptions.VersionKey or NfsOptions.OthersKey or StorageScans.NodeKey || KeepKeys.Contains(key) ||
               PbsEncryption.IsLocal(key);
    }

    /// <summary>고른 차례와 상관없이 같은 글 — 서버도 이 차례로 적는다.</summary>
    private static string Sorted(string list)
    {
        return string.Join(',', list.Split(',').Order(StringComparer.Ordinal));
    }

    private static bool IsFlag(StorageType type, string key)
    {
        return key is "disable" or "shared"
               || type.Fields.Any(f => f.Field.Key == key && f.Field.Kind == FormFieldKind.Bool);
    }

    /// <summary>보존: 모두 보관이면 keep-all=1, 아니면 적은 keep-* 만(모두 비면 빈 값 → 수정 시 삭제 = 기본값).</summary>
    internal static string PruneBackups(IReadOnlyDictionary<string, string> values)
    {
        if (values.TryGetValue("keep-all", out var all) && all == "1") return "keep-all=1";
        return string.Join(',', KeepKeys.Where(k => values.TryGetValue(k, out var v) && v.Trim().Length > 0)
            .Select(k => $"{k}={values[k].Trim()}"));
    }

    /// <summary>보존 칸(keep-*)은 비우거나 0 이상의 정수 — 저장소 창과 백업 정리 창이 같이 쓴다.</summary>
    internal static string? ValidateKeep(IReadOnlyDictionary<string, string> values)
    {
        foreach (var key in KeepKeys)
            if (values.TryGetValue(key, out var v) && v.Trim().Length > 0 && !(int.TryParse(v, out var n) && n >= 0))
                return UiText.T("DcStorage_BadKeep");
        return null;
    }

    internal static string? Validate(StorageType type, IReadOnlyDictionary<string, string> values, bool isCreate)
    {
        if (isCreate && !StorageIdPattern().IsMatch(values["storage"])) return UiText.T("StorageHint_Id");
        if (type.FixedContent is null && type.Type != "iscsi" && values["content"].Length == 0)
            return UiText.T("DcStorage_NeedContent");
        if (ValidateKeep(values) is { } badKeep) return badKeep;
        if (values.TryGetValue("max-protected-backups", out var max) && max.Trim().Length > 0
            && !(int.TryParse(max, out var m) && m >= -1))
            return UiText.T("DcStorage_BadKeep");
        if (values.TryGetValue("port", out var port) && port.Length > 0
            && !(int.TryParse(port, out var p) && p is >= 1 and <= 65535))
            return UiText.T("DcStorage_BadPort");
        if (type.Type == "pbs" && values.TryGetValue("username", out var user) && !user.Contains('@'))
            return UiText.T("StorageHint_PbsUser");
        return null;
    }
}
