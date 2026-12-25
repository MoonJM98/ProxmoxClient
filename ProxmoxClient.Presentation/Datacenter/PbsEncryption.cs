using System.Text.Json;
using ProxmoxClient.Core.Api.Domains;
using ProxmoxClient.Presentation.Shared;
using ProxmoxClient.Presentation.Storage;
using static ProxmoxClient.Presentation.Shared.FormHelpers;
using Row = System.Collections.Generic.IReadOnlyDictionary<string, string>;

namespace ProxmoxClient.Presentation.Datacenter;

/// <summary>
///     백업 서버(PBS) 저장소의 암호화 키 — 서버가 만들게 하거나 키 파일을 넣는다. 있는 키를 바꾸거나 지우면 그 키로 만든 백업을
///     복원할 수 없게 되므로, 무엇을 잃는지 알리고 저장소 이름을 적게 한다.
/// </summary>
internal static class PbsEncryption
{
    private const string Mode = "_key-mode"; // 비면 그대로 둔다
    private const string File = "file";
    private const string Remove = "remove";

    /// <param name="config">고칠 저장소의 설정. 추가면 null.</param>
    public static IReadOnlyList<FormField> Fields(Row? config)
    {
        // 서버는 키 대신 지문을 준다(지문이 없던 때의 키는 1)
        var current = config is null ? string.Empty : Value(config, StorageApi.EncryptionKey);
        var mode = new FormField
        {
            Key = Mode, LabelKey = "Rs_EncryptionKey", Kind = FormFieldKind.Choice,
            Choices = current.Length > 0
                ? [("", "Rs_KeyKeep"), (StorageApi.GenerateKey, "Rs_KeyReplaceAuto"), (File, "Rs_KeyReplaceFile"), (Remove, "Rs_KeyRemove")]
                : [("", "Rs_KeyNone"), (StorageApi.GenerateKey, "Rs_KeyAuto"), (File, "Rs_KeyFile")],
            LiveHint = values => Value(values, Mode) == StorageApi.GenerateKey ? UiText.T("Rs_KeyAutoHint") : null
        };
        var file = new FormField
        {
            Key = StorageApi.EncryptionKey, LabelKey = "Rs_KeyFileText", Kind = FormFieldKind.Multiline, Required = true, Check = Problem,
            VisibleWhen = values => Value(values, Mode) == File
        };
        if (current.Length == 0)
            return [new FormField { Key = "_encryption", LabelKey = "Bk_Encryption", Kind = FormFieldKind.Section }, mode, file];

        var storage = Value(config!, "storage");
        return
        [
            new FormField
            {
                Key = "_encryption", LabelKey = "Bk_Encryption", Kind = FormFieldKind.Section,
                Hint = UiText.T("Rs_KeyNow", BackupRows.KeyId(current) ?? UiText.T("Common_Unknown"))
            },
            mode, file,
            new FormField
            {
                Key = "_key-loss", LabelKey = "Rs_EncryptionKey", Kind = FormFieldKind.Notice,
                NoticeText = values => Value(values, Mode).Length > 0 ? UiText.T("Rs_KeyLoss", storage) : null
            },
            new FormField
            {
                Key = ConfirmKey, LabelKey = UiText.T("St_TypeToConfirm", storage), Required = true, IsConfirmation = true, SubmitKey = "Common_Ok",
                VisibleWhen = values => Value(values, Mode).Length > 0,
                Check = typed => typed == storage ? null : UiText.T("Action_TypeToConfirmMismatch", storage)
            }
        ];
    }

    /// <summary>창에서만 쓰는 칸.</summary>
    public static bool IsLocal(string key) => key is Mode or ConfirmKey;

    /// <summary>고른 일을 서버 값으로 — 키 파일은 이미 제 칸에 있다. 빈 값은 지우기다.</summary>
    public static void Add(Dictionary<string, string> form, Row values, Row? config = null)
    {
        var mode = Value(values, Mode);
        if (mode == StorageApi.GenerateKey) form[StorageApi.EncryptionKey] = StorageApi.GenerateKey;
        if (mode != Remove) return;

        form[StorageApi.EncryptionKey] = string.Empty;
        if (Value(config!, "master-pubkey").Length > 0) form["master-pubkey"] = string.Empty; // 키 없이는 둘 수 없는 설정이다
    }

    /// <summary>쓸 수 없는 키 파일이면 그 까닭 — 백업할 때 암호를 물을 수 없어 암호가 걸린 키는 쓰지 못한다.</summary>
    internal static string? Problem(string text)
    {
        try
        {
            using var json = JsonDocument.Parse(text);
            var key = json.RootElement;
            if (key.ValueKind != JsonValueKind.Object || !key.TryGetProperty("data", out _)) return UiText.T("Rs_KeyNotKey");

            return key.TryGetProperty("kdf", out var password) && password.ValueKind == JsonValueKind.Object ? UiText.T("Rs_KeyHasPassword") : null;
        }
        catch (JsonException)
        {
            return UiText.T("Rs_KeyNotKey");
        }
    }
}
