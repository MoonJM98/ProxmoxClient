using System.Globalization;

namespace ProxmoxClient.Core.Models;

/// <summary>사용자·API 토큰의 만료 — 화면은 날짜(현지)로 고치고 서버는 epoch 초로 받는다. 0 이면 만료 없음.</summary>
public static class ExpireDate
{
    public const string Format = "yyyy-MM-dd";

    /// <summary>서버 값의 날짜. 만료가 없으면 빈 글.</summary>
    public static string Text(string epoch)
    {
        return Time(epoch)?.ToString(Format, CultureInfo.InvariantCulture) ?? string.Empty;
    }

    /// <summary>서버 값의 시각(현지). 만료가 없으면 null.</summary>
    public static DateTime? Time(string epoch)
    {
        return long.TryParse(epoch, out var seconds) && seconds > 0
            ? DateTimeOffset.FromUnixTimeSeconds(seconds).LocalDateTime
            : null;
    }

    /// <summary>적은 날짜의 0시(현지), 빈 글은 "0", 형식이 틀리면 null.</summary>
    public static string? Epoch(string text)
    {
        if (text.Trim().Length == 0) return "0";
        return DateTime.TryParseExact(text.Trim(), Format, CultureInfo.InvariantCulture, DateTimeStyles.None, out var date)
            ? new DateTimeOffset(date).ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture)
            : null;
    }

    /// <summary>보낼 값. 날짜가 그대로면 null — 다시 보내면 원래 시각이 그날 0시로 당겨진다.</summary>
    public static string? Changed(string text, string epoch)
    {
        return text.Trim() == Text(epoch) ? null : Epoch(text);
    }
}
