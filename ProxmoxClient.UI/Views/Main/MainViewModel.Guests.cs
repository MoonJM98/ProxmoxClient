using System.ComponentModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ProxmoxClient.Core.Models;
using ProxmoxClient.UI.Localization;
using ProxmoxClient.UI.Services;
using ProxmoxClient.UI.Views.Guest.Tabs;
using ProxmoxClient.UI.Views.Shared;

namespace ProxmoxClient.UI.Views.Main;

/// <summary>
///     선택한 게스트의 상세와 메뉴 — 표시 규칙, IP 주소·메모, 그 게스트의 화면(스냅숏·설정·파일 등) 열기.
///     조건은 모두 속성으로 두어 XAML 바인딩이 그대로 쓴다.
/// </summary>
public sealed partial class MainViewModel
{
    /// <summary>게스트 선택·상태가 바뀔 때(새로 고칠 때마다) 다시 계산할 표시 값 — 한 번에 알린다.</summary>
    private static readonly string[] GuestStateProperties =
    [
        nameof(IsSelectedVm), nameof(GuestIdentity), nameof(IsGuestBusy), nameof(GuestCpuBar), nameof(GuestMemBar),
        nameof(GuestDiskBar), nameof(GuestDiskLabel), nameof(GuestAddressText), nameof(GuestAddressHint), nameof(CanOpenConsole),
        nameof(ShowConsoleMenuButton), nameof(ShowConsolePlainButton), nameof(CanOpenSnapshots), nameof(ShowStart),
        nameof(ShowResume), nameof(ShowShutdown), nameof(ShowShutdownButton), nameof(ShowStop), nameof(ShowStopButton),
        nameof(ShowVmPower), nameof(CanMigrate), nameof(CanConvertToTemplate), nameof(StartLabel)
    ];

    private const int MaxShownAddresses = 2;

    private long _addressesLoadedAt;

    /// <summary>상세를 접어 목록을 넓게 쓴다 — 머리글(이름·전원·콘솔)만 남는다(설정에 저장).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsDetailOpen))]
    public partial bool IsDetailCollapsed { get; set; }

    /// <summary>상세 본문(사용량·그래프)이 보인다 — 이때만 높이를 끌어 바꿀 수 있다.</summary>
    public bool IsDetailOpen => HasSelectedGuest && !IsDetailCollapsed;

