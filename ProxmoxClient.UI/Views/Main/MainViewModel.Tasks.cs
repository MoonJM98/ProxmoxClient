using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ProxmoxClient.Core.Models;
using ProxmoxClient.UI.Localization;
using ProxmoxClient.UI.Services;
using ProxmoxClient.UI.ViewModels;

namespace ProxmoxClient.UI.Views.Main;

/// <summary>작업 탭 — 서버의 최근 작업과 이 앱이 시작한 작업, 검색·필터.</summary>
public sealed partial class MainViewModel
{
    private const int TaskListCapacity = 100;

    public ObservableCollection<PveTask> Tasks { get; } = [];

    /// <summary>검색·필터에 맞는 작업(새 것이 위).</summary>
    public ObservableCollection<PveTask> VisibleTasks { get; } = [];

    [ObservableProperty] public partial PveTask? SelectedTask { get; set; }

    [ObservableProperty] public partial string TaskQuery { get; set; } = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsTaskFilterAll), nameof(IsTaskFilterRunning), nameof(IsTaskFilterFailed))]
    public partial TaskFilter TaskFilter { get; set; }

    public bool IsTaskFilterAll
    {
        get => TaskFilter == TaskFilter.All;
        set { if (value) TaskFilter = TaskFilter.All; }
    }

    public bool IsTaskFilterRunning
    {
        get => TaskFilter == TaskFilter.Running;
        set { if (value) TaskFilter = TaskFilter.Running; }
    }

    public bool IsTaskFilterFailed
    {
        get => TaskFilter == TaskFilter.Failed;
        set { if (value) TaskFilter = TaskFilter.Failed; }
    }

    [ObservableProperty] public partial string TaskCountText { get; private set; } = string.Empty;

    /// <summary>탭 머리의 개수 — 열어 둔 콘솔은 기다릴 작업이 아니므로 세지 않는다.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasRunningTasks))]
    public partial int RunningTaskCount { get; private set; }

    public bool HasRunningTasks => RunningTaskCount > 0;

    /// <summary>작업 목록을 읽지 못한 까닭(권한 없음 등) — 나머지 화면은 그대로 보인다.</summary>
    [ObservableProperty] public partial string? TasksError { get; private set; }

    public bool IsTaskListFiltered => TaskFilter != TaskFilter.All || !string.IsNullOrWhiteSpace(TaskQuery);

    public bool HasNoTasks => IsLoaded && TasksError is null && Tasks.Count == 0;

    public bool HasNoTaskMatches => Tasks.Count > 0 && VisibleTasks.Count == 0;

    /// <summary>진행 중인 작업의 걸린 시간을 세는 기준 — 매 틱 알린다.</summary>
    public DateTime Now => DateTime.UtcNow;

    partial void OnTaskQueryChanged(string value)
    {
        ArrangeVisibleTasks();
    }

    partial void OnTaskFilterChanged(TaskFilter value)
    {
        ArrangeVisibleTasks();
    }

    [RelayCommand]
    private void ClearTaskSearch()
    {
        TaskQuery = string.Empty;
        TaskFilter = TaskFilter.All;
    }

    private void ShowFailedTasks()
    {
        TaskQuery = string.Empty;
        TaskFilter = TaskFilter.Failed;
        NavIndex = 3;
    }

    /// <returns>읽지 못했으면 null — 화면의 목록을 그대로 둔다.</returns>
    private async Task<IReadOnlyList<PveTask>?> ReadTasksAsync()
    {
        try
        {
            var tasks = await Session.Api.GetClusterTasksAsync().ConfigureAwait(true);
            TasksError = null;
            return tasks;
        }
        catch (Exception ex) when (IsTransientError(ex))
        {
            if (!_disposed) TasksError = L.T("Cluster_TasksFailed", ErrorText.Describe(ex));
            return null;
        }
    }

    /// <summary>서버 목록에 이 앱이 시작한 작업을 겹친다 — 그쪽은 1초마다 확인하므로 서버 목록보다 늦지 않다.</summary>
    private void SyncTasks(IEnumerable<PveTask> fresh)
    {
        var rows = fresh.DistinctBy(t => t.Upid).ToDictionary(t => t.Upid);
        foreach (var own in Session.Tasks.Items)
            if (StatusNames.TaskLevel(own.Status) != StatusLevel.Neutral || !rows.ContainsKey(own.Upid))
                rows[own.Upid] = own;

        CollectionSync.Sync(Tasks,
            rows.Values.OrderByDescending(t => t.StartTimeUtc).ThenBy(t => t.Upid, StringComparer.Ordinal)
                .Take(TaskListCapacity).ToList(),
            t => t.Upid, (current, next) => current.CopyFrom(next));
        ArrangeVisibleTasks();
    }

    private void UpsertTask(PveTask task)
    {
        if (Tasks.FirstOrDefault(t => t.Upid == task.Upid) is { } row) row.CopyFrom(task);
        else Tasks.Insert(0, task);
        ArrangeVisibleTasks();
    }

    private void ArrangeVisibleTasks()
    {
        var visible = Tasks.Where(MatchesFilter).Where(MatchesQuery).ToList();
        CollectionSync.Arrange(VisibleTasks, visible);
        TaskCountText = IsTaskListFiltered ? $"{visible.Count} / {Tasks.Count}" : L.T("Main2_Count", Tasks.Count);
        RunningTaskCount = Tasks.Count(t => t.IsRunning
                                            && t.Type is not ("vncproxy" or "vncshell" or "termproxy" or "spiceproxy" or "spiceshell"));
        OnPropertyChanged(nameof(HasNoTasks));
        OnPropertyChanged(nameof(HasNoTaskMatches));
        RowsArranged?.Invoke();
    }

    private bool MatchesFilter(PveTask task)
    {
        return TaskFilter switch
        {
            TaskFilter.Running => task.IsRunning,
            TaskFilter.Failed => StatusNames.TaskLevel(task.Status) == StatusLevel.Error,
            _ => true
        };
    }

    /// <summary>보이는 글자(작업 이름·대상·노드·사용자)와 서버의 종류 이름(qmstart)에서 낱말을 모두 찾는다.</summary>
    private bool MatchesQuery(PveTask task)
    {
        var text = $"{TaskTypes.Describe(task)} {task.Type} {task.Node} {task.User}";
        return TaskQuery.Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .All(word => text.Contains(word, StringComparison.CurrentCultureIgnoreCase));
    }

    /// <summary>작업 줄 더블클릭·[로그 보기] — 그 작업의 로그 화면.</summary>
    [RelayCommand]
    private Task OpenTaskAsync(PveTask task)
    {
        return AppServices.Navigator.PushAsync(new TaskLogViewModel(Session.Api, task));
    }
}
