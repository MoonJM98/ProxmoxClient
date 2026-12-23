using System.Globalization;

namespace ProxmoxClient.Core.Formatting;

/// <summary>날짜·시각 표시 — 어느 화면에서나 같은 모양의 현지 시각.</summary>
public static class TimeFormatter
{
    public static string Full(DateTime time)
    {
        return Text(time, "yyyy-MM-dd HH:mm:ss");
    }

    /// <summary>초가 뜻이 없는 시각(다음 실행·만료).</summary>
    public static string Minutes(DateTime time)
    {
        return Text(time, "yyyy-MM-dd HH:mm");
    }

    /// <summary>자리가 좁은 곳 — 오늘이면 시각만, 올해면 연도를 뺀다.</summary>
    public static string Short(DateTime time)
    {
        var (local, now) = (time.ToLocalTime(), DateTime.Now);
        return Text(time, local.Date == now.Date ? "HH:mm:ss" : local.Year == now.Year ? "MM-dd HH:mm" : "yyyy-MM-dd");
    }

    private static string Text(DateTime time, string format)
    {
        return time.ToLocalTime().ToString(format, CultureInfo.InvariantCulture);
    }
}
