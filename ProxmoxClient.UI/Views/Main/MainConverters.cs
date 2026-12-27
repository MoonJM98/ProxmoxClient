using Avalonia;
using Avalonia.Data.Converters;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using ProxmoxClient.Core.Models;
using ProxmoxClient.UI.Localization;
using ProxmoxClient.UI.Services;
using ProxmoxClient.UI.Views.Shared;

namespace ProxmoxClient.UI.Views.Main;

/// <summary>
///     WPF 메인 창(Converters.cs)과 같은 색·같은 글자 규칙의 변환기. XAML 에서 <c>{x:Static vm:MainConv.StatusBrush}</c> 로 쓴다.
///     색은 WPF 다크 테마 값(BrushOk·BrushWarn·BrushErr·BrushDim)과 같다.
/// </summary>
public static class MainConv
{
    private static readonly IBrush Ok = Solid("#4EC9B0");
    private static readonly IBrush Warn = Solid("#DCDCAA");
    private static readonly IBrush Err = Solid("#F48771");
    private static readonly IBrush Dim = Solid("#9E9E9E");
    private static readonly IBrush Accent = Solid("#007ACC");
    private static readonly IBrush Busy = Solid("#4FA8E0");

    private static readonly (IBrush Back, IBrush Text)[] TagPalette =
        TagColors.Palette.Select(back => (Solid("#" + back), Solid("#" + GuestTags.TextOn(back)))).ToArray();

    /// <summary>게스트·노드·스토리지 상태 → 점 색.</summary>
    public static readonly IValueConverter StatusBrush =
        new FuncValueConverter<string?, IBrush>(status => LevelBrush(StatusNames.ResourceLevel(status)));

    /// <summary>작업 상태 → 색.</summary>
    public static readonly IValueConverter TaskBrush =
        new FuncValueConverter<string?, IBrush>(status => LevelBrush(StatusNames.TaskLevel(status)));

    /// <summary>사용률(0~100) → 막대 색(80% 부터 노랑, 90% 부터 빨강).</summary>
    public static readonly IValueConverter UsageBrush = new FuncValueConverter<double?, IBrush>(percent =>
        StatusNames.UsageLevel(percent ?? 0) is var level and not StatusLevel.Neutral ? LevelBrush(level) : Accent);

    /// <summary>문제의 정도 → 색.</summary>
    public static readonly IValueConverter LevelToBrush = new FuncValueConverter<StatusLevel, IBrush>(LevelBrush);

    /// <summary>(진행 중인 전원 동작 목록, VMID, 게스트 상태, 잠긴 까닭) → "실행 중", 전원 작업이 돌면 "종료 중…", 잠겼으면 "백업 중".</summary>
    public static readonly IMultiValueConverter GuestState = new FuncMultiValueConverter<object?, string>(values =>
        Activity(values) is { } action ? GuestPower.Doing(action) : StatusNames.Guest(values[2] as string, values[3] as string));

    /// <summary>(진행 중인 전원 동작 목록, VMID, 게스트 상태) → 점 색.</summary>
    public static readonly IMultiValueConverter GuestStateBrush = new FuncMultiValueConverter<object?, IBrush>(values =>
        LevelBrush(Activity(values) is null ? StatusNames.ResourceLevel(values[2] as string) : StatusLevel.Busy));

    /// <summary>(진행 중인 전원 동작 목록, VMID, 잠긴 까닭) → 자물쇠를 보일지. 작업 이름이 이미 보이면 뺀다.</summary>
    public static readonly IMultiValueConverter IsLocked = new FuncMultiValueConverter<object?, bool>(values =>
        Activity(values) is null && values[2] is string { Length: > 0 });

    private static GuestPowerAction? Activity(IReadOnlyList<object?> values)
    {
        return values is [IReadOnlyDictionary<int, GuestPowerAction> activity, int vmid, ..] && activity.TryGetValue(vmid, out var action)
            ? action
            : null;
    }

    /// <summary>(게스트 상태, 잠긴 까닭, HA 상태) → 줄여 적은 상태를 푼 도움말.</summary>
    public static readonly IMultiValueConverter GuestHint = new FuncMultiValueConverter<string?, string?>(values =>
        values.ToList() is [var status, var locked, var ha] ? StatusNames.Hint(status, locked, ha) : null);

