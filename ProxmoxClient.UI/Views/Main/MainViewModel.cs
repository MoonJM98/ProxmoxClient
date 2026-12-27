using System.Collections.ObjectModel;
using System.IO;
using System.Net.Http;
using System.Text.Json;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ProxmoxClient.Core.Api;
using ProxmoxClient.Core.Models;
using ProxmoxClient.Core.Profiles;
using ProxmoxClient.Core.Settings;
using ProxmoxClient.UI.Localization;
using ProxmoxClient.UI.Services;
using ProxmoxClient.UI.ViewModels;
using ProxmoxClient.UI.Views.Create;
using ProxmoxClient.UI.Views.Settings;

namespace ProxmoxClient.UI.Views.Main;

/// <summary>
///     데스크톱 메인 화면 뷰모델. 로그인된 <see cref="ServerSession" /> 을 받아 도구 모음·탭(게스트·노드·스토리지·작업)·
///     게스트 상세·전원 동작을 맡는다. 자동 새로고침은 설정한 간격의 타이머로 돈다. 화면을 떠나면(제거) 세션을 정리한다.
/// </summary>
public sealed partial class MainViewModel : ViewModelBase, IServerHome, IDisposable
{
    /// <summary>rrd 그래프 재조회 최소 간격 — rrddata 는 60초 해상도라 1초마다 조회하면 낭비.</summary>
    private static readonly TimeSpan GraphRefreshInterval = TimeSpan.FromSeconds(30);

    private readonly AppSettingsStore _settingsStore = new();
    private readonly DispatcherTimer _timer;

    private AppSettings _settings = new();
    private Task<AppSettings>? _settingsTask;
    private Task _refresh = Task.CompletedTask;
    private Task? _nextRefresh; // 도는 것이 끝나면 한 번 더 — 그사이 들어온 요청이 함께 기다린다
    private DateTime _refreshedAt;
    private PveResource? _watchedGuest;
    private PveNode? _watchedNode;
    private bool _disposed;
    /// <summary>화면이 보이는 중(OnAppearing~OnDisappearing) — 앱이 배경에서 돌아올 때 타이머를 다시 켤지.</summary>
    private bool _visible;
    /// <summary>인증서가 바뀌어 자동 새로고침을 멈췄다 — 배경에서 돌아와도 다시 켜지 않는다.</summary>
    private bool _haltedByCertificate;
    /// <summary>설정을 화면에 옮기는 중 — 사용자가 바꾼 것만 저장한다.</summary>
    private bool _applyingSettings;
    /// <summary>지난번에 고른 게스트 — 목록을 처음 읽은 뒤 한 번 고른다.</summary>
    private int? _rememberedGuest;
    /// <summary>휴대폰 배치의 홈이 넘긴 것 — 화면에 처음 나타날 때 보인다.</summary>
    private HomeState? _taken;

    public MainViewModel(ServerSession session)
    {
        Session = session;
        _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(AppSettings.DefaultRefreshIntervalSeconds) };
        _timer.Tick += async (_, _) => await OnTimerTickAsync();
        AppLifecycle.ForegroundChanged += OnForegroundChanged;
        session.RecentTasks.Changed += ArrangeVisibleTasks; // 목록이 먼저 바뀐 다음 아래에서 쓴다
        session.Tasks.Changed += OnTaskChanged;

