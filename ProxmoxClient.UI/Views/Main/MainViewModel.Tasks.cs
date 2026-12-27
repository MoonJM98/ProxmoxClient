using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ProxmoxClient.Core.Models;
using ProxmoxClient.UI.Localization;
using ProxmoxClient.UI.Services;
using ProxmoxClient.UI.ViewModels;

namespace ProxmoxClient.UI.Views.Main;

/// <summary>작업 탭 — 서버의 최근 작업(<see cref="RecentTasks" />)의 검색·필터와, 다른 탭에서 펼쳐 두는 아래 작업 목록.</summary>
public sealed partial class MainViewModel
{
    private const int TasksTab = 3;

    public ObservableCollection<PveTask> Tasks => Session.RecentTasks.Items;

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

    public bool IsTaskListFiltered => TaskFilter != TaskFilter.All || !string.IsNullOrWhiteSpace(TaskQuery);

    public bool HasNoTasks => IsLoaded && Session.RecentTasks.Error is null && Tasks.Count == 0;

    public bool HasNoTaskMatches => Tasks.Count > 0 && VisibleTasks.Count == 0;

    /// <summary>아래 작업 목록을 펼쳐 두었다(상태줄의 작업 칩). 작업 탭에서는 같은 목록이라 감춘다.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowTaskDock))]
    public partial bool IsTaskDockOpen { get; set; }

    public bool ShowTaskDock => IsTaskDockOpen && !ShowTasksPanel;

    public bool IsTaskChipVisible => !ShowTasksPanel;

    partial void OnIsTaskDockOpenChanged(bool value)
    {
        if (_applyingSettings) return;

        _ = UpdateSettingsAsync(s => s with { TaskPanelOpen = value });
        SeeFailures(Tasks);
    }

    partial void OnNavIndexChanged(int oldValue, int newValue)
    {
        if (oldValue == TasksTab || newValue == TasksTab) SeeFailures(VisibleTasks);
    }

    /// <summary>
    ///     목록을 펼치고 접을 때, 작업 탭에 들어가고 나올 때 거기 보인 실패는 본 것이다. 보이는 내내 그러면
    ///     펼쳐 둔 채 자리를 비운 사이의 실패를 알리지 못한다.
    /// </summary>
    private void SeeFailures(IEnumerable<PveTask> shown)
    {
        Session.RecentTasks.MarkSeen(shown);
        if (IsLoaded) UpdateOverview();
    }

    [RelayCommand]
    private void ToggleTaskDock()
    {
        IsTaskDockOpen = !IsTaskDockOpen;
    }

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
        NavIndex = TasksTab;
    }

    private void ArrangeVisibleTasks()
    {
        var visible = Tasks.Where(MatchesFilter).Where(MatchesQuery).ToList();
        CollectionSync.Arrange(VisibleTasks, visible);
        TaskCountText = IsTaskListFiltered ? $"{visible.Count} / {Tasks.Count}" : L.T("Main2_Count", Tasks.Count);
        OnPropertyChanged(nameof(HasNoTasks));
        OnPropertyChanged(nameof(HasNoTaskMatches));
        RowsArranged?.Invoke();
    }

    private bool MatchesFilter(PveTask task)
    {
        return TaskFilter switch
        {
            TaskFilter.Running => TaskTypes.IsWork(task),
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
