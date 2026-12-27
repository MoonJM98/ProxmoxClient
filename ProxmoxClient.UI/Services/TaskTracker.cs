using System.Collections.ObjectModel;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using ProxmoxClient.Core.Api;
using ProxmoxClient.Core.Models;
using ProxmoxClient.UI.Localization;
using ProxmoxClient.UI.ViewModels;

namespace ProxmoxClient.UI.Services;

/// <summary>
///     이 앱에서 시작한 서버 작업을 끝까지 지켜보고 결과를 알린다 — 화면을 떠나도 실패를 놓치지 않는다.
///     어느 화면이 시작했든 통신 계층(<see cref="ProxmoxApiClient.TaskStarted" />)이 알려 주므로 화면은 결과를 따로 알리지 않는다.
///     성공은 잠깐 보이는 알림, 실패·경고는 닫을 때까지 남는 알림([로그 보기])이다. UI 스레드에서만 쓴다.
/// </summary>
public sealed partial class TaskTracker : ObservableObject, IDisposable
{
    private const int Capacity = 50;
    private const string Unknown = "unknown";
    private static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(1);

    private static readonly AsyncLocal<Action<PveTask>?> Follower = new();

    private readonly ProxmoxApiClient _api;
    private readonly CancellationTokenSource _lifetime = new();
    private readonly Dictionary<string, Task<PveTask>> _watching = new(StringComparer.Ordinal);
    private readonly HashSet<string> _silent = new(StringComparer.Ordinal);
    private readonly List<Notice> _notices = [];

    public TaskTracker(ProxmoxApiClient api)
    {
        _api = api;
        api.TaskStarted += OnTaskStarted;
        api.TaskStopping += OnTaskStopping;
        Current = this;
    }

    /// <summary>지금 연결한 서버의 것 — 서버를 모르는 공용 표가 제가 시작한 작업을 따라갈 때 쓴다.</summary>
    public static TaskTracker? Current { get; private set; }

    /// <summary>
    ///     이 흐름에서 보낸 요청이 작업을 시작하면 부를 것 — 그 사이 다른 화면이 시작한 작업과 섞이지 않는다.
    ///     입력 창(<see cref="Views.Shared.FormSheet" />)은 창을 연 흐름의 것을 이어받는다.
    /// </summary>
    public static Action<PveTask>? Following
    {
        get => Follower.Value;
        set => Follower.Value = value;
    }

