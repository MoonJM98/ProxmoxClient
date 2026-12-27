using System.Collections.ObjectModel;
using System.ComponentModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ProxmoxClient.Core.Models;
using ProxmoxClient.UI.Localization;
using ProxmoxClient.UI.Services;
using ProxmoxClient.UI.Views;
using ProxmoxClient.UI.Views.Guest;
using ProxmoxClient.UI.Views.Guest.Tabs;
using ProxmoxClient.UI.Views.Main;
using ProxmoxClient.UI.Views.Shared;

namespace ProxmoxClient.UI.ViewModels;

/// <summary>게스트(VM·CT) 상세 — 상태·IP·사용량, 전원, 콘솔, 스냅숏, 관리, 설정.</summary>
public sealed partial class GuestDetailViewModel : ViewModelBase
{
    private const int ShownAddresses = 2;
    private const int ShownSnapshots = 3;
    private const int ShownNoteLines = 6;
    private const int BootSeconds = 300;
    private const int AddressRefreshMs = 30_000;
    private const int LongResult = 60;
    private const string AgentMenu = "GuestLife_AgentMenu";

    private readonly CancellationTokenSource _lifetime = new();
    private readonly PeriodicRefresher _refresher;
    private readonly HashSet<Func<Task>> _unread = []; // 읽지 못한 것 — 서버가 다시 답하면 다시 읽는다
    private Task? _addressLoad;
    private long _addressesAt;
    private DateTime _loadedAt; // 보이는 값을 읽은 때 — 처음에는 목록에서 넘어온 값이다
    private PveTask? _lastTask;
    private string _note = string.Empty;

    public GuestDetailViewModel(ServerSession session, PveResource guest)
    {
        Session = session;
        Guest = guest;
        _lastTask = guest.RunningTask;
        _loadedAt = session.OverviewAtUtc;
        _refresher = new PeriodicRefresher(session.Settings.RefreshInterval, RefreshStatusAsync);
        guest.PropertyChanged += OnGuestChanged;
    }

    public ServerSession Session { get; }

    /// <summary>클러스터 목록과 같은 객체 — 여기서 고친 값이 목록에도 바로 보인다.</summary>
    public PveResource Guest { get; }

    public override string Title => GuestTasks.Title(Guest);

    public string KindText => Guest.Kind == ResourceKind.Qemu ? L.T("Guest_KindVm") : L.T("Guest_KindCt");

    public UsageBar DiskBar => UsageBar.Of(Guest.DiskBytes, Guest.MaxDiskBytes, UsageBar.KnowsDisk(Guest.Kind, Guest.IsRunning));

    public string DiskLabel => UsageBar.DiskLabel(Guest.Kind);

    /// <summary>전원 단추 — 지금 상태에서 자주 쓰는 것(많아야 셋)과, 더 있으면 '더 보기'.</summary>
    public IReadOnlyList<MenuEntry> PowerEntries
    {
        get
        {
            var entries = GuestTasks.Common(Session, Guest).Select(action => new MenuEntry(GuestPower.Label(Guest, action),
                GuestPower.IconKey(action), RunPowerCommand, action, GuestPower.IsForced(action),
                action is GuestPowerAction.Start or GuestPowerAction.Resume)).ToList();
            if (GuestTasks.Rare(Session, Guest).Count > 0)
                entries.Add(new MenuEntry(L.T("Common_More"), "IconMore", ShowMorePowerCommand));
            return entries;
        }
    }

    public bool HasPowerEntries => CanChange && PowerEntries.Count > 0;

    /// <summary>이 게스트에 진행 중인 작업이 있다 — 전원 단추 자리에 진행 상황을 보인다.</summary>
    public bool IsTaskRunning => Guest.RunningTask is not null;

    public bool CanForceStop => GuestTasks.CanForceStop(Guest.RunningTask) && Session.Permissions.CanPowerMgmt;

    public bool CanOpenTaskLog => Guest.RunningTask is { Upid.Length: > 0 };

    public bool CanOpenConsole => !IsGone && GuestTasks.CanOpenConsole(Session, Guest);

