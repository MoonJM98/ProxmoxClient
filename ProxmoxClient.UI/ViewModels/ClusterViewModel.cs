using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ProxmoxClient.Core.Models;
using ProxmoxClient.Core.Settings;
using ProxmoxClient.UI.Localization;
using ProxmoxClient.UI.Services;
using ProxmoxClient.UI.Views;

namespace ProxmoxClient.UI.ViewModels;

/// <summary>로그인 후 메인 화면 — 게스트·노드·스토리지·작업 탭. 보이는 동안 앱 설정의 간격으로 새로 고친다.</summary>
public sealed partial class ClusterViewModel : ViewModelBase, IServerHome, IDisposable
{
    private const int TasksSection = 3;
    private readonly PeriodicRefresher _refresher;
    private bool _isShown;
    private bool _handedOff;
    private DateTime _loadedAt;
    private ByteDisplayUnit _shownUnit;

    public ClusterViewModel(ServerSession session)
    {
        Session = session;
        _groups = new GuestGroups(session.Profile.Id);
        SectionIndex = GuestListStore.Load(session.Profile.Id).Section;
        // 주기·화면 진입·당겨서 새로 고침이 모두 이 하나를 거친다 — 겹쳐 돌아 늦게 온 옛 응답이 새 값을 덮지 않게
        _refresher = new PeriodicRefresher(session.Settings.RefreshInterval, LoadAsync);
        session.Tasks.Changed += OnTaskChanged;
    }

    /// <summary>배치가 바뀌어 태블릿의 홈이 보던 것을 이어받는다.</summary>
    internal ClusterViewModel(HomeState state) : this(state.Session)
    {
        SearchText = state.Query;
        Filter = state.Filter;
        TaskFilter = state.TaskFilter;
        Options = new GuestListOptions { Sort = GuestListStore.Load(Session.Profile.Id).Sort };
        if (state.Overview is not { } overview) return;

        // 태블릿 배치에서 끝난 작업의 진행 표시는 떼어 줄 화면이 없었다
        foreach (var guest in overview.Guests.Where(g => g.RunningTask is { Upid.Length: > 0, IsRunning: false })) guest.RunningTask = null;
        _shownUnit = ByteFormatter.DisplayUnit;
        _serverTasks = state.Tasks;
        Apply(overview, state.LoadedAtUtc);
        ErrorMessage = state.Error;
    }

    public ServerSession Session { get; }

    /// <summary>"관리" 목록 — 데이터센터 화면과 등록된 클러스터 기능(만들기 마법사 등).</summary>
    public IReadOnlyList<MenuEntry> ManagementEntries => _managementEntries ??= BuildManagementEntries();

    private IReadOnlyList<MenuEntry>? _managementEntries;

    private List<MenuEntry> BuildManagementEntries()
    {
        var entries = new List<MenuEntry>();
        if (FeatureRegistry.Datacenter is not null)
            entries.Add(new MenuEntry(L.T("DcWindow_Title"), "IconBuilding", OpenDatacenterCommand));
        entries.AddRange(FeatureRegistry.ClusterFeatures.Where(f => Views.Create.CreateModule.CanRun(Session, f)).OrderBy(f => f.Order)
            .Select(f => new MenuEntry(L.T(f.LabelKey), f.IconKey, RunClusterFeatureCommand, f)));
        return entries;
    }

    /// <summary>만들기 — 게스트가 하나도 없으면 목록 자리에도 둔다. 권한이 없으면 비어 있다.</summary>
    public IEnumerable<MenuEntry> CreateEntries => ManagementEntries.Where(entry =>
        entry.Parameter is ClusterFeature feature && Views.Create.CreateModule.Entries.Contains(feature));

    [RelayCommand]
    private Task OpenDatacenter()
    {
        return FeatureRegistry.Datacenter is { } create
            ? AppServices.Navigator.PushViewAsync(L.T("DcWindow_Title"), create(Session))
            : Task.CompletedTask;
    }