    /// <summary>이 앱에서 시작한 작업(새 것이 위).</summary>
    public ObservableCollection<PveTask> Items { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasRunning))]
    public partial int RunningCount { get; private set; }

    public bool HasRunning => RunningCount > 0;

    /// <summary>작업이 시작됐거나 끝났다 — 목록을 바로 고칠 때 쓴다.</summary>
    public event Action<PveTask>? Changed;

    /// <summary>이 게스트에 걸린 진행 중인 작업(없으면 null).</summary>
    public PveTask? RunningFor(int vmid)
    {
        var id = vmid.ToString();
        return Items.FirstOrDefault(t => t.IsRunning && t.Id == id);
    }

    /// <summary>
    ///     서버의 작업 목록에 이 앱의 것을 겹친다(새 것이 위). 서버의 목록은 몇 초 늦어 앱의 것이 먼저고, 결과를 읽지 못한 작업만
    ///     서버를 따른다. 앱의 것은 사본으로 준다 — 받은 쪽이 다음 목록을 덮어써도 지켜보는 작업은 그대로다.
    /// </summary>
    public List<PveTask> Merge(IEnumerable<PveTask> server)
    {
        var rows = server.DistinctBy(t => t.Upid).ToDictionary(t => t.Upid);
        foreach (var own in Items)
        {
            if (own.Status == Unknown && rows.ContainsKey(own.Upid)) continue;

            var copy = new PveTask();
            copy.CopyFrom(own);
            rows[own.Upid] = copy;
        }

        return [.. rows.Values.OrderByDescending(t => t.StartTimeUtc).ThenBy(t => t.Upid, StringComparer.Ordinal)];
    }

    /// <summary>
    ///     작업이 끝나기를 기다린다. 이미 지켜보는 작업이면 함께 기다린다(서버에 따로 묻지 않는다).
    ///     결과를 읽지 못하면 상태가 "unknown" 이다. 연결이 닫히면 취소로 끝난다.
    /// </summary>
    public Task<PveTask> WaitAsync(string upid)
    {
        if (_watching.TryGetValue(upid, out var running)) return running;

        var task = ProxmoxApiClient.ParseUpid(upid);
        task.Status = "running";
        Items.Insert(0, task);
        while (Items.Count > Capacity && Items.LastOrDefault(t => !t.IsRunning) is { } oldest) Items.Remove(oldest);
        var watch = WatchAsync(task);
        _watching[upid] = watch;
        Update(task);
        return watch;
    }

    /// <summary>결과를 알리지 않는다 — 부른 쪽이 직접 알린다.</summary>
    public void Silence(string upid)
    {
        _silent.Add(upid);
    }

    public Task OpenLogAsync(PveTask task)
    {
        return AppServices.Navigator.PushAsync(new TaskLogViewModel(_api, task));
    }

    public void Dispose()
    {
        if (Current == this) Current = null;
        _api.TaskStarted -= OnTaskStarted;
        _api.TaskStopping -= OnTaskStopping;
        _lifetime.Cancel();
        foreach (var notice in _notices) notice.Close(); // 끊긴 서버의 로그는 열 수 없다
    }

    private void OnTaskStarted(string upid)
    {
        var following = Following; // 요청을 보낸 흐름에서만 알 수 있다
        Dispatcher.UIThread.Post(() =>
        {
            if (_lifetime.IsCancellationRequested) return;

            _ = WaitAsync(upid);
            if (Items.FirstOrDefault(t => t.Upid == upid) is { } task) following?.Invoke(task);
        });
    }

    private void OnTaskStopping(string upid, bool stopping)
    {
        Dispatcher.UIThread.Post(() =>
        {
            if (stopping) _silent.Add(upid);
            else _silent.Remove(upid);
        }, DispatcherPriority.Send); // 화면이 바쁘면 기본 순위는 작업의 결과(await 뒤)보다 늦다
    }

    private async Task<PveTask> WatchAsync(PveTask task)
    {
        await Task.Yield(); // _watching 에 넣은 뒤에 시작한다
        try
        {
            task.CopyFrom(await _api.WaitTaskAsync(task.Upid, PollInterval, _lifetime.Token));
        }
        catch (Exception) when (_lifetime.IsCancellationRequested)
        {
            throw new OperationCanceledException(_lifetime.Token);
        }
        catch (Exception ex)
        {
            task.Status = Unknown;
            task.EndTimeUtc = DateTime.UtcNow; // 걸린 시간이 계속 늘지 않게
            // 세션 만료(401)는 따로 알린다
            if (ex is not ProxmoxApiException { StatusCode: 401 })
                Announce(task, L.T("TaskNotice_Unknown", TaskTypes.Describe(task)), ErrorText.Describe(ex));
            Update(task);
            return task;
        }

        if (!_silent.Contains(task.Upid)) Announce(task);
        Update(task);
        return task;
    }

    private void Announce(PveTask task)
    {
        var name = TaskTypes.Describe(task);
        if (task.IsOk) AppServices.Dialogs.Toast(L.T("Task_Done", name));
        else
            Announce(task, L.T(StatusNames.TaskLevel(task.Status) switch
            {
                StatusLevel.Warning => "TaskNotice_Warning",
                StatusLevel.Neutral => "TaskNotice_Aborted",
                _ => "TaskNotice_Failed"
            }, name), ErrorText.Explain(task.Status));
    }

    private void Announce(PveTask task, string title, string message)
    {
        var notice = new Notice(title, message)
        {
            IsWarning = StatusNames.TaskLevel(task.Status) != StatusLevel.Error,
            ActionText = L.T("TaskNotice_OpenLog"),
            Action = () => OpenLogAsync(task)
        };
        _notices.Add(notice);
        AppServices.Dialogs.Notify(notice);
    }

    private void Update(PveTask task)
    {
        RunningCount = Items.Count(t => t.IsRunning);
        Changed?.Invoke(task);
    }
}
