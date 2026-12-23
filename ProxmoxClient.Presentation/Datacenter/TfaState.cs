using ProxmoxClient.Core.Formatting;
using ProxmoxClient.Core.Models;
using ProxmoxClient.Presentation.Shared;
using static ProxmoxClient.Presentation.Shared.FormHelpers;
using Row = System.Collections.Generic.IReadOnlyDictionary<string, string>;

namespace ProxmoxClient.Presentation.Datacenter;

/// <summary>2단계 인증의 상태 — 사용자 목록과 2단계 인증 목록이 같은 칸으로 알려 준다.</summary>
internal static class TfaState
{
    /// <summary>잠긴 사용자가 있을 때만 보이는 열(<see cref="WithLockAsync" /> 가 채운다).</summary>
    public static TableColumn LockColumn { get; } = new()
    {
        Key = "locked", HeaderKey = "Sec_Locked", Width = 80, IsProblem = true, HideWhenEmpty = true, Mobile = MobileColumn.Detail
    };

    /// <summary>실패가 잦아 막혔는지(8.0 전 서버는 알려 주지 않는다).</summary>
    public static bool IsLocked(Row row)
    {
        return Value(row, "totp-locked") is "1" or "true" || Value(row, "tfa-locked-until").Length > 0;
    }

    public static async Task<IReadOnlyList<Row>> WithLockAsync(Task<IReadOnlyList<Row>> rows)
    {
        return (await rows).Select(row => LockText(row, DateTime.Now) is { } text ? new Dictionary<string, string>(row) { ["locked"] = text } : row)
            .ToList();
    }

    /// <summary>언제까지 막혔는지, 또는 무엇이 막혔는지. 풀렸으면 null.</summary>
    internal static string? LockText(Row row, DateTime now)
    {
        if (ExpireDate.Time(Value(row, "tfa-locked-until")) is { } until && until > now)
            return UiText.T("Sec_LockedUntil", until.Date == now.Date ? $"{until:HH:mm}" : TimeFormatter.Minutes(until));

        return Value(row, "totp-locked") is "1" or "true" ? UiText.T("Sec_LockedTotp") : null;
    }

    /// <summary>
    ///     사용자의 keys — 새 방식이면 표시만 있는 x, 옛 방식이면 x!종류나 Yubico 키 ID 다. 쓰지 않으면 비어 있다.
    /// </summary>
    public static string InUse(string keys)
    {
        return keys.StartsWith("x!", StringComparison.Ordinal) ? TypeName(keys[2..])
            : keys.Length > 0 ? UiText.T("Common_Enabled")
            : string.Empty;
    }

    /// <summary>사용자가 보관하는 Yubico 키 ID — 표시용 값(x)이면 null.</summary>
    public static string? KeyIds(string keys)
    {
        return keys.Length == 0 || keys == "x" || keys.StartsWith("x!", StringComparison.Ordinal) ? null : keys;
    }

    public static string TypeName(string type)
    {
        return type switch
        {
            "oath" or "totp" => "TOTP",
            "webauthn" => "WebAuthn",
            "yubico" => "Yubico",
            "u2f" => "U2F",
            "recovery" => UiText.T("DcTfa_RecoveryTitle"),
            _ => type
        };
    }
}
