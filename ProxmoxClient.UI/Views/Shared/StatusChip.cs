using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using ProxmoxClient.UI.Localization;
using ProxmoxClient.UI.Services;

namespace ProxmoxClient.UI.Views.Shared;

/// <summary>
///     공용 표의 상태 — 서버가 준 말(running·PASSED·HEALTH_WARN …)의 뜻과 화면 이름, 그것을 보이는 작은 색 딱지.
///     긴 문구(작업 오류 등)는 칩에서는 자르고, 전문은 상세 시트에 나온다.
/// </summary>
public static class StatusChip
{
    private const int MaxChipChars = 18;

    private static readonly IBrush[] Brushes =
    [
        .. new[] { "#B4B4B4", "#4EC9B0", "#6CB6FF", "#DCDCAA", "#F48771" } // StatusLevel 순서
            .Select(color => new ImmutableSolidColorBrush(Color.Parse(color)))
    ];

    public static StatusLevel LevelOf(string text)
    {
        var value = text.Trim().ToLowerInvariant();
        if (value.StartsWith("error", StringComparison.Ordinal) || value.Contains("fail", StringComparison.Ordinal) ||
            value.Contains("dead", StringComparison.Ordinal) || value.StartsWith("no quorum", StringComparison.Ordinal) ||
            value is "down" or "offline" or "expired" or "health_err" or "disconnected" or "fence" or "faulted" or "unavail" or "io-error"
                or "drop" or "reject" or "disarmed" or "conflict")
            return StatusLevel.Error;
        if (value.StartsWith("warning", StringComparison.Ordinal) ||
            value is "in_the_past" or "expiring" or "health_warn" or "degraded" or "pending" or "stale" or "suspended" or "paused"
                or "notfound" or "invalid" or "unknown" or "out" or "new" or "changed" or "deleted" or "maintenance mode"
                or "disarming" or "disarm mode" or "not ok")
            return StatusLevel.Warning;
        if (value is "starting" or "stopping" or "deleting" or "migrate" or "migrating" or "relocate" or "recovery"
            or "queued" or "maintenance queued" or "maintenance requested" or "syncing" or "activating" or "deactivating" or "reloading")
            return StatusLevel.Busy;
        if (value.StartsWith("up:", StringComparison.Ordinal) || value is "ok" or "running" or "active" or "online" or "available" or "up" or "started" or "health_ok"
            or "enabled" or "in" or "true" or "yes" or "1" or "connected" or "established" or "healthy" or "passed" or "accept" or "armed")
            return StatusLevel.Good;
        return StatusLevel.Neutral;
    }

    /// <summary>화면 이름 — 모르는 말은 그대로 보인다.</summary>
    public static string NameOf(string text)
    {
        var key = "Tables_State_" + text.Trim().TrimEnd('!').ToLowerInvariant().Replace(' ', '_');
        return L.Has(key) ? L.T(key) : text.Length == 0 ? text : StatusNames.Resource(text);
    }

    public static IBrush BrushOf(StatusLevel level)
    {
        return Brushes[(int)level];
    }

    /// <summary>앱 바탕에 글자색을 옅게 섞은 색 — 비치게 두면 고른 줄의 파란 바탕에서 글이 읽히지 않는다.</summary>
    private static Color Tint(Color color)
    {
        static byte Mix(byte value) => (byte)(value * 0.16 + 0x1E * 0.84);
        return Color.FromRgb(Mix(color.R), Mix(color.G), Mix(color.B));
    }

    public static Border Create(string text, StatusLevel level, bool full = false)
    {
        var brush = (ISolidColorBrush)BrushOf(level);
        // "ERROR: 긴 설명" 은 칩에 앞말만(전문은 상세 시트)
        var colon = text.IndexOf(':');
        var shown = full ? text
            : colon is > 0 and <= MaxChipChars && text.Length > MaxChipChars ? text[..colon]
            : text.Length > MaxChipChars ? text[..(MaxChipChars - 1)] + "…"
            : text;
        return new Border
        {
            Background = new SolidColorBrush(Tint(brush.Color)),
            BorderBrush = new SolidColorBrush(brush.Color, 0.45),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(8, 2),
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Right,
            Child = new TextBlock
            {
                Text = shown, [!TextBlock.FontSizeProperty] = TextScale.Font(12), FontWeight = FontWeight.SemiBold, Foreground = brush,
                TextWrapping = full ? TextWrapping.Wrap : TextWrapping.NoWrap
            }
        };
    }
}
