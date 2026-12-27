using Avalonia.Data.Converters;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using ProxmoxClient.Core.Models;
using ProxmoxClient.UI.Services;

namespace ProxmoxClient.UI.Converters;

/// <summary>XAML 에서 <c>{x:Static c:Conv.Bytes}</c> 로 쓰는 표시 변환기 모음.</summary>
public static class Conv
{
    public static readonly IBrush OkBrush = new ImmutableSolidColorBrush(Color.Parse("#3BA55C"));
    public static readonly IBrush WarnBrush = new ImmutableSolidColorBrush(Color.Parse("#E0A100"));
    public static readonly IBrush ErrorBrush = new ImmutableSolidColorBrush(Color.Parse("#FF7B72"));
    public static readonly IBrush NeutralBrush = new ImmutableSolidColorBrush(Color.Parse("#9E9E9E"));
    public static readonly IBrush RunningBrush = new ImmutableSolidColorBrush(Color.Parse("#4FA8EE"));

    public static readonly IValueConverter Bytes = new FuncValueConverter<long, string>(Format.Bytes);

    public static readonly IValueConverter Percent = new FuncValueConverter<double, string>(Format.Percent);

    public static readonly IValueConverter Uptime = new FuncValueConverter<long, string>(Format.Uptime);

    public static readonly IValueConverter LocalTime = new FuncValueConverter<DateTime, string>(Format.LocalTime);

    public static readonly IValueConverter KindLabel =
        new FuncValueConverter<ResourceKind, string>(kind => kind.Label());

    /// <summary>(사용량, 최대) → 0~100.</summary>
    public static readonly IMultiValueConverter Ratio = new FuncMultiValueConverter<long, double>(values =>
    {
        var list = values.ToList();
        return list.Count == 2 ? Format.Ratio(list[0], list[1]) : 0;
    });

    /// <summary>(사용량, 최대) → "1.2 GiB / 4.0 GiB".</summary>
    public static readonly IMultiValueConverter UsedOf = new FuncMultiValueConverter<long, string>(values =>
    {
        var list = values.ToList();
        return list.Count == 2 ? Format.UsedOf(list[0], list[1]) : string.Empty;
    });

    /// <summary>게스트·노드·스토리지 상태 문자열 → 표시 색.</summary>
    public static readonly IValueConverter StatusBrush = new FuncValueConverter<string?, IBrush>(StatusToBrush);

    /// <summary>게스트·노드·스토리지 상태 문자열 → 화면 이름.</summary>
    public static readonly IValueConverter StatusName = new FuncValueConverter<string?, string>(StatusNames.Resource);

    /// <summary>작업 상태 → 표시 색(진행 중 파랑, 성공 초록, 경고 노랑, 그 외 빨강).</summary>
    public static readonly IValueConverter TaskBrush =
        new FuncValueConverter<string?, IBrush>(status => LevelBrush(StatusNames.TaskLevel(status)));

    /// <summary>작업 상태 → 화면 이름(진행 중·완료·경고·실패).</summary>
    public static readonly IValueConverter TaskStatusName = new FuncValueConverter<string?, string>(StatusNames.Task);

    /// <summary>서버가 적은 까닭 → 흔한 것은 쉬운 말을 앞줄에 붙인 글.</summary>
    public static readonly IValueConverter Explained = new FuncValueConverter<string?, string>(text => ErrorText.Explain(text ?? string.Empty));

    /// <summary>사용률(0~100) → 막대 색(80% 부터 노랑, 90% 부터 빨강).</summary>
    public static readonly IValueConverter UsageBrush = new FuncValueConverter<double, IBrush>(percent =>
        StatusNames.UsageLevel(percent) is var level and not StatusLevel.Neutral ? LevelBrush(level) : RunningBrush);

    public static readonly IValueConverter TaskTitle =
        new FuncValueConverter<PveTask?, string>(task => task is null ? string.Empty : TaskTypes.Describe(task));

    /// <summary>아이콘 리소스 키("IconPlay") → 경로 도형.</summary>
    public static readonly IValueConverter Icon = new FuncValueConverter<string?, Geometry?>(key =>
        key is not null && Avalonia.Application.Current?.TryGetResource(key, Avalonia.Application.Current.ActualThemeVariant, out var value) == true
            ? value as Geometry
            : null);

    public static IBrush StatusToBrush(string? status)
    {
        return LevelBrush(StatusNames.ResourceLevel(status));
    }

    public static IBrush LevelBrush(StatusLevel level)
    {
        return level switch
        {
            StatusLevel.Good => OkBrush,
            StatusLevel.Busy => RunningBrush,
            StatusLevel.Warning => WarnBrush,
            StatusLevel.Error => ErrorBrush,
            _ => NeutralBrush
        };
    }
}
