using Avalonia.Data.Converters;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using ProxmoxClient.Core.Models;
using ProxmoxClient.UI.Localization;
using ProxmoxClient.UI.Services;
using ProxmoxClient.UI.Views.Shared;

namespace ProxmoxClient.UI.Converters;

/// <summary>휴대폰 목록·상세에서만 쓰는 표시 변환기.</summary>
public static class PhoneConv
{
    /// <summary>"종료 중…" 칩 색.</summary>
    public static readonly IBrush BusyBrush = StatusChip.BrushOf(StatusLevel.Busy);

    /// <summary>한 줄에 놓는 전원 단추 → 줄의 최대 폭(넓은 화면에서 단추가 늘어지지 않게).</summary>
    public static readonly IValueConverter TilesWidth = new FuncValueConverter<int, double>(count => count * 140);

    /// <summary>게스트·노드·스토리지 상태 → 상태 칩 색(휴대폰 표의 칩과 같은 색).</summary>
    public static readonly IValueConverter StatusChipBrush =
        new FuncValueConverter<string?, IBrush>(status => StatusChip.BrushOf(StatusNames.ResourceLevel(status)));

    /// <summary>(게스트 상태, 잠긴 까닭) → "실행 중", 잠겼으면 "백업 중".</summary>
    public static readonly IMultiValueConverter GuestState = new FuncMultiValueConverter<string?, string>(values =>
        values.ToList() is [var status, var locked] ? StatusNames.Guest(status, locked) : string.Empty);

    /// <summary>HA 상태 → "HA 실행 중".</summary>
    public static readonly IValueConverter HaState = new FuncValueConverter<string?, string>(StatusNames.Ha);

    public static readonly IValueConverter HaBrush =
        new FuncValueConverter<string?, IBrush>(state => StatusChip.BrushOf(StatusNames.HaLevel(state)));

    /// <summary>작업 상태 → 상태 칩 색.</summary>
    public static readonly IValueConverter TaskChipBrush =
        new FuncValueConverter<string?, IBrush>(status => StatusChip.BrushOf(StatusNames.TaskLevel(status)));

    /// <summary>진행 중인 작업 → "종료 중…".</summary>
    public static readonly IValueConverter Doing =
        new FuncValueConverter<PveTask?, string?>(task => task is null ? null : GuestTasks.Doing(task));

    /// <summary>진행 중인 작업 → "오후 3:12:05 시작".</summary>
    public static readonly IValueConverter Started = new FuncValueConverter<PveTask?, string?>(task =>
        task is null ? null : L.T("Phone_StartedAt", Format.LocalTime(task.StartTimeUtc)));

    /// <summary>(시작, 끝, 지금) → 걸린 시간. 끝나지 않았으면 지금까지.</summary>
    public static readonly IMultiValueConverter TaskDuration = new FuncMultiValueConverter<DateTime?, string>(values =>
    {
        var times = values.ToList();
        return times is [{ } start, var end, var now] ? Format.Duration((end ?? now ?? DateTime.UtcNow) - start) : string.Empty;
    });
}