    /// <summary>HA 상태 → 사람이 봐야 할 때만 "HA 오류".</summary>
    public static readonly IValueConverter HaProblem = new FuncValueConverter<string?, string>(state =>
        StatusNames.HaLevel(state) == StatusLevel.Error ? StatusNames.Ha(state) : string.Empty);

    /// <summary>(켜져 있는지, 사용률) → CPU 막대.</summary>
    public static readonly IMultiValueConverter CpuBar = new FuncMultiValueConverter<object?, UsageBar>(values =>
        values is [true, double percent] ? new UsageBar(percent, $"{percent:F1}%") : UsageBar.Empty);

    /// <summary>(켜져 있는지, 사용량, 전체) → 메모리 막대. 꺼져 있으면 할당한 크기만.</summary>
    public static readonly IMultiValueConverter MemBar = new FuncMultiValueConverter<object?, UsageBar>(values =>
        values is [bool on, long used, long total] ? UsageBar.Of(used, total, on) : UsageBar.Empty);

    /// <summary>노드 전체에서 쓰는 몫(%) → "노드의 3.1%" — 모르면 없음.</summary>
    public static readonly IValueConverter NodeShare = new FuncValueConverter<double?, string?>(percent =>
        percent is { } value ? L.T("Shell_OfNode", Format.Percent(value)) : null);

    /// <summary>(게스트 종류, 켜져 있는지, 사용량, 전체) → 디스크 막대.</summary>
    public static readonly IMultiValueConverter DiskBar = new FuncMultiValueConverter<object?, UsageBar>(values =>
        values is [ResourceKind kind, bool on, long used, long total]
            ? UsageBar.Of(used, total, UsageBar.KnowsDisk(kind, on))
            : UsageBar.Empty);

    /// <summary>(쓸 수 있는지, 사용량, 전체) → 스토리지 막대.</summary>
    public static readonly IMultiValueConverter StorageBar = new FuncMultiValueConverter<object?, UsageBar>(values =>
        values is [true, long used, long total] ? UsageBar.Of(used, total) : UsageBar.Empty);

    /// <summary>스토리지 → 막대 옆의 글 — 복사할 때 쓴다.</summary>
    public static readonly IValueConverter StorageUsage = new FuncValueConverter<PveStorage?, string>(s =>
        s is { IsActive: true } ? UsageBar.Of(s.DiskBytes, s.MaxDiskBytes).Text : UsageBar.Empty.Text);

    /// <summary>스토리지 유형(lvmthin) → 이름.</summary>
    public static readonly IValueConverter StorageTypeName =
        new FuncValueConverter<string?, string>(type => TableFormats.StorageType(type ?? string.Empty));

    /// <summary>담는 콘텐츠(backup,iso) → "VZDump 백업, ISO 이미지".</summary>
    public static readonly IValueConverter StorageContent =
        new FuncValueConverter<string?, string>(content => TableFormats.StorageContent(content ?? string.Empty));

    /// <summary>개수 → "25개".</summary>
    public static readonly IValueConverter Count = new FuncValueConverter<int, string>(count => L.T("Main2_Count", count));

    /// <summary>(온라인인지, 사용량, 전체) → 퍼센트만 적은 막대 — 자리가 좁은 노드 목록. 문제 목록과 같게 버림한다.</summary>
    public static readonly IMultiValueConverter PercentBar = new FuncMultiValueConverter<object?, UsageBar>(values =>
        values is [true, long used, long total] && Format.Ratio(used, total) is var percent
            ? new UsageBar(percent, $"{(int)percent}%")
            : UsageBar.Empty);

    private static IBrush LevelBrush(StatusLevel level)
    {
        return level switch
        {
            StatusLevel.Good => Ok,
            StatusLevel.Busy => Busy,
            StatusLevel.Warning => Warn,
            StatusLevel.Error => Err,
            _ => Dim
        };
    }