    /// <summary>내 암호·2단계 인증·API 토큰·권한.</summary>
    [RelayCommand]
    private Task OpenAccount()
    {
        return Views.Main.AccountButton.ShowSheetAsync(Session);
    }

    [RelayCommand]
    private async Task RunClusterFeature(ClusterFeature feature)
    {
        try
        {
            await feature.Run(Session);
        }
        catch (Core.Api.WriteCancelledException)
        {
        }
        catch (Exception ex)
        {
            await AppServices.Dialogs.AlertAsync(L.T("Error_Title"), ErrorText.Describe(ex));
        }

        await RefreshAsync(false);
    }

    /// <summary>위쪽 돋보기 — 게스트뿐 아니라 노드·저장소·메뉴까지 찾아 연다.</summary>
    [RelayCommand]
    private static Task Find()
    {
        return Views.Shared.QuickFind.ShowAsync();
    }

    bool IServerHome.CanRun(ClusterFeature feature)
    {
        return Views.Create.CreateModule.CanRun(Session, feature);
    }

    Task IServerHome.RunAsync(ClusterFeature feature)
    {
        return RunClusterFeature(feature);
    }

    public override string Title => Session.DisplayName;

    /// <summary>서버의 답이 늦다 — 제목 줄의 새로고침 그림이 돈다.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Subtitle))]
    public partial bool IsSlow { get; private set; }

    /// <summary>접속한 계정과 서버 버전 — 자동 새로 고침을 껐으면 대신 언제 읽은 값인지.</summary>
    public string Subtitle => IsSlow ? L.T("Main2_Waiting")
        : IsLoaded && !Session.Settings.AutoRefreshOnStart ? L.T("Phone_ManualRefresh", Format.LocalTime(_loadedAt))
        : L.T("Cluster_Subtitle", Session.UserDisplay, Session.Version);

    public ObservableCollection<PveNode> Nodes { get; } = [];

    public ObservableCollection<PveStorage> Storages { get; } = [];

    /// <summary>보이는 탭(0 게스트 · 1 노드 · 2 스토리지 · 3 작업 · 4 관리).</summary>
    [ObservableProperty] public partial int SectionIndex { get; set; }

    partial void OnSectionIndexChanged(int value)
    {
        GuestListStore.Remember(Session.Profile.Id, memory => memory with { Section = value });
    }

    [ObservableProperty] public partial string NodeSummary { get; private set; } = string.Empty;

    [ObservableProperty] public partial bool IsNodeListEmpty { get; private set; }

    [ObservableProperty] public partial bool IsStorageListEmpty { get; private set; }

    /// <summary>지금 볼 문제(꺼진 노드·꽉 찬 스토리지·실패한 작업) — 있을 때만 게스트 탭 맨 위에 보인다.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasProblems), nameof(ProblemText))]
    public partial IReadOnlyList<ClusterProblem> Problems { get; private set; } = [];

    public bool HasProblems => Problems.Count > 0;

    public string ProblemText => Problems switch
    {
        [] => string.Empty,
        [var only] => only.Text,
        [var first, ..] => L.T("Phone_Problems", Problems.Count, first.Text)
    };

    /// <summary>마지막 새로 고침 오류(주기 새로 고침은 대화상자 대신 배너로 알린다). 성공하면 비워진다.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasError), nameof(ErrorBanner), nameof(IsLoading))]
    public partial string? ErrorMessage { get; private set; }

    public bool HasError => ErrorMessage is not null;