    /// <summary>다른 곳에서 지웠다 — 마지막 값은 두고, 이 게스트에 하는 일은 감춘다.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanChange), nameof(HasPowerEntries), nameof(CanOpenConsole), nameof(CanCloneTemplate), nameof(CanTakeSnapshot),
        nameof(ActionEntries))]
    public partial bool IsGone { get; private set; }

    /// <summary>지워지지 않았고 진행 중인 작업도 없다.</summary>
    public bool CanChange => !IsGone && !IsTaskRunning;

    /// <summary>목록에서 시작했거나 이 화면을 나갔다 와도, 진행 중인 작업과 상태가 같은 객체에 붙어 있어 이어서 보인다.</summary>
    private void OnGuestChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(PveResource.IsFavorite):
                OnPropertyChanged(nameof(FavoriteText));
                return;
            case nameof(PveResource.IsTemplate):
                _managementEntries = null; // 템플릿에는 스냅숏·모니터·파일이 없다
                OnPropertyChanged(nameof(ManagementEntries));
                OnPropertyChanged(nameof(ActionEntries));
                OnPropertyChanged(nameof(CanCloneTemplate));
                break;
            case nameof(PveResource.RunningTask):
                OnPropertyChanged(nameof(IsTaskRunning));
                OnPropertyChanged(nameof(CanChange));
                OnPropertyChanged(nameof(CanForceStop));
                OnPropertyChanged(nameof(CanOpenTaskLog));
                OnPropertyChanged(nameof(CanTakeSnapshot));
                OnTaskEnded(_lastTask);
                _lastTask = Guest.RunningTask;
                break;
            case nameof(PveResource.DiskBytes) or nameof(PveResource.MaxDiskBytes):
                OnPropertyChanged(nameof(DiskBar));
                return;
            case nameof(PveResource.Status):
                OnPropertyChanged(nameof(DiskBar));
                break;
            case nameof(PveResource.IsHibernated): // [시작] 의 이름이 바뀐다
                break;
            default:
                return;
        }

        OnPropertyChanged(nameof(PowerEntries));
        OnPropertyChanged(nameof(HasPowerEntries));
        OnPropertyChanged(nameof(CanOpenConsole));
    }

    private void OnTaskEnded(PveTask? ended)
    {
        if (ended is null || Guest.RunningTask is not null) return;

        // 지운 게스트의 화면은 더 보일 것이 없다
        if (ended is { Type: "qmdestroy" or "vzdestroy", Succeeded: true } && AppServices.Navigator.CurrentPage?.DataContext == this)
            _ = AppServices.Navigator.PopAsync();
        else
            _ = Reload(); // 주소·스냅숏·설정이 바뀌었을 수 있다
    }

    [RelayCommand(AllowConcurrentExecutions = true)] // 종료를 기다리는 동안에도 강제 정지를 누를 수 있게
    private Task RunPower(GuestPowerAction action)
    {
        return GuestTasks.RunPowerAsync(Session, Guest, action);
    }

    [RelayCommand]
    private Task ShowMorePower()
    {
        return PhoneSheet.ChooseAsync(L.T("Guest_Power"), [.. GuestTasks.Rare(Session, Guest).Select(action =>
            PhoneSheet.Action(GuestPowerRules.Label(action), GuestPower.IconKey(action),
                () => GuestTasks.RunPowerAsync(Session, Guest, action), danger: GuestPower.IsForced(action)))]);
    }

    [RelayCommand]
    private Task OpenTaskLog()
    {
        return Guest.RunningTask is { } task
            ? AppServices.Navigator.PushAsync(new TaskLogViewModel(Session.Api, task))
            : Task.CompletedTask;
    }

    [RelayCommand]
    private Task OpenConsole()
    {
        return ConsoleLauncher.OpenGuestAsync(Session, Guest);
    }

    public string FavoriteText => GuestTasks.FavoriteText(Guest);

    [RelayCommand]
    private void ToggleFavorite()
    {
        GuestTasks.ToggleFavorite(Session, Guest);
    }

    /// <summary>IP 주소 — 처음에는 몇 개만 보이고 나머지는 눌러서 편다.</summary>
    public ObservableCollection<string> Addresses { get; } = [];

    private IReadOnlyList<string> _allAddresses = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasMoreAddresses))]
    public partial string? MoreAddressesText { get; private set; }

    public bool HasMoreAddresses => MoreAddressesText is not null;

    /// <summary>주소를 읽는 중이거나 없는 까닭(멈춘 게스트는 당연하므로 비운다).</summary>
    [ObservableProperty] public partial string AddressHint { get; private set; } = string.Empty;

    /// <summary>에이전트가 꺼져 있어 주소를 모른다 — 그 자리에서 켤 수 있다.</summary>
    [ObservableProperty] public partial bool CanTurnAgentOn { get; private set; }

    /// <summary>네트워크 카드를 안다 — 카드마다 이름·MAC·주소를 볼 수 있다.</summary>
    [ObservableProperty] public partial bool HasNetworkCards { get; private set; }

    /// <summary>마지막 백업 — 읽기 전에도 자리를 잡아 둬 아래 전원 단추가 밀리지 않게 한다.</summary>
    [ObservableProperty] public partial string LastBackup { get; private set; } = "…";

    [ObservableProperty] public partial bool IsBackupStale { get; private set; }

    /// <summary>백업을 볼 수 없는 까닭(모자란 권한). 볼 수 있으면 null.</summary>
    public string? NoBackupReason => Session.Permissions.LackingBackups() is { } lacking ? L.T("Rs_NeedsPrivilege", lacking) : null;

    /// <summary>메모 — 길면 앞부분만 보이고 눌러서 편다.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasNote))]
    public partial string Note { get; private set; } = string.Empty;

    /// <summary>메모가 있거나, 있는지 읽지 못했다.</summary>
    public bool HasNote => Note.Length > 0 || HasConfigError;

    [ObservableProperty] public partial bool HasMoreNote { get; private set; }

    public bool CanEditNote => Session.Permissions.CanEditOptions;

    /// <summary>최근 스냅숏 몇 개 — 나머지는 '모두 보기'.</summary>
    public ObservableCollection<PveSnapshot> Snapshots { get; } = [];

    [ObservableProperty] public partial bool HasNoSnapshots { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasMoreSnapshots))]
    public partial string? MoreSnapshotsText { get; private set; }

    public bool HasMoreSnapshots => MoreSnapshotsText is not null;

    /// <summary>스냅숏을 찍을 수 없는 까닭. 찍을 수 있거나 아직 모르면 null.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanTakeSnapshot))]
    public partial string? NoSnapshotReason { get; private set; }

    public bool CanTakeSnapshot => NoSnapshotReason is null && CanChange;

    private bool CanRollbackSnapshot => Session.Permissions.HasAny("VM.Snapshot", "VM.Snapshot.Rollback");

    private bool CanDeleteSnapshot => Session.Permissions.CanSnapshot;

    /// <summary>스냅숏 목록을 못 읽음(권한 없음 등) — "스냅숏 없음" 대신 보인다.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSnapshotsError))]
    public partial string? SnapshotsError { get; private set; }

    public bool HasSnapshotsError => SnapshotsError is not null;

    /// <summary>설정(메모도 여기에 있다)을 못 읽음 — 빈 목록 대신 보인다.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasConfigError), nameof(HasNote))]
    public partial string? ConfigError { get; private set; }

    public bool HasConfigError => ConfigError is not null;

    /// <summary>메모·스냅숏·설정을 처음 읽는 중.</summary>
    [ObservableProperty] public partial bool IsLoading { get; private set; } = true;

    /// <summary>메모부터 아래를 보인다 — 읽기 전에 보이면 누르려는 사이 자리가 밀려 다른 줄이 눌린다.</summary>
    [ObservableProperty] public partial bool ShowsRest { get; private set; }

    private const int RestWaitMs = 2000;
    private const int AddressWaitMs = 400; // 에이전트가 없는 게스트는 몇 초 뒤에야 답한다

    /// <summary>상태 새로 고침 오류(노드 상세와 같은 배너). 성공하면 비워진다.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasError))]
    public partial string? ErrorMessage { get; private set; }

    public bool HasError => ErrorMessage is not null;

    public ObservableCollection<ConfigEntry> Config { get; } = [];

    /// <summary>등록된 게스트 기능 가운데 여는 화면(하드웨어·옵션·백업·방화벽 등) — "관리" 목록.</summary>
    public IReadOnlyList<MenuEntry> ManagementEntries => _managementEntries ??= FeatureRegistry.GuestFeatures
        .Where(f => f != CloneFeature && f.IsAvailable(Session, Guest))
        .OrderBy(f => f.Order)
        .Select(f => new MenuEntry(L.T(f.LabelKey), f.IconKey, OpenFeatureCommand, f))
        .ToList();

    private IReadOnlyList<MenuEntry>? _managementEntries;

    public GuestFeature CloneFeature { get; } = FeatureRegistry.GuestFeatures.First(f => f.Id == "clone");

    public bool CanCloneTemplate => !IsGone && Guest.IsTemplate && CloneFeature.IsAvailable(Session, Guest);

    /// <summary>게스트에 하는 일 — 지금 백업·복제·이전·에이전트·디스크 정리·템플릿 변환·삭제(권한에 맞는 것만).</summary>
    public IReadOnlyList<MenuEntry> ActionEntries => IsGone ? [] : BuildActionEntries();

    private List<MenuEntry> BuildActionEntries()
    {
        var actions = GuestLifecycleActions.Create(Session.Api, Guest, Session.Permissions)
            .Where(action => action.Requires is not { IsAvailable: false }).ToList();
        var agent = actions.Where(action => action.MenuKey == AgentMenu).ToList();
        var entries = new List<MenuEntry>();
        if (Session.Permissions.CanBackup) entries.Add(new MenuEntry(L.T("Shell_BackupNow"), "IconSave", BackUpNowCommand));
        if (!Guest.IsTemplate && CloneFeature.IsAvailable(Session, Guest)) // 템플릿은 위에 단추가 있다
            entries.Add(new MenuEntry(L.T(CloneFeature.LabelKey), CloneFeature.IconKey, OpenFeatureCommand, CloneFeature));
        foreach (var action in actions)
            if (agent.Count < 2 || !agent.Contains(action))
                entries.Add(new MenuEntry(L.T(action.LabelKey), action.IconKey, RunActionCommand, action, action.IsDanger));
            else if (action == agent[0]) // 에이전트 작업은 여럿이라 한 줄로 두고 시트에서 고른다
                entries.Add(new MenuEntry(L.T(AgentMenu), action.MenuIconKey!, ShowAgentMenuCommand, agent));
        return entries;
    }

    [RelayCommand]
    private Task OpenFeature(GuestFeature feature)
    {
        return AppServices.Navigator.PushViewAsync($"{L.T(feature.LabelKey)} · {Guest.VmId} {Guest.Name}", feature.Create(Session, Guest));
    }

    [RelayCommand]
    private Task OpenSnapshots()
    {
        return OpenFeature(FeatureRegistry.GuestFeatures.First(f => f.Id == "snapshots"));
    }

    [RelayCommand]
    private Task ShowAgentMenu(IReadOnlyList<TableAction> actions)
    {
        return PhoneSheet.ChooseAsync(L.T(AgentMenu), [.. actions.Select(action =>
            PhoneSheet.Action(L.T(action.LabelKey), action.IconKey, () => RunAction(action)))]);
    }

    [RelayCommand]
    private async Task RunAction(TableAction action)
    {
        try
        {
            var started = false;
            TaskTracker.Following = _ => started = true;
            var result = await ActionRunner.RunAsync(action, null, AppServices.Navigator.CurrentPage) ?? string.Empty;
            if (result.Length == 0) return;

            // 작업 없이 바로 바뀌는 것(CT 템플릿 변환) — 작업이면 끝난 뒤 OnTaskEnded 가 다시 읽는다
            if (!started) _ = _refresher.RefreshNowAsync();
            // 게스트 안의 IP·OS 처럼 긴 결과는 잠깐 뜨는 알림으로는 다 읽지 못한다
            if (result.Length > LongResult) await AppServices.Dialogs.AlertAsync(L.T(action.LabelKey), result);
            else AppServices.Dialogs.Toast(result);
        }
        catch (Exception ex) when (IsReported(ex))
        {
        }
        catch (Exception ex)
        {
            await AppServices.Dialogs.AlertAsync(L.T(action.LabelKey), ErrorText.Describe(ex));
        }
    }

    public override void OnAppearing()
    {
        Session.LastViewed = Guest.Id;
        if (Session.Settings.AutoRefreshOnStart) _refresher.Start();
        // 돌아왔을 때는 상태를 먼저 읽는다 — 그사이 지워진 게스트면 마지막으로 읽은 것을 남긴다
        if (!IsLoading)
        {
            _ = Reload();
            return;
        }

        _ = _refresher.RefreshNowAsync();
        _ = ShowRestAsync(LoadDetailsAsync());
    }

    private async Task ShowRestAsync(Task details)
    {
        await Task.WhenAny(details, Task.Delay(RestWaitMs)); // 답이 늦으면 더 기다리지 않는다
        if (_addressLoad is { } addresses) await Task.WhenAny(addresses, Task.Delay(AddressWaitMs)); // 주소가 많으면 한 줄이 는다
        ShowsRest = true;
    }

    public override void OnDisappearing(bool removed)
    {
        _refresher.Stop();
        if (!removed) return;

        Guest.PropertyChanged -= OnGuestChanged;
        _refresher.Dispose();
        _lifetime.Cancel();
    }

    private CancellationToken Lifetime => _lifetime.Token;

    private async Task RefreshStatusAsync()
    {
        try
        {
            var latest = (await Session.Api.GetClusterResourcesAsync(Lifetime)).FirstOrDefault(r => r.Id == Guest.Id);
            IsGone = latest is null;
            try
            {
                // 실시간 상태는 지금 있는 노드에 묻는다 — 다른 노드로 옮겨졌으면 옛 노드는 오류로 답한다
                if (latest is not null && await Session.Api.GetGuestCurrentStatusAsync(latest.Node, Guest.Kind, Guest.VmId, Lifetime)
                    is { Length: > 0 } current) Guest.HoldStatus(current);
            }
            finally
            {
                if (latest is not null) // 노드가 꺼져 상태를 못 읽어도 목록의 값은 보인다
                {
                    Guest.CopyFrom(latest);
                    _loadedAt = DateTime.UtcNow;
                }
            }

            // 이 앱이 시작하지 않은 작업(예약 백업 등)은 끝나도 알려 주는 곳이 없다
            if (Guest.RunningTask is { Upid.Length: > 0 } task && Session.Tasks.RunningFor(Guest.VmId) is null &&
                !(await Session.Api.GetTaskStatusAsync(task.Upid, Lifetime)).IsRunning)
                Guest.RunningTask = null;

            ErrorMessage = null;
            if (IsGone) return; // 없는 게스트에는 더 묻지 않는다

            foreach (var load in _unread.ToList())
            {
                _unread.Remove(load);
                _ = load();
            }

            // 켜진 뒤에도 게스트 에이전트가 뜨기까지 시간이 걸린다 — 부팅 중에는 주소를 계속 다시 묻는다
            if (!Guest.IsRunning || (_allAddresses.Count == 0 && Guest.UptimeDisplaySeconds < BootSeconds)
                || Environment.TickCount64 - _addressesAt >= AddressRefreshMs) LoadAddresses();
        }
        catch (Exception) when (Lifetime.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            // 상세 화면은 마지막 값을 유지하고 배너로 알린다 — 다음 주기에 다시 시도
            ErrorMessage = $"{ErrorText.Describe(ex)}\n{L.T("Phone_LoadedAt", Format.LocalTime(_loadedAt))}";
        }
    }

    /// <summary>다른 노드로 옮겨졌을 수 있어, 노드를 먼저 맞추고 나머지를 읽는다.</summary>
    [RelayCommand]
    private async Task Reload()
    {
        await _refresher.RefreshNowAsync();
        await LoadDetailsAsync();
    }

    private async Task LoadDetailsAsync()
    {
        if (IsGone) return;

        LoadAddresses();
        _ = LoadBackupAsync(); // 저장소를 모두 훑는다 — 나머지를 기다리게 하지 않는다
        await Task.WhenAll(LoadSnapshotsAsync(), LoadConfigAsync());
        IsLoading = false;
    }

    private async Task LoadBackupAsync()
    {
        try
        {
            var backups = await BackupList.FindAsync(Session.Api, Guest, Session.Permissions);
            (LastBackup, IsBackupStale) = (backups.ShortText, backups.IsStale);
        }
        catch (Exception ex)
        {
            PresentationLog.Warn($"[상세] {Guest.VmId} 백업 조회 실패: {ex.Message}");
            LastBackup = L.T("Common_Unknown");
            _unread.Add(LoadBackupAsync);
        }
    }

    /// <summary>에이전트가 답하지 않으면 몇 초 걸린다 — 앞선 것이 도는 중이면 겹쳐 부르지 않는다.</summary>
    private void LoadAddresses()
    {
        if (_addressLoad is not (null or { IsCompleted: true })) return;

        _addressesAt = Environment.TickCount64;
        _addressLoad = LoadAddressesAsync();
    }

    private async Task LoadAddressesAsync()
    {
        if (!Guest.IsRunning)
        {
            // 멈춘 게스트에 지난 IP 가 남아 있으면 지금도 그 주소인 것처럼 보인다
            ShowAddresses([], string.Empty);
            CanTurnAgentOn = HasNetworkCards = false;
            return;
        }

        if (_allAddresses.Count == 0 && AddressHint.Length == 0) AddressHint = L.T("Phone_AddressesLoading");
        try
        {
            var network = await Session.Api.GetGuestNetworkAsync(Guest.Node, Guest.Kind, Guest.VmId, Lifetime);
            ShowAddresses(network.Addresses, network.Addresses.Count > 0 ? string.Empty : GuestNetworkView.Hint(network));
            CanTurnAgentOn = network.Reason == NoAddressReason.AgentOff && Session.Permissions.CanEditOptions;
            HasNetworkCards = network.Interfaces.Count > 0;
        }
        catch (Exception ex) when (!Lifetime.IsCancellationRequested)
        {
            // 다시 읽다가 한 번 실패한 것이면 아는 주소를 둔다
            if (_allAddresses.Count == 0) AddressHint = L.T("Guest_LoadFailed", ErrorText.Describe(ex));
        }
        catch
        {
        }
    }

    private void ShowAddresses(IReadOnlyList<string> addresses, string hint)
    {
        AddressHint = hint;
        if (_allAddresses.SequenceEqual(addresses)) return;

        _allAddresses = addresses;
        Addresses.Clear();
        foreach (var address in addresses.Take(ShownAddresses)) Addresses.Add(address);
        MoreAddressesText = addresses.Count > ShownAddresses
            ? L.T("Phone_MoreCount", addresses.Count - ShownAddresses)
            : null;
    }

    public bool CanEditTags => Session.Permissions.CanEditOptions;

    [RelayCommand]
    private async Task EditTagsAsync()
    {
        try
        {
            if (await GuestNavigator.EditTagsAsync(Session, Guest) is not { } result) return;

            AppServices.Dialogs.Toast(result);
            await _refresher.RefreshNowAsync();
        }
        catch (Exception ex)
        {
            await Ask.ErrorAsync(ErrorText.Describe(ex));
        }
    }

    [RelayCommand]
    private void ShowAllAddresses()
    {
        foreach (var address in _allAddresses.Skip(Addresses.Count)) Addresses.Add(address);
        MoreAddressesText = null;
    }

    [RelayCommand]
    private void ShowNetwork()
    {
        GuestNetworkView.Show(Session.Api, Guest, AppServices.Navigator.CurrentPage);
    }

    [RelayCommand]
    private async Task TurnAgentOn()
    {
        await EditOptionAsync("Gs_TurnAgentOn", "agent");
        LoadAddresses();
    }

    private Task EditOptionAsync(string labelKey, string key)
    {
        return RunAction(new TableAction
        {
            LabelKey = labelKey, IconKey = "IconPencil", Run = (_, _) => GuestNavigator.EditOptionAsync(Session, Guest, key)
        });
    }

    private void ShowNote(string note)
    {
        if (note == _note) return; // 펼쳐 둔 것은 그대로 둔다

        _note = note;
        Note = Markdown.Preview(note, ShownNoteLines);
        HasMoreNote = Note != note;
    }

    [RelayCommand]
    private void ShowWholeNote()
    {
        Note = _note;
        HasMoreNote = false;
    }

    [RelayCommand]
    private async Task EditNote()
    {
        await EditOptionAsync("Guest2_NotesEdit", "description");
        await LoadConfigAsync();
    }

    private async Task LoadSnapshotsAsync()
    {
        if (Guest.IsTemplate) return; // 템플릿은 스냅숏을 만들 수 없다

        NoSnapshotReason = await SnapshotForm.WhyNotAsync(Session, Guest);
        try
        {
            // "current" 는 현재 상태를 나타내는 가상 항목 — 되돌리거나 지울 수 없다
            var snapshots = (await Session.Api.GetSnapshotsAsync(Guest.Node, Guest.Kind, Guest.VmId, Lifetime))
                .Where(s => s.Name != "current").OrderByDescending(s => s.SnapTimeUtc ?? DateTime.MinValue).ToList();
            Snapshots.Clear();
            foreach (var snapshot in snapshots.Take(ShownSnapshots)) Snapshots.Add(snapshot);
            MoreSnapshotsText = snapshots.Count > ShownSnapshots ? L.T("Phone_ShowAll", snapshots.Count) : null;
            SnapshotsError = null;
            HasNoSnapshots = Snapshots.Count == 0 && NoSnapshotReason is null;
        }
        catch (Exception) when (Lifetime.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            // 권한이 없어 못 읽은 것을 "스냅숏 없음" 으로 보이면 안 된다
            SnapshotsError = L.T("Guest_LoadFailed", ErrorText.Describe(ex));
            _unread.Add(LoadSnapshotsAsync);
            HasNoSnapshots = false;
        }
    }

    private async Task LoadConfigAsync()
    {
        try
        {
            var config = await Session.Api.GetGuestConfigAsync(Guest.Node, Guest.Kind, Guest.VmId, Lifetime);
            ShowNote(config.GetValueOrDefault("description", string.Empty).Trim());
            Config.Clear();
            var meta = GuestMeta.Of(config);
            if (meta.Created.Length > 0) Config.Add(new ConfigEntry(L.T("Gs_Created"), meta.Created));
            if (meta.Uid.Length > 0) Config.Add(new ConfigEntry(L.T("Gs_Uid"), meta.Uid));
            foreach (var (key, value) in config
                         .Where(pair => pair.Key is not ("digest" or "description" or "meta"))
                         .OrderBy(pair => ConfigOrder(pair.Key))
                         .ThenBy(pair => pair.Key, StringComparer.Ordinal))
                Config.Add(new ConfigEntry(key, key == "sshkeys" ? Uri.UnescapeDataString(value) : value)); // PVE 는 sshkeys 만 URL 인코딩해 준다
            ConfigError = null;
        }
        catch (Exception) when (Lifetime.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            ShowNote(string.Empty); // 옛 글을 지금 것처럼 두지 않는다
            ConfigError = L.T("Guest_LoadFailed", ErrorText.Describe(ex));
            _unread.Add(LoadConfigAsync);
        }
    }

    /// <summary>자주 보는 항목을 위로.</summary>
    private static int ConfigOrder(string key)
    {
        return key switch
        {
            "name" or "hostname" => 0,
            "cores" or "sockets" or "cpu" or "memory" or "swap" or "balloon" => 2,
            "ostype" or "arch" => 3,
            _ when key.StartsWith("net", StringComparison.Ordinal) => 4,
            _ when key.StartsWith("rootfs", StringComparison.Ordinal) ||
                   key.StartsWith("scsi", StringComparison.Ordinal) ||
                   key.StartsWith("virtio", StringComparison.Ordinal) ||
                   key.StartsWith("sata", StringComparison.Ordinal) ||
                   key.StartsWith("ide", StringComparison.Ordinal) ||
                   key.StartsWith("mp", StringComparison.Ordinal) ||
                   key.StartsWith("efidisk", StringComparison.Ordinal) => 5,
            _ => 6
        };
    }

    // 서버 상태를 바꾸는 작업은 모두 먼저 묻는다(찍기·되돌리기·백업은 그 창에서). 끝나면 OnTaskEnded 가 다시 읽는다.

    [RelayCommand]
    private Task CreateSnapshot()
    {
        return TryAsync(() => SnapshotForm.ShowAsync(Session.Api, Guest));
    }

    [RelayCommand]
    private Task BackUpNow()
    {
        return BackupNow.ShowAsync(Session.Api, Guest);
    }

    [RelayCommand(CanExecute = nameof(CanRollbackSnapshot))]
    private Task RollbackSnapshot(PveSnapshot snapshot)
    {
        return TryAsync(() => SnapshotForm.RollbackAsync(Session.Api, Guest, snapshot.Name, snapshot.HasRam));
    }

    [RelayCommand(CanExecute = nameof(CanDeleteSnapshot))]
    private Task DeleteSnapshot(PveSnapshot snapshot)
    {
        return GuestTasks.RunAsync(Session, Guest, GuestTasks.TaskType(Guest, "delsnapshot"),
            new Confirmation(L.T("Snapshot_DeleteTitle"), L.T("Snapshot_DeleteText", snapshot.Name), L.T("Common_Delete"), true),
            () => Session.Api.DeleteSnapshotAsync(Guest.Node, Guest.Kind, Guest.VmId, snapshot.Name));
    }

    [RelayCommand]
    private Task CopyText(string text)
    {
        return ClipboardHelper.SetTextAsync(text);
    }
}

public sealed record ConfigEntry(string Key, string Value);
