using System.Security.Cryptography;
using System.Text;
using Avalonia.Controls;
using ProxmoxClient.UI.Localization;
using ProxmoxClient.UI.Views.Shared;
using ProxmoxClient.Core.Api;
using static ProxmoxClient.Presentation.Shared.ActionHelpers;
using static ProxmoxClient.Presentation.Shared.FormHelpers;

namespace ProxmoxClient.UI.Views.Datacenter;

/// <summary>
///     2단계 인증 등록 — TOTP(인증 앱, QR 코드), Yubico OTP, 복구 코드.
///     WebAuthn 은 브라우저 인증 API(서버 주소 기반 출처 확인)가 필요해 웹 UI 에서 한다.
/// </summary>
internal static class TfaRegistration
{
    /// <summary>웹 UI 와 같은 발급자 이름 — 인증 앱 목록에 이 이름으로 보인다.</summary>
    private const string Issuer = "Proxmox Web UI";

    /// <summary>TOTP 비밀 값 길이(160비트, RFC 4226 권장).</summary>
    private const int SecretBytes = 20;

    private const string Base32Alphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZ234567";

    public static IReadOnlyList<TableAction> Actions(ProxmoxApiClient api)
    {
        return
        [
            new TableAction
            {
                LabelKey = "DcTfa_AddTotp", IconKey = "IconPlus", Run = (_, owner) => AddTotpAsync(api, owner)
            },
            new TableAction
            {
                LabelKey = "DcTfa_AddYubico", IconKey = "IconUsb", Run = (_, owner) => AddYubicoAsync(api, owner)
            },
            new TableAction
            {
                LabelKey = "DcTfa_AddRecovery", IconKey = "IconLifeBuoy",
                Run = (_, owner) => AddRecoveryAsync(api, owner)
            }
        ];
    }