    /// <summary>오류와, 화면에 남은 값이 언제 것인지.</summary>
    public string ErrorBanner => IsLoaded ? $"{ErrorMessage}\n{L.T("Phone_LoadedAt", Format.LocalTime(_loadedAt))}" : ErrorMessage ?? string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsLoading))]
    public partial bool IsLoaded { get; private set; }

    /// <summary>첫 읽기를 기다리는 중(실패하면 진행 표시 대신 오류 배너).</summary>
    public bool IsLoading => !IsLoaded && !HasError;

    public override void OnAppearing()
    {
        _isShown = true;
        _ = StartAsync();
    }

    public override void OnDisappearing(bool removed)
    {
        _isShown = false;
        _refresher.Stop();
        if (removed) Dispose();
    }

    /// <summary>설정 화면에서 돌아올 때도 불린다 — 바꾼 간격과 용량 단위를 바로 쓴다.</summary>
    private async Task StartAsync()
    {
        Session.Settings = await new AppSettingsStore().LoadAsync();
        if (!_isShown) return; // 읽는 사이 다른 화면으로 넘어갔다

        Options = Options with { Sort = GuestListStore.Load(Session.Profile.Id).Sort };
        _refresher.Interval = Session.Settings.RefreshInterval;
        if (Session.Settings.AutoRefreshOnStart) _refresher.Start();
        ByteFormatter.DisplayUnit = Session.Settings.ByteUnit;
        if (_shownUnit != ByteFormatter.DisplayUnit)
        {
            // 값이 그대로면 줄이 다시 그려지지 않는다 — 비우고 새로 채운다
            _shownUnit = ByteFormatter.DisplayUnit;
            Guests.Clear();
            GuestRows.Clear();
            Nodes.Clear();
            Storages.Clear();
        }

        await _refresher.RefreshNowAsync();
    }

    HomeState IServerHome.HandOff()
    {
        _handedOff = true;
        Stop();
        return new HomeState(Session)
        {
            Overview = IsLoaded ? new ClusterOverview([.. _allGuests], [.. Nodes], [.. Storages], []) : null,
            Tasks = _serverTasks, LoadedAtUtc = _loadedAt, Error = ErrorMessage,
            Query = QueryWithOptions(), Filter = Filter, TaskFilter = TaskFilter
        };
    }

    public void Dispose()
    {
        Stop();
        if (!_handedOff) Session.Dispose();
    }

    private void Stop()
    {
        Session.Tasks.Changed -= OnTaskChanged;
        _refresher.Dispose();
    }

    [RelayCommand]
    private Task Refresh()
    {
        return RefreshAsync(true);
    }

    /// <summary>클러스터 현황과 최근 작업을 다시 읽는다. <paramref name="userInitiated" /> 가 아니면 오류를 배너로만 알린다.</summary>
    public async Task RefreshAsync(bool userInitiated)
    {
        if (IsRemoved) return;

        await _refresher.RefreshNowAsync();
        if (userInitiated && !IsRemoved && ErrorMessage is { } error)
            await AppServices.Dialogs.AlertAsync(L.T("Error_Title"), error);
    }

    /// <summary>한 번 읽기 — <see cref="PeriodicRefresher" /> 가 겹치지 않게 부른다.</summary>
    private async Task LoadAsync()
    {
        if (IsRemoved) return;

        IsBusy = true;
        try
        {
            var overviewTask = Session.ReadOverviewAsync();
            var tasksTask = Session.Api.GetClusterTasksAsync();
            _ = SlowRead.WatchAsync(Task.WhenAll(overviewTask, tasksTask), slow => IsSlow = slow);
            var overview = await overviewTask;
            string? tasksError = null;
            try
            {
                _serverTasks = await tasksTask;
            }
            catch (Exception ex)
            {
                tasksError = L.T("Cluster_TasksFailed", ErrorText.Describe(ex)); // 작업 목록 권한이 없어도 나머지는 보여 준다
            }

            if (IsRemoved) return;

            TasksErrorMessage = tasksError;
            Apply(overview, DateTime.UtcNow);
            ErrorMessage = null;
        }
        catch (Exception ex)
        {
            if (!IsRemoved) ErrorMessage = ErrorText.Describe(ex);
        }
        finally
        {
            IsBusy = false;
        }
    }

    private void Apply(ClusterOverview overview, DateTime loadedAt)
    {
        IsLoaded = true;
        _loadedAt = loadedAt;
        OnPropertyChanged(nameof(Subtitle));
        ApplyOverview(overview);
        ApplyTasks();
        MarkRunning();
        FindProblems();
    }

    private void FindProblems()
    {
        var failed = Session.RecentTasks.NewFailures(Session.Tasks.Merge(_serverTasks)).Count();
        var problems = ClusterTotals.From(_allGuests, Nodes, Storages, failed).Problems;
        if (!Problems.SequenceEqual(problems)) Problems = problems;
    }

    private void ApplyOverview(ClusterOverview overview)
    {
        ApplyGuests(overview.Guests);
        CollectionSync.Sync(Nodes, overview.Nodes.OrderBy(n => n.Node, StringComparer.OrdinalIgnoreCase).ToList(),
            n => n.Node, (current, incoming) => current.CopyFrom(incoming));
        CollectionSync.Sync(Storages,
            overview.Storages.OrderBy(s => s.Storage, StringComparer.OrdinalIgnoreCase)
                .ThenBy(s => s.Node, StringComparer.OrdinalIgnoreCase).ToList(),
            s => s.Id, (current, incoming) => current.CopyFrom(incoming));

        IsNodeListEmpty = Nodes.Count == 0;
        IsStorageListEmpty = Storages.Count == 0;
        NodeSummary = L.T("Cluster_NodeSummary", Nodes.Count(n => n.IsOnline), Nodes.Count);
    }

    [RelayCommand]
    private Task OpenNode(PveNode node)
    {
        return AppServices.Navigator.PushAsync(new NodeDetailViewModel(Session, node,
            _allGuests.Where(g => g.Node == node.Node).ToList()));
    }

    [RelayCommand]
    private Task OpenStorage(PveStorage storage)
    {
        return FeatureRegistry.Storage is { } create
            ? AppServices.Navigator.PushViewAsync($"{storage.Storage} ({storage.Node})", create(Session, storage))
            : Task.CompletedTask;
    }

    [RelayCommand]
    private Task ShowProblems()
    {
        if (Problems is [var only]) return OpenProblem(only);

        return AppServices.Dialogs.ShowSheetAsync(PhoneSheet.List(L.T("Phone_ProblemsTitle", Problems.Count),
            Problems.Select(p => new MenuEntry(p.Text, p.Level == StatusLevel.Error ? "IconCircleX" : "IconAlertTriangle",
                OpenProblemCommand, p, p.Level == StatusLevel.Error))));
    }

    [RelayCommand]
    private Task OpenProblem(ClusterProblem problem)
    {
        AppServices.Dialogs.CloseSheet();
        switch (problem.Target)
        {
            case PveResource guest:
                return AppServices.Navigator.PushAsync(new GuestDetailViewModel(Session, guest));
            case PveNode node:
                return OpenNode(node);
            case PveStorage storage:
                return OpenStorage(storage);
            default:
                TaskFilter = TaskFilter.Failed;
                SectionIndex = TasksSection;
                return Task.CompletedTask;
        }
    }

    [RelayCommand]
    private Task OpenWeb()
    {
        return Views.Shared.WebLink.OpenAsync(Session.Api.ServerOrigin);
    }

    [RelayCommand]
    private Task CopyAddress()
    {
        return ClipboardHelper.SetTextAsync(Session.Api.ServerOrigin.OriginalString);
    }

    [RelayCommand]
    private async Task Logout()
    {
        var text = L.T("Cluster_LogoutText", Session.DisplayName);
        if (Session.Tasks.RunningCount is var running and > 0) text += "\n\n" + L.T("Phone_LogoutTasks", running);
        if (!await AppServices.Dialogs.ConfirmAsync(L.T("Cluster_LogoutTitle"), text, L.T("Cluster_Logout"))) return;

        await AppServices.Navigator.PopToRootAsync();
    }
}
