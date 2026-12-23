using System.Globalization;
using ProxmoxClient.Core.Formatting;
using ProxmoxClient.UI.Localization;

namespace ProxmoxClient.UI.Services;

/// <summary>숫자 표시 형식(용량·비율·가동 시간).</summary>
public static class Format
{
    /// <summary>용량 — PC 목록·표와 같은 모양이고 앱 설정의 용량 단위를 따른다.</summary>
    public static string Bytes(long bytes)
    {
        return ByteFormatter.Format(Math.Max(0, bytes));
    }

    public static string UsedOf(long used, long total)
    {
        return total > 0 ? $"{Bytes(used)} / {Bytes(total)}" : Bytes(used);
    }

    public static double Ratio(long used, long total)
    {
        return total > 0 ? Math.Clamp(100.0 * used / total, 0, 100) : 0;
    }

    public static string Percent(double percent)
    {
        return percent.ToString(percent >= 10 ? "0" : "0.0", CultureInfo.CurrentCulture) + "%";
    }

    public static string Uptime(long seconds)
    {
        if (seconds <= 0) return "-";

        var span = TimeSpan.FromSeconds(seconds);
        if (span.TotalDays >= 1) return L.T("Format_UptimeDays", (int)span.TotalDays, span.Hours);
        if (span.TotalHours >= 1) return L.T("Format_UptimeHours", span.Hours, span.Minutes);
        return L.T("Format_UptimeMinutes", Math.Max(1, span.Minutes));
    }

    /// <summary>걸린 시간 — 한 시간까지는 초도 보인다.</summary>
    public static string Duration(TimeSpan span)
    {
        if (span < TimeSpan.Zero) span = TimeSpan.Zero; // 서버와 이 기기의 시계가 조금 다를 수 있다
        if (span.TotalHours >= 1) return Uptime((long)span.TotalSeconds);

        return span.TotalMinutes >= 1
            ? L.T("Phone_MinutesSeconds", span.Minutes, span.Seconds)
            : L.T("Phone_Seconds", span.Seconds);
    }

    public static string LocalTime(DateTime utc)
    {
        if (utc == default) return "-";

        var local = utc.ToLocalTime();
        return local.Date == DateTime.Today
            ? local.ToString("T", CultureInfo.CurrentCulture)
            : local.ToString("g", CultureInfo.CurrentCulture);
    }
}
