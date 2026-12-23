using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ProxmoxClient.Core.Api;
using ProxmoxClient.Core.Models;
using ProxmoxClient.UI.Localization;
using ProxmoxClient.UI.Services;
using ProxmoxClient.UI.Views;
using ProxmoxClient.UI.Views.Shared;

namespace ProxmoxClient.UI.ViewModels;

public enum TaskFilter
{
    All,
    Running,
    Failed
}

/// <summary>작업 탭과, 게스트 줄에 붙는 진행 표시.</summary>
public sealed partial class ClusterViewModel
{
    private const int TaskPage = 50;
    private IReadOnlyList<PveTask> _serverTasks = [];
    private int _taskLimit = TaskPage;

    public ObservableCollection<PveTask> Tasks { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(TaskFilterAll), nameof(TaskFilterRunning), nameof(TaskFilterFailed),
        nameof(TaskEmptyText))]
    public partial TaskFilter TaskFilter { get; set; }

    public bool TaskFilterAll
    {
        get => TaskFilter == TaskFilter.All;
        set
        {
            if (value) TaskFilter = TaskFilter.All;
        }
    }

    public bool TaskFilterRunning
    {
        get => TaskFilter == TaskFilter.Running;
        set
        {
            if (value) TaskFilter = TaskFilter.Running;
        }
    }

    public bool TaskFilterFailed
    {
        get => TaskFilter == TaskFilter.Failed;
        set
        {
            if (value) TaskFilter = TaskFilter.Failed;
        }
    }

    /// <summary>하단 '작업' 탭 배지 — 다른 곳에서 시작한 작업(예약 백업 등)도 센다.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasRunningTasks))]
    public partial int RunningTaskCount { get; private set; }

    public bool HasRunningTasks => RunningTaskCount > 0;

    /// <summary>진행 중인 작업의 걸린 시간을 새로 고칠 때마다 다시 그리게 한다.</summary>
    [ObservableProperty] public partial DateTime Now { get; private set; } = DateTime.UtcNow;

    [ObservableProperty] public partial bool HasMoreTasks { get; private set; }

    [ObservableProperty] public partial bool IsTaskListEmpty { get; private set; }

    public string TaskEmptyText => L.T(TaskFilter switch
    {
        TaskFilter.Running => "Phone_NoRunningTasks",
        TaskFilter.Failed => "Phone_NoFailedTasks",
        _ => "Cluster_NoTasks"
    });

    /// <summary>작업 목록만 못 읽었을 때(권한 없음 등) — 작업 탭에 알린다. 나머지 탭은 그대로 보인다.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasTasksError))]
    public partial string? TasksErrorMessage { get; private set; }

    public bool HasTasksError => TasksErrorMessage is not null;

    partial void OnTaskFilterChanged(TaskFilter value)
    {
        _taskLimit = TaskPage;
        ApplyTasks();
    }

    /// <summary>서버의 최근 작업 + 이 앱이 방금 시작한 작업(서버 목록에는 몇 초 늦게 나온다), 새 것이 위.</summary>
    private List<PveTask> AllTasks()
    {
        return [.. Session.Tasks.Items.Concat(_serverTasks).DistinctBy(t => t.Upid).OrderByDescending(t => t.StartTimeUtc)];
    }

    private void ApplyTasks()
    {
        var all = AllTasks();
        var shown = all.Where(t => TaskFilter switch
        {
            TaskFilter.Running => IsWork(t),
            TaskFilter.Failed => StatusNames.TaskLevel(t.Status) == StatusLevel.Error,
            _ => true
        }).ToList();
        CollectionSync.Sync(Tasks, shown.Take(_taskLimit).ToList(), t => t.Upid, (current, incoming) => current.CopyFrom(incoming));
        Now = DateTime.UtcNow;
        RunningTaskCount = all.Count(IsWork);
        HasMoreTasks = shown.Count > _taskLimit;
        IsTaskListEmpty = IsLoaded && shown.Count == 0 && !HasTasksError;
    }

    /// <summary>열려 있는 콘솔도 서버에는 진행 중인 작업으로 나온다 — 기다릴 일이 아니므로 뺀다.</summary>
    private static bool IsWork(PveTask task)
    {
        return task.IsRunning && !task.Type.StartsWith("vnc", StringComparison.Ordinal)
                              && !task.Type.StartsWith("spice", StringComparison.Ordinal);
    }

    [RelayCommand]
    private void ShowMoreTasks()
    {
        _taskLimit += TaskPage;
        ApplyTasks();
    }

    [RelayCommand]
    private Task OpenTask(PveTask task)
    {
        return AppServices.Navigator.PushAsync(new TaskLogViewModel(Session, task));
    }

    /// <summary>작업 줄의 ⋯·길게 누르기 — 로그, 그 작업의 게스트, 중지.</summary>
    [RelayCommand(AllowConcurrentExecutions = true)]
    private Task ShowTaskMenu(PveTask task)
    {
        var actions = new List<SheetAction> { PhoneSheet.Action(L.T("TaskNotice_OpenLog"), "IconList", () => OpenTask(task)) };
        if (_allGuests.FirstOrDefault(g => g.VmId.ToString() == task.Id) is { } guest)
            actions.Add(PhoneSheet.Action(L.T("Phone_OpenGuest"), "IconMonitor", () => OpenGuest(guest)));
        if (task.IsRunning)
            actions.Add(PhoneSheet.Action(L.T("Phone_StopTask"), "IconSquare", () => StopTaskAsync(task), danger: true));
        return PhoneSheet.ChooseAsync(TaskTypes.Describe(task), actions, StatusNames.Task(task.Status), StatusNames.TaskLevel(task.Status));
    }

    private async Task StopTaskAsync(PveTask task)
    {
        var title = L.T("Phone_StopTask");
        if (!await AppServices.Dialogs.ConfirmAsync(title, L.T("Phone_StopTaskConfirm", TaskTypes.Describe(task)), title, true)) return;

        try
        {
            using (WriteConfirmation.Begin(title, confirmed: true)) await GuestTasks.StopTaskAsync(Session, task);
            AppServices.Dialogs.Toast(L.T("TasksTab_Stopped"));
        }
        catch (Exception ex)
        {
            await AppServices.Dialogs.AlertAsync(L.T("Task_FailedTitle"), ErrorText.Describe(ex));
        }

        await RefreshAsync(false);
    }

    /// <summary>이 앱이 시작한 작업이 시작됐거나 끝났다 — 주기 새로 고침을 기다리지 않고 바로 보인다.</summary>
    private void OnTaskChanged(PveTask task)
    {
        ApplyTasks();
        if (_allGuests.FirstOrDefault(g => g.VmId.ToString() == task.Id) is not { } guest) return;

        if (task.IsRunning) guest.RunningTask = task;
        else _ = FinishAsync(guest, task);
    }

    /// <summary>클러스터 목록의 상태는 몇 초 늦다 — 실시간 상태를 넣은 뒤에 진행 표시를 지운다.</summary>
    private async Task FinishAsync(PveResource guest, PveTask task)
    {
        try
        {
            if (await Session.Api.GetGuestCurrentStatusAsync(guest.Node, guest.Kind, guest.VmId) is { Length: > 0 } status)
                guest.HoldStatus(status);
        }
        catch (Exception)
        {
            // 지웠거나 다른 노드로 옮긴 게스트 — 아래 새로 고침이 목록을 맞춘다
        }

        if (guest.RunningTask?.Upid == task.Upid) guest.RunningTask = null;
        if (_isShown) await _refresher.RefreshNowAsync();
    }

    /// <summary>다른 곳(웹 화면·예약 백업)에서 시작한 게스트 작업도 그 줄에 보인다.</summary>
    private void MarkRunning()
    {
        var running = AllTasks().Where(t => t.IsRunning && IsGuestTask(t)).DistinctBy(t => t.Id).ToDictionary(t => t.Id);
        foreach (var guest in _allGuests)
        {
            // 이 앱이 시작한 작업은 OnTaskChanged 가 붙이고 뗀다(번호가 없으면 서버의 답을 기다리는 중)
            if (guest.RunningTask is { } task && (task.Upid.Length == 0 || Session.Tasks.Items.Contains(task))) continue;

            var found = running.GetValueOrDefault(guest.VmId.ToString());
            if (found?.Upid != guest.RunningTask?.Upid) guest.RunningTask = found;
        }
    }

    private static bool IsGuestTask(PveTask task)
    {
        return task.Type.StartsWith("qm", StringComparison.Ordinal) || task.Type.StartsWith("vz", StringComparison.Ordinal);
    }
}