        var profile = session.Profile;
        Groups = new GuestGroups(profile.Id);
        ServerInfo = $"{profile.Host}:{profile.Port} · PVE {session.Version} · " +
                     (profile.AuthMode == AuthMode.Password ? L.T("Main_AuthPassword") : L.T("Main_AuthToken"));
        StatusMessage = L.T("MainViewModel_M04");
        Timeframes =
        [
            new TimeframeOption("hour", L.T("MainWindow_24")),
            new TimeframeOption("day", L.T("MainWindow_25")),
            new TimeframeOption("week", L.T("MainWindow_26")),
            new TimeframeOption("month", L.T("MainWindow_27")),
            new TimeframeOption("year", L.T("MainWindow_28"))
        ];
        var memory = GuestListStore.Load(profile.Id);
        NavIndex = memory.Section < 4 ? memory.Section : 0; // 휴대폰의 관리 탭은 여기서 도구 모음이다
        _rememberedGuest = memory.Guest;
    }

    /// <summary>로그인했거나, 배치가 바뀌어 휴대폰의 홈이 보던 것을 이어받는다.</summary>
    internal MainViewModel(HomeState state) : this(state.Session)
    {
        GuestQuery = state.Query;
        GuestFilter = state.Filter;
        TaskFilter = state.TaskFilter;
        _taken = state;
    }

    /// <summary>로그인한 서버 세션 — 이 화면이 떠나면 정리된다.</summary>
    public ServerSession Session { get; }

    public override string Title => Session.DisplayName;

    public IReadOnlyList<TimeframeOption> Timeframes { get; }

    public ObservableCollection<PveResource> Guests { get; } = [];

    public ObservableCollection<PveNode> Nodes { get; } = [];

    public ObservableCollection<PveStorage> Storages { get; } = [];

    [ObservableProperty] public partial bool AutoRefresh { get; set; } = true;

    /// <summary>"○○ 연결됨", 답이 늦으면 "응답을 기다리는 중…", 못 읽었으면 "연결 끊김 · 마지막 갱신 12:03:04".</summary>
    public string ConnectionStatus => IsConnectionLost
        ? IsLoaded ? L.T("Main2_LostSince", _refreshedAt.ToString("HH:mm:ss")) : L.T("Main2_Lost")
        : IsSlow ? L.T("Main2_Waiting") : L.T("Main_ConnectedTo", Session.DisplayName);

    public StatusLevel ConnectionLevel => IsConnectionLost ? StatusLevel.Error : IsSlow ? StatusLevel.Busy : StatusLevel.Good;

    /// <summary>서버의 답이 늦다.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ConnectionStatus), nameof(ConnectionLevel))]
    public partial bool IsSlow { get; private set; }

    [ObservableProperty] public partial string ServerInfo { get; private set; }

    [ObservableProperty] public partial string StatusMessage { get; set; }

    /// <summary>목록을 한 번이라도 읽었다 — 그 전에는 빈 목록 대신 진행 표시를 보인다.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsLoading), nameof(IsLoadFailed))]
    public partial bool IsLoaded { get; private set; }

    /// <summary>마지막 새로 고침이 실패했다 — 화면의 값은 그 전에 읽은 것이다.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsLoading), nameof(IsLoadFailed), nameof(ConnectionStatus), nameof(ConnectionLevel))]
    public partial bool IsConnectionLost { get; private set; }

    public bool IsLoading => !IsLoaded && !IsConnectionLost;

    public bool IsLoadFailed => !IsLoaded && IsConnectionLost;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowGuestsPanel), nameof(ShowNodesPanel), nameof(ShowStoragePanel),
        nameof(ShowTasksPanel), nameof(ShowTaskDock), nameof(IsTaskChipVisible))]
    public partial int NavIndex { get; set; }

    public bool ShowGuestsPanel => NavIndex == 0;

    public bool ShowNodesPanel => NavIndex == 1;

    public bool ShowStoragePanel => NavIndex == 2;

    public bool ShowTasksPanel => NavIndex == TasksTab;

    /// <summary>상태 표시줄의 "게스트 5개 · 노드 2개".</summary>
    public string CountSummary =>
        L.T("MainWindow_61") + Guests.Count + L.T("MainWindow_62") + Nodes.Count + L.T("MainWindow_32");

    /// <summary>"만들기" 메뉴 — 등록된 클러스터 기능(마법사 등). 없으면 버튼을 잠근다.</summary>
    public IReadOnlyList<ClusterFeature> CreateEntries => CreateModule.Entries;

    public bool HasCreateEntries => CreateEntries.Count > 0;

    public bool HasDatacenter => FeatureRegistry.Datacenter is not null;

    public bool HasNodeManagement => FeatureRegistry.Node is not null;

    /// <summary>"만들기" 버튼 — 권한이 있을 때만 보인다(WPF Permissions.CanAllocate).</summary>
    public bool CanCreate => Session.Permissions.CanAllocate;

    public override void OnAppearing()
    {
        if (_disposed) return;

        _visible = true;
        ShowTaken();
        SelectLastViewed();
        if (AppLifecycle.IsForeground && !_haltedByCertificate) _timer.Start();
        _ = InitializeAsync();
    }

    /// <summary>이어받은 목록을 보인다 — 새로 읽기를 기다리지 않는다. 표가 붙은 뒤에 넣어야 고른 줄이 보인다.</summary>
    private void ShowTaken()
    {
        if (_taken is not { Overview: { } overview } state) return;

        _taken = null;
        if (Session.LastViewed is not null) _rememberedGuest = null; // 보던 게스트를 고른다
        IsLoaded = true;
        _refreshedAt = state.LoadedAtUtc.ToLocalTime();
        Apply(overview, state.Tasks);
        if (state.Error is { } error) MarkLost(error);
    }

    /// <summary>관리 창에서 다른 게스트·노드로 옮겨 갔으면 목록도 그것을 고른다.</summary>
    private void SelectLastViewed()
    {
        if (Session.LastViewed is not { } key) return;

        Session.LastViewed = null;
        if (Guests.FirstOrDefault(g => g.Id == key) is { } guest) SelectedGuest = guest;
        else if (Nodes.FirstOrDefault(n => FindItems.NodeKey(n.Node) == key) is { } node) SelectedNode = node;
    }

    private void SelectRemembered()
    {
        if (_rememberedGuest is not { } vmId) return;

        _rememberedGuest = null;
        SelectedGuest ??= VisibleGuests.FirstOrDefault(g => g.VmId == vmId);
    }

    public override void OnDisappearing(bool removed)
    {
        _visible = false;
        _timer.Stop();
        if (removed) Dispose();
    }

    /// <summary>앱이 배경으로 가면 주기 새로고침을 멈추고(배터리·데이터), 돌아오면 바로 한 번 새로 고친 뒤 다시 돈다.</summary>
    private void OnForegroundChanged(bool foreground)
    {
        if (_disposed || !_visible || _haltedByCertificate) return;

        if (!foreground)
        {
            _timer.Stop();
            return;
        }

        _timer.Start();
        _ = OnTimerTickAsync();
    }

    public void Dispose()
    {
        if (_disposed) return;

        Stop();
        Session.Dispose();
        GC.SuppressFinalize(this);
    }

    private void Stop()
    {
        _disposed = true;
        _timer.Stop();
        AppLifecycle.ForegroundChanged -= OnForegroundChanged;
        Session.RecentTasks.Changed -= ArrangeVisibleTasks;
        Session.Tasks.Changed -= OnTaskChanged;
        DetachGuest();
        DetachNode();
    }

    HomeState IServerHome.HandOff()
    {
        Stop();
        GuestListStore.Update(Session.Profile.Id, memory => memory with { Section = NavIndex }); // 휴대폰의 관리 탭에서 폈으면 아직 그 탭이다
        return new HomeState(Session)
        {
            Overview = IsLoaded ? new ClusterOverview([.. Guests], [.. Nodes], [.. Storages], []) : null,
            Tasks = [.. Tasks], LoadedAtUtc = _refreshedAt.ToUniversalTime(), Error = IsConnectionLost ? StatusMessage : null,
            Query = GuestQuery, Filter = GuestFilter, TaskFilter = TaskFilter
        };
    }

    /// <summary>자동 새로고침 간격 변경(설정 저장 시 즉시 적용).</summary>
    public void ApplyRefreshInterval(TimeSpan interval)
    {
        _timer.Interval = interval;
    }

    /// <summary>설정 파일을 한 번 읽는다 — 새로고침 간격·자동 새로고침·용량 단위와 이 화면의 배치.</summary>
    public Task<AppSettings> LoadSettingsAsync()
    {
        return _settingsTask ??= LoadSettingsCoreAsync();
    }

    /// <summary>[설정] — 앱 설정 화면. 저장하면 새로고침 간격 등을 다시 읽는다.</summary>
    [RelayCommand]
    private Task OpenAppSettingsAsync() => SettingsModule.OpenAppSettingsAsync(ReloadSettingsAsync);

    /// <summary>
    ///     앱 설정 화면에서 저장한 뒤 다시 읽는다 — 캐시를 버려야 이후 영역 크기 저장이 옛 값을 되돌리지 않는다.
    ///     새로고침 간격·자동 새로고침·템플릿 표시·용량 단위도 곧바로 적용된다.
    /// </summary>
    internal Task ReloadSettingsAsync()
    {
        _settingsTask = LoadSettingsCoreAsync();
        return _settingsTask;
    }

    private async Task<AppSettings> LoadSettingsCoreAsync()
    {
        _settings = (await _settingsStore.LoadAsync().ConfigureAwait(true)).Normalize();
        ByteFormatter.DisplayUnit = _settings.ByteUnit;
        ApplyRefreshInterval(_settings.RefreshInterval);
        AutoRefresh = _settings.AutoRefreshOnStart;
        _applyingSettings = true;
        try
        {
            ShowTemplates = _settings.ShowTemplates;
            IsDetailCollapsed = _settings.GuestDetailCollapsed;
            IsTaskDockOpen = _settings.TaskPanelOpen;
        }
        finally
        {
            _applyingSettings = false;
        }
        return _settings;
    }

    /// <summary>화면 배치 등 이 화면이 저장하는 값 — 다음 실행에도 같은 모습으로 열린다.</summary>
    public async Task UpdateSettingsAsync(Func<AppSettings, AppSettings> change)
    {
        _settings = change(_settings).Normalize();
        try
        {
            await _settingsStore.UpdateAsync(change).ConfigureAwait(true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // 저장 실패는 다음 실행 때 원래 모습으로 열릴 뿐 — 화면 동작에는 영향이 없다
            System.Diagnostics.Debug.WriteLine($"[설정] 저장 실패: {ex.Message}");
        }
    }

    private async Task InitializeAsync()
    {
        await LoadSettingsAsync().ConfigureAwait(true);
        await RefreshDataAsync().ConfigureAwait(true);
        await LoadGuestNoteAsync(); // 설정 화면에서 메모를 고쳤거나, 다른 노드로 옮기고 돌아왔을 수 있다 — 옮긴 곳은 목록을 읽어야 안다
    }

    /// <summary>클러스터 현황과 최근 작업을 다시 읽는다. 이미 읽는 중이면 끝난 뒤 한 번 더 — 읽던 것은 방금 바꾸기 전 값일 수 있다.</summary>
    public Task RefreshDataAsync()
    {
        if (_nextRefresh is not null) return _nextRefresh; // 아직 시작하지 않았다 — 이 요청 뒤에 읽는다
        if (_refresh.IsCompleted) return _refresh = RefreshCoreAsync();

        return _nextRefresh = RefreshAgainAsync();
    }

    private async Task RefreshAgainAsync()
    {
        await _refresh.ConfigureAwait(ConfigureAwaitOptions.ContinueOnCapturedContext | ConfigureAwaitOptions.SuppressThrowing);
        _nextRefresh = null;
        await (_refresh = RefreshCoreAsync());
    }

    private async Task RefreshCoreAsync()
    {
        if (_disposed || IsRemoved || _haltedByCertificate) return;

        try
        {
            var overviewTask = Session.ReadOverviewAsync();
            var tasksTask = Session.RecentTasks.ReadAsync();
            _ = SlowRead.WatchAsync(Task.WhenAll(overviewTask, tasksTask), slow => IsSlow = slow);
            var overview = await overviewTask.ConfigureAwait(true);
            var tasks = await tasksTask.ConfigureAwait(true);
            if (_disposed) return;

            MarkConnected();
            Apply(overview, tasks);

            // 보이는 탭의 부가 정보만 갱신 — 그래프는 GraphRefreshInterval 주기(선택·기간 변경 시엔 즉시)
            if (ShowGuestsPanel) _ = LoadGuestAddressesAsync(false); // 에이전트가 답하지 않으면 몇 초 걸린다 — 기다리지 않는다
            await Task.WhenAll(
                    ShowNodesPanel ? LoadNodeStatusAsync() : Task.CompletedTask,
                    ShowGuestsPanel ? LoadGuestGraphAsync(false) : Task.CompletedTask,
                    ShowNodesPanel ? LoadNodeGraphAsync(false) : Task.CompletedTask)
                .ConfigureAwait(true);
        }
        catch (CertificateTrustException ex)
        {
            // 연결 중 서버 인증서가 바뀜 — 중간자 가능성이 있으므로 조용히 재시도하지 않는다. 사용자가 새로고침을 누르면 다시 잇는다
            MarkLost(L.T("MainViewModel_M06", ex.Message));
            _haltedByCertificate = true;
            _timer.Stop();
        }
        catch (Exception ex) when (IsTransientError(ex))
        {
            if (!_disposed) MarkLost(L.T("MainViewModel_M07", ErrorText.Describe(ex)));
        }
    }

    /// <summary>새로 읽은 값을 목록에 넣는다 — 같은 항목은 객체를 그대로 두어 선택·스크롤이 유지된다.</summary>
    private void Apply(ClusterOverview overview, IReadOnlyList<PveTask>? tasks)
    {
        var selectedNodeName = SelectedNode?.Node;

        CollectionSync.Sync(Guests,
            overview.Guests.Where(r => r.Kind is ResourceKind.Qemu or ResourceKind.Lxc)
                .OrderBy(r => r.VmId).ToList(),
            g => g.Id, (current, fresh) => current.CopyFrom(fresh));
        GuestNames.Update(Guests);
        CollectionSync.Sync(Nodes,
            overview.Nodes.OrderBy(n => n.Node, StringComparer.OrdinalIgnoreCase).ToList(),
            n => n.Node, (current, fresh) => current.CopyFrom(fresh));
        CollectionSync.Sync(Storages,
            overview.Storages.OrderBy(s => s.Node, StringComparer.OrdinalIgnoreCase)
                .ThenBy(s => s.Storage, StringComparer.OrdinalIgnoreCase)
                .ThenBy(s => s.Id, StringComparer.Ordinal).ToList(),
            s => s.Id, (current, fresh) => current.CopyFrom(fresh));
        Session.RecentTasks.Apply(tasks); // 대상 이름(GuestNames)을 맞춘 다음에

        OnPropertyChanged(nameof(CountSummary));
        OnPropertyChanged(nameof(HasNoStorages));
        if (SelectedGuest is { } guest && !Guests.Contains(guest)) SelectedGuest = null; // 지워진 게스트
        ArrangeVisibleGuests();
        SelectRemembered();
        UpdatePowerActivity();
        BulkPowerCommand.NotifyCanExecuteChanged(); // 고른 게스트가 밖에서 꺼지거나 켜졌을 수 있다
        UpdateOverview();

        if (selectedNodeName is not null && SelectedNode?.Node != selectedNodeName)
            SelectedNode = Nodes.FirstOrDefault(n => n.Node == selectedNodeName);

        // 첫 로드에는 선택이 비어 있어 노드 정보·그래프가 빈 화면이 된다 — 기본 노드를 골라 준다
        SelectedNode ??= PickDefaultNode();
    }

    private void MarkConnected()
    {
        _refreshedAt = DateTime.Now;
        IsLoaded = true;
        if (!IsConnectionLost) return;

        IsConnectionLost = false;
        StatusMessage = L.T("MainViewModel_M04");
    }

    private void MarkLost(string reason)
    {
        IsConnectionLost = true;
        StatusMessage = reason;
    }

    /// <summary>화면 주기 틱 — 업타임·작업 시간 갱신, 자동 새로고침.</summary>
    private async Task OnTimerTickAsync()
    {
        if (_disposed || IsRemoved) return;

        // 업타임은 서버 값이 수 초 주기라 그대로 두면 멈춘 것처럼 보인다 — 매 틱 경과 시간을 다시 계산.
        // 연결이 끊긴 동안은 켜져 있는지 모르므로 멈춘다
        if (!IsConnectionLost)
        {
            foreach (var guest in Guests) guest.TickUptime();
            foreach (var node in Nodes) node.TickUptime();
        }

        Session.RecentTasks.Tick();

        if (AutoRefresh && _refresh.IsCompleted) await RefreshDataAsync().ConfigureAwait(true);
    }

    /// <summary>기본 선택 노드 — 접속한 서버와 같은 이름의 노드를 우선하고, 없으면 온라인 노드, 그다음 첫 노드.</summary>
    private PveNode? PickDefaultNode()
    {
        if (Nodes.Count == 0) return null;

        var host = Session.Profile.Host;
        var shortHost = host.Split('.')[0]; // pve1.example.com → pve1

        return Nodes.FirstOrDefault(n => string.Equals(n.Node, host, StringComparison.OrdinalIgnoreCase))
               ?? Nodes.FirstOrDefault(n => string.Equals(n.Node, shortHost, StringComparison.OrdinalIgnoreCase))
               ?? Nodes.FirstOrDefault(n => n.IsOnline)
               ?? Nodes[0];
    }

    /// <summary>새로고침·조회 경로에서 삼키고 다음 주기에 재시도할 오류(연결 끊김·타임아웃·연결 해제 중 Dispose·알 수 없는 값 등).</summary>
    private static bool IsTransientError(Exception ex)
    {
        return ex is ProxmoxApiException or CertificateTrustException or HttpRequestException or IOException
            or OperationCanceledException or ObjectDisposedException or JsonException;
    }

    /// <summary>"서버 전환" — 서버 목록으로 돌아간다(세션은 화면이 떠날 때 정리된다). 도는 작업이 있으면 먼저 묻는다.</summary>
    [RelayCommand]
    private async Task LeaveServerAsync()
    {
        var running = Session.Tasks.RunningCount + _powerPending.Count; // 답을 기다리는 전원 요청은 아직 작업이 아니다
        if (running > 0 && !await AppServices.Dialogs.ConfirmAsync(L.T("MainWindow_01"),
                L.T("Main2_LeaveRunning", running), L.T("MainWindow_01")))
            return;

        if (await Console.ConsoleWindows.ConfirmCloseAsync(Session.Api)) await AppServices.Navigator.PopToRootAsync();
    }

    [RelayCommand]
    private Task RefreshAsync()
    {
        if (_haltedByCertificate)
        {
            _haltedByCertificate = false;
            _timer.Start();
        }

        return RefreshDataAsync();
    }

    /// <summary>도구 모음 "데이터센터" — 등록된 데이터센터 화면을 연다(없으면 버튼이 잠겨 있다).</summary>
    [RelayCommand]
    private Task OpenDatacenterAsync()
    {
        return FeatureRegistry.Datacenter is { } create
            ? AppServices.Navigator.PushViewAsync(L.T("DcWindow_Title"), create(Session))
            : Task.CompletedTask;
    }

    bool IServerHome.CanRun(ClusterFeature feature)
    {
        return CreateModule.CanRun(Session, feature);
    }

    Task IServerHome.RunAsync(ClusterFeature feature)
    {
        return feature.Id == SettingsModule.AppSettingsFeatureId ? OpenAppSettingsAsync() : RunCreateAsync(feature);
    }

    [RelayCommand]
    private static Task FindAsync()
    {
        return Shared.QuickFind.ShowAsync();
    }

    public string FindHint { get; } = L.T("Shell_FindHint", Shared.AppKeys.QuickFind);

    /// <summary>"만들기" 메뉴 항목 — 고른 노드나 고른 게스트의 노드로 연다. 닫으면 목록을 다시 읽는다.</summary>
    public async Task RunCreateAsync(ClusterFeature feature)
    {
        await TryAsync(() => feature.Run(Session, ShowNodesPanel ? SelectedNode?.Node : ShowGuestsPanel ? SelectedGuest?.Node : null));
        await RefreshDataAsync();
    }

    /// <summary>선택한 게스트의 상태(전원·템플릿·이름)가 바뀌면 버튼 표시를 다시 계산하도록 구독한다.</summary>
    private void AttachGuest(PveResource? guest)
    {
        DetachGuest();
        if (guest is null) return;

        _watchedGuest = guest;
        guest.PropertyChanged += OnWatchedGuestChanged;
    }

    private void DetachGuest()
    {
        if (_watchedGuest is null) return;

        _watchedGuest.PropertyChanged -= OnWatchedGuestChanged;
        _watchedGuest = null;
    }

    private void AttachNode(PveNode? node)
    {
        DetachNode();
        if (node is null) return;

        _watchedNode = node;
        node.PropertyChanged += OnWatchedNodePropertyChanged;
    }

    private void DetachNode()
    {
        if (_watchedNode is null) return;

        _watchedNode.PropertyChanged -= OnWatchedNodePropertyChanged;
        _watchedNode = null;
    }

    partial void OnNavIndexChanged(int value)
    {
        GuestListStore.Remember(Session.Profile.Id, memory => memory with { Section = value });
        if (ShowGuestsPanel)
        {
            _ = LoadGuestGraphAsync();
        }
        else if (ShowNodesPanel)
        {
            SelectedNode ??= PickDefaultNode();
            _ = LoadNodeStatusAsync();
            _ = LoadNodeGraphAsync();
        }
    }
}

