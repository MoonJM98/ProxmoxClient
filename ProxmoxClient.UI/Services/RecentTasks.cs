using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using ProxmoxClient.Core.Api;
using ProxmoxClient.Core.Models;
using ProxmoxClient.UI.Localization;
using ProxmoxClient.UI.ViewModels;

namespace ProxmoxClient.UI.Services;

/// <summary>
///     서버의 최근 작업(다른 사람·예약 작업까지) — 메인 화면과 관리 창이 한 목록을 함께 쓴다. 읽기는 보이는 화면이 시킨다.
///     이 앱이 시작한 작업은 <see cref="TaskTracker" /> 의 것을 겹친다 — 1초마다 확인하므로 서버 목록보다 늦지 않다.
/// </summary>
public sealed partial class RecentTasks : ObservableObject
{
    private const int Capacity = 100;

    private readonly ProxmoxApiClient _api;
    private readonly TaskTracker _own;

    public RecentTasks(ProxmoxApiClient api, TaskTracker own)
    {
        _api = api;
        _own = own;
        own.Changed += Upsert;
    }

    /// <summary>새 것이 위.</summary>
    public ObservableCollection<PveTask> Items { get; } = [];

    /// <summary>열어 둔 콘솔은 기다릴 작업이 아니므로 세지 않는다.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasRunning))]
    public partial int RunningCount { get; private set; }

    public bool HasRunning => RunningCount > 0;

    /// <summary>지난 하루에 실패한 작업 수.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasFailed))]
    public partial int FailedCount { get; private set; }

    public bool HasFailed => FailedCount > 0;

    /// <summary>도는 것도 실패한 것도 없다.</summary>
    public bool IsQuiet => !HasRunning && !HasFailed;

    /// <summary>목록을 읽지 못한 까닭(권한 없음 등) — 읽었던 목록은 그대로 둔다.</summary>
    [ObservableProperty] public partial string? Error { get; private set; }

    /// <summary>읽었는데 작업이 없다.</summary>
    [ObservableProperty] public partial bool IsEmpty { get; private set; }

    /// <summary>진행 중인 작업의 걸린 시간을 세는 기준.</summary>
    public DateTime Now => DateTime.UtcNow;

    /// <summary>목록이나 그 안의 작업이 바뀌었다.</summary>
    public event Action? Changed;

    public async Task RefreshAsync()
    {
        Apply(await ReadAsync());
    }

    /// <returns>읽지 못했으면 null.</returns>
    public async Task<IReadOnlyList<PveTask>?> ReadAsync()
    {
        try
        {
            var tasks = await _api.GetClusterTasksAsync();
            Error = null;
            return tasks;
        }
        catch (Exception ex)
        {
            Error = L.T("Cluster_TasksFailed", ErrorText.Describe(ex));
            return null;
        }
    }

    public void Apply(IReadOnlyList<PveTask>? fresh)
    {
        if (fresh is null) return;

        var rows = fresh.DistinctBy(t => t.Upid).ToDictionary(t => t.Upid);
        foreach (var own in _own.Items)
            if (StatusNames.TaskLevel(own.Status) != StatusLevel.Neutral || !rows.ContainsKey(own.Upid))
                rows[own.Upid] = own;

        CollectionSync.Sync(Items,
            rows.Values.OrderByDescending(t => t.StartTimeUtc).ThenBy(t => t.Upid, StringComparer.Ordinal)
                .Take(Capacity).ToList(),
            t => t.Upid, (current, next) => current.CopyFrom(next));
        Count();
    }

    /// <summary>걸린 시간을 다시 그리게 한다 — 새로 고침을 멈춰 두어도 시간은 간다.</summary>
    public void Tick()
    {
        OnPropertyChanged(nameof(Now));
    }

    private void Upsert(PveTask task)
    {
        if (Items.FirstOrDefault(t => t.Upid == task.Upid) is { } row) row.CopyFrom(task);
        else Items.Insert(0, task);
        Count();
    }

    private void Count()
    {
        RunningCount = Items.Count(t => t.IsRunning
                                        && t.Type is not ("vncproxy" or "vncshell" or "termproxy" or "spiceproxy" or "spiceshell"));
        FailedCount = ClusterTotals.CountFailed(Items);
        IsEmpty = Items.Count == 0;
        OnPropertyChanged(nameof(IsQuiet));
        Tick();
        Changed?.Invoke();
    }
}