    /// <summary>태그의 배경·글자 색 — 데이터센터에서 정한 색이 먼저, 없으면 팔레트(같은 태그는 항상 같은 색).</summary>
    public static (IBrush Back, IBrush Text) TagColor(string tag)
    {
        if (GuestTags.Colors.TryGetValue(tag, out var color)) return (Solid("#" + color.Back), Solid("#" + color.Text));

        var hash = 0;
        foreach (var ch in tag) hash = hash * 31 + ch;
        return TagPalette[Math.Abs(hash) % TagPalette.Length];
    }

    /// <summary>게스트 종류 → 아이콘(VM 모니터 · CT 상자).</summary>
    public static readonly IValueConverter KindIcon = new FuncValueConverter<ResourceKind, Geometry?>(kind =>
        ResourceGeometry(kind == ResourceKind.Lxc ? "IconBox" : "IconMonitor"));

    public static readonly IValueConverter KindLabel =
        new FuncValueConverter<ResourceKind, string>(kind => kind.Label());

    /// <summary>바이트 → 사람이 읽는 값(설정한 단위 — WPF BytesHumanConverter).</summary>
    public static readonly IValueConverter Bytes =
        new FuncValueConverter<long, string>(bytes => ByteFormatter.Format(bytes));

    public static readonly IValueConverter StatusName = new FuncValueConverter<string?, string>(StatusNames.Resource);

    public static readonly IValueConverter TaskStatusName = new FuncValueConverter<string?, string>(StatusNames.Task);

    /// <summary>실패·경고의 까닭 — 잘 끝났거나 도는 작업이면 빈칸.</summary>
    public static readonly IValueConverter TaskReason = new FuncValueConverter<string?, string>(status =>
        StatusNames.TaskLevel(status) is StatusLevel.Error or StatusLevel.Warning ? ErrorText.Explain(status!) : string.Empty);

    /// <summary>작업 종류(qmstart) → 이름.</summary>
    public static readonly IValueConverter TaskName =
        new FuncValueConverter<string?, string>(type => TaskTypes.Name(type ?? string.Empty));

    /// <summary>작업 대상 — 게스트 번호면 이름을 붙인다("100 web-01").</summary>
    public static readonly IValueConverter TaskTarget =
        new FuncValueConverter<string?, string>(id => GuestNames.Label(id ?? string.Empty));

    /// <summary>(시작, 끝, 지금) → 걸린 시간 "2:05" · "1:02:05". 도는 작업은 지금까지.</summary>
    public static readonly IMultiValueConverter Elapsed = new FuncMultiValueConverter<object?, string>(values =>
        values is [DateTime start, var end, DateTime now] ? ElapsedText(start, end as DateTime? ?? now) : "-");

    /// <summary>작업 → 걸린 시간 — 복사할 때 쓴다.</summary>
    public static readonly IValueConverter TaskElapsed = new FuncValueConverter<PveTask?, string>(task =>
        task is null ? "-" : ElapsedText(task.StartTimeUtc, task.EndTimeUtc ?? DateTime.UtcNow));

    private static string ElapsedText(DateTime start, DateTime end)
    {
        if (start == default) return "-";

        var span = end - start;
        if (span < TimeSpan.Zero) span = TimeSpan.Zero; // 서버 시계가 앞서면 음수가 된다
        return $"{(span.TotalHours >= 1 ? $"{(int)span.TotalHours}:{span:mm}" : $"{span.Minutes}")}:{span:ss}";
    }

    /// <summary>업타임 → 기간 문구(0 이하는 "-" — WPF UptimeConverter).</summary>
    public static readonly IValueConverter Uptime = new FuncValueConverter<long, string>(seconds =>
        seconds > 0 ? TableFormats.FormatUptime(seconds) : "-");

    /// <summary>UTC 시각 → 현지 시각(없으면 "-").</summary>
    public static readonly IValueConverter LocalTime = new FuncValueConverter<DateTime?, string>(time =>
        time is { } utc && utc != default ? TimeFormatter.Full(utc) : "-");

    private static Geometry? ResourceGeometry(string key)
    {
        var app = Application.Current;
        return app is not null && app.TryGetResource(key, app.ActualThemeVariant, out var value)
            ? value as Geometry
            : null;
    }

    internal static IBrush Solid(string hex) => new ImmutableSolidColorBrush(Color.Parse(hex));
}