/// <summary>그래프 기간 선택지(WPF 의 시간 범위 목록).</summary>
public sealed record TimeframeOption(string Key, string Label);

/// <summary>사용량 막대 하나 — 사용률(모르면 null, 막대 없이 글자만)과 글자.</summary>
public sealed record UsageBar(double? Percent, string Text)
{
    public static UsageBar Empty { get; } = new(null, "-");

    /// <summary>
    ///     "1.2 GiB / 4 GiB". 사용량을 모르면 크기만 보인다 — 0 으로 그리면 비어 있는 것처럼 보인다. 꺼진 노드의 게스트는 크기도 모른다.
    /// </summary>
    public static UsageBar Of(long used, long total, bool known = true)
    {
        if (total <= 0) return Empty;

        return known
            ? new UsageBar(Format.Ratio(used, total), $"{ByteFormatter.Format(used)} / {ByteFormatter.Format(total)}")
            : new UsageBar(null, ByteFormatter.Format(total));
    }

    /// <summary>디스크 사용량은 실행 중인 CT 만 안다(VM 은 서버가 0 으로 준다).</summary>
    public static bool KnowsDisk(ResourceKind kind, bool running)
    {
        return kind == ResourceKind.Lxc && running;
    }

    /// <summary>VM 의 크기는 디스크 전체가 아니라 부트 디스크 하나의 것이다.</summary>
    public static string DiskLabel(ResourceKind kind)
    {
        return L.T(kind == ResourceKind.Qemu ? "Shell_BootDisk" : "Common_Disk");
    }
}
