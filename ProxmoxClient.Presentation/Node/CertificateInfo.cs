using System.Globalization;
using System.Text.RegularExpressions;
using ProxmoxClient.Presentation.Shared;
using static ProxmoxClient.Presentation.Shared.FormHelpers;
using Row = System.Collections.Generic.IReadOnlyDictionary<string, string>;

namespace ProxmoxClient.Presentation.Node;

/// <summary>인증서의 만료 상태와 화면에 보일 값.</summary>
internal static partial class CertificateInfo
{
    private const long Hour = 3600;
    private const long Day = 24 * Hour;

    /// <summary>만료 상태 — 7일(수명이 짧으면 그 1/4) 안에 끝나면 warning, 지났으면 error. 날짜를 모르면 빈칸.</summary>
    public static string State(Row certificate, DateTimeOffset now)
    {
        if (!long.TryParse(Value(certificate, "notafter"), out var end)) return string.Empty;

        var left = end - now.ToUnixTimeSeconds();
        var early = long.TryParse(Value(certificate, "notbefore"), out var start) ? Math.Min(7 * Day, (end - start) / 4) : 7 * Day;
        return left <= 0 ? "error" : left < early ? "warning" : "ok";
    }

    public static string StateName(string state)
    {
        return state switch
        {
            "error" => UiText.T("Nh_CertExpired"),
            "warning" => UiText.T("Nh_CertExpiresSoon"),
            "ok" => UiText.T("Nh_CertValid"),
            _ => state
        };
    }

    /// <summary>"/C=US/O=Let's Encrypt/CN=E7" → "E7". 이름(CN)이 없으면 그대로.</summary>
    public static string CommonName(string distinguishedName)
    {
        return CnPart().Match(distinguishedName) is { Success: true } match ? match.Groups[1].Value : distinguishedName;
    }

    /// <summary>만료 시각과 남은 날 — "2027-01-03 15:24 (6일 남음)".</summary>
    public static string Expires(string notAfter)
    {
        if (!long.TryParse(notAfter, NumberStyles.Integer, CultureInfo.InvariantCulture, out var end)) return notAfter;

        var left = end - DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var text = left <= 0 ? UiText.T("Nh_DaysAgo", -left / Day)
            : left < Day ? UiText.T("Nh_HoursLeft", left / Hour)
            : UiText.T("Nh_DaysLeft", left / Day);
        return $"{TableFormats.EpochMinutes(notAfter)} ({text})";
    }

    /// <summary>상세 화면의 이름과 값 — 서버가 주지 않은 것은 뺀다.</summary>
    public static IReadOnlyList<(string LabelKey, string Value)> Details(Row certificate)
    {
        var bits = Value(certificate, "public-key-bits");
        var key = Value(certificate, "public-key-type") switch
        {
            "rsaEncryption" => "RSA",
            "id-ecPublicKey" => "ECC",
            var other => other
        };
        return new[]
        {
            ("Table_Expires", Expires(Value(certificate, "notafter"))),
            ("Nh_CertStarts", TableFormats.EpochMinutes(Value(certificate, "notbefore"))),
            ("Nh_CertSubject", Value(certificate, "subject")),
            ("Table_Issuer", Value(certificate, "issuer")),
            ("Table_San", Value(certificate, "san").Replace(", ", "\n")),
            ("Nh_CertKey", bits.Length > 0 ? $"{key} {UiText.T("Nh_CertKeyBits", bits)}".TrimStart() : key)
        }.Where(line => line.Item2.Length > 0).ToList();
    }

    [GeneratedRegex(@"(?:^|[/,]\s*)CN\s*=\s*([^/,]+)")]
    private static partial Regex CnPart();
}