    /// <summary>실행 중인 게스트의 IP 주소와, 없으면 그 까닭. 아직 읽지 못했으면 null.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(GuestAddressText), nameof(GuestAddressHint), nameof(HasGuestAddress), nameof(ShownAddresses),
        nameof(MoreAddressesText), nameof(AddressChoices))]
    public partial GuestNetwork? GuestNetwork { get; private set; }

    /// <summary>게스트 설정의 메모(없으면 빈 글자).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(GuestNoteLine), nameof(HasGuestNote))]
    public partial string GuestNote { get; private set; } = string.Empty;

    public bool IsSelectedVm => SelectedGuest is { Kind: ResourceKind.Qemu };

    /// <summary>상태 옆에 이어 붙는 " · VM 100 · 노드 pve1". HA 문제는 따로 붉게 보인다.</summary>
    public string GuestIdentity => SelectedGuest is { } g
        ? $" · {g.Kind.Label()} {g.VmId}{L.T("MainWindow_17")}{g.Node}" + (g.IsTemplate ? $" · {L.T("MainWindow_43")}" : "")
          + (g.HaState is null || StatusNames.HaLevel(g.HaState) == StatusLevel.Error ? "" : $" · {StatusNames.Ha(g.HaState)}")
        : string.Empty;

    public string StartLabel => GuestPower.Label(SelectedGuest, GuestPowerAction.Start);

    /// <summary>전원 작업이 돌고 있다 — 머리글에 진행 막대를 보인다.</summary>
    public bool IsGuestBusy => ActivityOf(SelectedGuest) != GuestPowerAction.None;

    public UsageBar GuestCpuBar => SelectedGuest is { IsRunning: true } g
        ? new UsageBar(g.CpuUsagePercent, L.T("Main2_CpuOf", g.CpuUsagePercent, g.CpuCount))
        : SelectedGuest is { CpuCount: > 0 and var cores } ? new UsageBar(null, L.T("Main2_Cores", cores)) : UsageBar.Empty;

    public UsageBar GuestMemBar => SelectedGuest is { } g
        ? UsageBar.Of(g.MemBytes, g.MaxMemBytes, g.IsRunning)
        : UsageBar.Empty;

    public UsageBar GuestDiskBar => SelectedGuest is { } g
        ? UsageBar.Of(g.DiskBytes, g.MaxDiskBytes, UsageBar.KnowsDisk(g.Kind, g.IsRunning))
        : UsageBar.Empty;

    public string GuestDiskLabel => UsageBar.DiskLabel(SelectedGuest?.Kind ?? ResourceKind.Qemu);

    /// <summary>주소가 없을 때 그 자리에 적는 글.</summary>
    public string GuestAddressText => SelectedGuest is not { IsRunning: true } ? "-"
        : GuestNetwork is not { } network ? L.T("StorageGraph_Loading")
        : GuestNetworkView.Short(network);

    /// <summary>주소를 모르는 까닭과 할 일.</summary>
    public string? GuestAddressHint => SelectedGuest is not { IsRunning: true } ? L.T("Guest_AddressesStopped")
        : GuestNetwork is not { } network ? null
        : GuestNetworkView.Hint(network);

    public bool HasGuestAddress => GuestNetwork is { Addresses.Count: > 0 };

    /// <summary>상세에 보일 주소 — 나머지는 네트워크 카드 표에서 본다.</summary>
    public IReadOnlyList<string> ShownAddresses => GuestNetwork is { } network ? [.. network.Addresses.Take(MaxShownAddresses)] : [];

    public string? MoreAddressesText => GuestNetwork is { Addresses.Count: > MaxShownAddresses and var count }
        ? L.T("Phone_MoreCount", count - MaxShownAddresses) : null;

    /// <summary>[IP 복사]의 하위 메뉴 — 하나뿐이면 없다.</summary>
    public IReadOnlyList<string> AddressChoices => GuestNetwork is { Addresses: { Count: > 1 } addresses } ? addresses : [];

    public string GuestNoteLine => GuestNote.Split('\n', 2)[0].TrimEnd('\r');

    public bool HasGuestNote => GuestNote.Length > 0;

    public bool CanOpenConsole => SelectedGuest is { } guest && GuestTasks.CanOpenConsole(Session, guest);

    /// <summary>VM 은 [콘솔 | ▾] — ▾ 에 콘솔 종류가 있다. CT 는 ▾ 없이 콘솔 버튼만.</summary>
    public bool ShowConsoleMenuButton => CanOpenConsole && IsSelectedVm;

    public bool ShowConsolePlainButton => CanOpenConsole && !IsSelectedVm;

    /// <summary>스냅숏 버튼·메뉴 — 템플릿은 스냅숏을 만들 수 없다.</summary>
    public bool CanOpenSnapshots => Session.Permissions.CanViewSnapshots && SelectedGuest is { IsTemplate: false };

    public bool ShowStart => AllowsPower(GuestPowerAction.Start, SelectedGuest);

    public bool ShowResume => AllowsPower(GuestPowerAction.Resume, SelectedGuest);

    public bool ShowShutdown => AllowsPower(GuestPowerAction.Shutdown, SelectedGuest);

    public bool ShowStop => AllowsPower(GuestPowerAction.Stop, SelectedGuest);

    /// <summary>일시정지·최대 절전·리셋 — 실행 중인 VM 에만 있다.</summary>
    public bool ShowVmPower => AllowsPower(GuestPowerAction.Suspend, SelectedGuest);

    /// <summary>
    ///     [종료 | ▾] 는 켜져 있을 때, [강제 정지] 는 종료·재부팅이 도는 동안(끝나지 않을 때 빠져나갈 길)과
    ///     일시정지된 VM 에(종료할 수 없다) 보인다.
    /// </summary>
    public bool ShowShutdownButton => ShowShutdown && !IsShuttingDown;

    public bool ShowStopButton => ShowStop && !ShowShutdownButton;

    private bool IsShuttingDown => ActivityOf(SelectedGuest) is GuestPowerAction.Shutdown or GuestPowerAction.Reboot;

    /// <summary>이전 — 옮길 수 있는(켜진) 다른 노드가 있을 때만.</summary>
    public bool CanMigrate => Session.Permissions.CanMigrate && SelectedGuest is { } guest
                                                             && Nodes.Any(n => n.IsOnline && n.Node != guest.Node);

    public bool CanConvertToTemplate => Session.Permissions.CanAllocate && SelectedGuest is { IsTemplate: false };

    /// <summary>선택 게스트의 표시 값을 모두 다시 알린다(상태·템플릿·선택 변화).</summary>
    private void RaiseGuestState()
    {
        foreach (var name in GuestStateProperties) OnPropertyChanged(name);
        PowerCommand.NotifyCanExecuteChanged();
        OpenGuestTabCommand.NotifyCanExecuteChanged();
    }

    private void OnWatchedGuestChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(PveResource.UptimeDisplaySeconds)) return; // 매 초 바뀐다 — 다른 값과 무관하다

        RaiseGuestState();
        if (e.PropertyName == nameof(PveResource.IsRunning)) _ = LoadGuestAddressesAsync();
    }

    partial void OnIsDetailCollapsedChanged(bool value)
    {
        if (!_applyingSettings) _ = UpdateSettingsAsync(s => s with { GuestDetailCollapsed = value });
    }

    [RelayCommand]
    private void ToggleDetail()
    {
        IsDetailCollapsed = !IsDetailCollapsed;
    }

    /// <param name="force">false 면(주기 새로고침) 마지막 조회 후 <see cref="GraphRefreshInterval" /> 가 지나야 조회.</param>
    private async Task LoadGuestAddressesAsync(bool force = true)
    {
        if (!force && !IsGraphDue(_addressesLoadedAt)) return;

        _addressesLoadedAt = Environment.TickCount64;
        if (force) GuestNetwork = null; // 다른 게스트의 주소가 남아 보이지 않게
        if (SelectedGuest is not { IsRunning: true } guest) return;

        try
        {
            var network = await Session.Api.GetGuestNetworkAsync(guest.Node, guest.Kind, guest.VmId);
            if (!ReferenceEquals(SelectedGuest, guest) || !guest.IsRunning) return;

            // 같은 주소를 다시 알리면 주소마다 있는 단추와 메뉴가 새로 만들어져, 누르던 것이 끊긴다
            if (GuestNetwork is not { } shown || (shown.Reason, shown.Error) != (network.Reason, network.Error) || !shown.Addresses.SequenceEqual(network.Addresses))
                GuestNetwork = network;
        }
        catch (Exception ex) when (IsTransientError(ex))
        {
            // 일시 오류 — 다음 주기에 다시 읽는다
        }
    }

    private async Task LoadGuestNoteAsync()
    {
        if (SelectedGuest is not { } guest) return;

        var note = string.Empty;
        try
        {
            var config = await Session.Api.GetGuestConfigAsync(guest.Node, guest.Kind, guest.VmId);
            note = Markdown.Plain(config.GetValueOrDefault("description", string.Empty));
        }
        catch (Exception ex) when (IsTransientError(ex))
        {
            // 메모를 못 읽어도 상세는 그대로 쓴다
        }

        if (ReferenceEquals(SelectedGuest, guest)) GuestNote = note;
    }

    /// <summary>VMID·이름·IP 복사 — 상세의 단추와 오른쪽 클릭 메뉴.</summary>
    /// <param name="what">id · name · ip(첫 주소) 또는 복사할 주소.</param>
    [RelayCommand]
    private Task CopyGuestAsync(string what)
    {
        var text = what switch
        {
            "id" => SelectedGuest?.VmId.ToString(),
            "name" => SelectedGuest?.Name,
            "ip" => GuestNetwork?.Addresses.FirstOrDefault(),
            _ => what
        };
        return text is { Length: > 0 } ? ClipboardHelper.SetTextAsync(text) : Task.CompletedTask;
    }

    [RelayCommand]
    private void ShowGuestNetwork()
    {
        if (SelectedGuest is { } guest) GuestNetworkView.Show(Session.Api, guest, null);
    }

    /// <summary>게스트 콘솔 — CT 는 터미널, VM 은 디스플레이 설정에 따라 RDP·VNC. 정지된 게스트도 연다(창에서 시작하면 붙는다).</summary>
    [RelayCommand]
    private async Task OpenConsoleAsync()
    {
        if (SelectedGuest is { } guest) await ConsoleLauncher.OpenGuestAsync(Session, guest);
    }

    /// <summary>스냅숏을 찍을 수 없는 까닭 — 메뉴를 열 때 묻는다. 찍을 수 있거나 아직 모르면 null.</summary>
    [ObservableProperty] public partial string? NoSnapshotReason { get; private set; }

    public async Task CheckSnapshotAsync()
    {
        NoSnapshotReason = null;
        if (!CanOpenSnapshots || SelectedGuest is not { } guest) return;

        var reason = await SnapshotForm.WhyNotAsync(Session, guest);
        if (ReferenceEquals(SelectedGuest, guest)) NoSnapshotReason = reason;
    }

    [RelayCommand]
    private Task TakeSnapshotAsync()
    {
        return SelectedGuest is { } guest ? TryAsync(() => SnapshotForm.ShowAsync(Session.Api, guest)) : Task.CompletedTask;
    }

    [RelayCommand]
    private Task BackupNowAsync()
    {
        return SelectedGuest is { } guest ? BackupNow.ShowAsync(Session.Api, guest) : Task.CompletedTask;
    }

    /// <summary>게스트 기능(설정·스냅숏·복제·백업·방화벽·파일)을 새 화면으로 연다. 없는 기능이면 눌리지 않는다.</summary>
    [RelayCommand(CanExecute = nameof(HasGuestTab))]
    private Task OpenGuestTabAsync(string id)
    {
        if (SelectedGuest is not { } guest || FindGuestFeature(id, guest) is not { } feature) return Task.CompletedTask;

        var view = feature.Create(Session, guest);
        // 관리 창은 안에서 탭을 옮겨 다니므로 처음 연 탭의 이름을 제목에 넣지 않는다
        return AppServices.Navigator.PushViewAsync(view is NavWindow
            ? GuestTasks.Title(guest)
            : $"{L.T(feature.LabelKey)} · {guest.VmId} {guest.Name}", view);
    }

    private bool HasGuestTab(string id)
    {
        return SelectedGuest is { } guest && FindGuestFeature(id, guest) is not null;
    }

    private GuestFeature? FindGuestFeature(string id, PveResource guest)
    {
        return FeatureRegistry.GuestFeatures.FirstOrDefault(f => f.Id == id && f.IsAvailable(Session, guest));
    }

    /// <summary>이전·템플릿 변환·삭제 — 게스트 요약 화면의 작업(<see cref="GuestLifecycleActions" />)을 그대로 쓴다.</summary>
    [RelayCommand]
    private async Task RunLifecycleAsync(string labelKey)
    {
        if (SelectedGuest is not { } guest || GuestLifecycleActions.Create(Session.Api, guest, Session.Permissions)
                .FirstOrDefault(a => a.LabelKey == labelKey) is not { } action)
            return;

        if (guest.IsPoweredOn && labelKey == "GuestLife_Template")
        {
            await AppServices.Dialogs.AlertAsync(L.T(labelKey), L.T("GuestLife_StopFirst")); // 확인을 받은 뒤 거절하지 않게
            return;
        }

        var started = false;
        await TryAsync(async () =>
        {
            TaskTracker.Following = _ => started = true;
            if (await ActionRunner.RunAsync(action, null, null) is not { Length: > 0 } result) return;

            // 시작한 작업의 결과는 작업 추적이 알린다 — 작업 없이 끝난 것(CT 템플릿 변환)만 창으로 보인다
            if (started) StatusMessage = result;
            else await AppServices.Dialogs.AlertAsync(L.T(labelKey), result);
        });
        await RefreshDataAsync();
    }
}