    private static async Task<string?> AddTotpAsync(ProxmoxApiClient api, object? owner)
    {
        var target = await FormDialog.ShowAsync(Loc.T("DcTfa_AddTotp"),
        [
            await UserFieldAsync(api),
            new FormField { Key = "description", LabelKey = "Table_Description", Initial = "TOTP" }
        ]);
        if (target is null) return null;

        var userId = target["userid"];
        var secret = NewSecret();
        var uri = TotpUri(userId, secret);

        // 인증 앱으로 찍을 QR 코드와 직접 입력용 비밀 값(웹 UI 와 같다) — 닫을 때까지 기다린다
        await TotpQrWindow.ShowAsync(secret, uri);

        return await SubmitAsync(owner, Loc.T("DcTfa_VerifyTitle", userId),
        [
            new FormField { Key = "value", LabelKey = "DcTfa_Code", Required = true, Number = new NumberRange(0, 999_999) },
            new FormField { Key = "password", LabelKey = "DcUsers_MyPassword", Kind = FormFieldKind.Password }
        ], async values =>
        {
            var form = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["type"] = "totp", ["totp"] = uri, ["value"] = values["value"],
                ["description"] = target["description"]
            };
            if (values["password"].Length > 0) form["password"] = values["password"];
            await api.Tfa.AddAsync(userId, form);
            return string.Empty;
        }, "DcTfa_Added", titleIsKey: false,
            validate: values => values["value"].Length == 6 && values["value"].All(char.IsAsciiDigit)
                ? null
                : Loc.T("DcTfa_CodeInvalid"));
    }

    /// <summary>
    ///     Yubico OTP — 키를 눌러 나온 OTP 를 넣으면 서버가 키 ID 를 등록한다. 영역에 Yubico 설정(API ID·키)이 있어야 한다.
    /// </summary>
    private static async Task<string?> AddYubicoAsync(ProxmoxApiClient api, object? owner)
    {
        return await SubmitAsync(owner, "DcTfa_AddYubico",
        [
            await UserFieldAsync(api),
            new FormField { Key = "description", LabelKey = "Table_Description", Initial = "YubiKey" },
            new FormField { Key = "value", LabelKey = "DcTfa_YubicoOtp", Required = true, Trim = true,
                Hint = Loc.T("DcTfa_YubicoHint") },
            new FormField { Key = "password", LabelKey = "DcUsers_MyPassword", Kind = FormFieldKind.Password }
        ], async values =>
        {
            var form = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["type"] = "yubico", ["value"] = values["value"], ["description"] = values["description"]
            };
            if (values["password"].Length > 0) form["password"] = values["password"];
            await api.Tfa.AddAsync(values["userid"], form);
            return string.Empty;
        }, "DcTfa_Added", validate: values => values["value"].Length >= 32 ? null : Loc.T("DcTfa_YubicoInvalid"));
    }

    /// <summary>복구 코드 — 서버가 만든 일회용 코드를 지금 한 번만 보여 준다.</summary>
    private static async Task<string?> AddRecoveryAsync(ProxmoxApiClient api, object? owner)
    {
        IReadOnlyDictionary<string, string>? created = null;
        var sent = await FormDialog.SubmitAsync(Loc.T("DcTfa_AddRecovery"),
        [
            await UserFieldAsync(api),
            new FormField { Key = "password", LabelKey = "DcUsers_MyPassword", Kind = FormFieldKind.Password }
        ], async values =>
        {
            var form = new Dictionary<string, string>(StringComparer.Ordinal) { ["type"] = "recovery" };
            if (values["password"].Length > 0) form["password"] = values["password"];
            created = await api.Tfa.AddAsync(values["userid"], form);
        });
        if (sent is null || created is null) return null;

        var codes = Value(created, "recovery").Replace(", ", Environment.NewLine);
        TextViewWindow.ShowModal(owner, Loc.T("DcTfa_RecoveryTitle"), Loc.T("DcTfa_RecoveryText", codes));
        return Loc.T("DcTfa_Added");
    }

    /// <summary>등록할 사용자 — 처음은 로그인한 나(토큰 로그인이면 그 토큰의 사용자). 목록에 없으면 비워 두고 고르게 한다.</summary>
    private static async Task<FormField> UserFieldAsync(ProxmoxApiClient api)
    {
        var users = (await api.Users.ListAsync()).Select(u => Value(u, "userid")).Order(StringComparer.Ordinal).ToList();
        var me = api.AuthenticatedUser ?? api.Profile.ApiTokenId?.Split('!')[0];
        return new FormField
        {
            Key = "userid", LabelKey = "Table_UserId", Kind = FormFieldKind.Choice, Required = true,
            Choices = users.Select(u => (u, u)).ToList(), Initial = users.Find(u => u == me) ?? string.Empty
        };
    }

    /// <summary>인증 앱이 읽는 otpauth 주소 — 웹 UI 와 같은 형식(SHA1·6자리·30초).</summary>
    internal static string TotpUri(string userId, string secret)
    {
        var label = Uri.EscapeDataString($"{Issuer}:{userId}");
        return $"otpauth://totp/{label}?secret={secret}&period=30&digits=6&algorithm=SHA1"
               + $"&issuer={Uri.EscapeDataString(Issuer)}";
    }

    internal static string NewSecret()
    {
        return Base32(RandomNumberGenerator.GetBytes(SecretBytes));
    }

    /// <summary>RFC 4648 base32(패딩 없음) — 인증 앱이 받는 비밀 값 형식.</summary>
    internal static string Base32(byte[] data)
    {
        var output = new StringBuilder((data.Length * 8 + 4) / 5);
        int buffer = 0, bits = 0;
        foreach (var b in data)
        {
            buffer = (buffer << 8) | b;
            bits += 8;
            while (bits >= 5)
            {
                output.Append(Base32Alphabet[(buffer >> (bits - 5)) & 31]);
                bits -= 5;
            }
        }

        if (bits > 0) output.Append(Base32Alphabet[(buffer << (5 - bits)) & 31]);
        return output.ToString();
    }
}
