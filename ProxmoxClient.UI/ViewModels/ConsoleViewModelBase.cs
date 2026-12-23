using System.Net.WebSockets;
using CommunityToolkit.Mvvm.ComponentModel;
using ProxmoxClient.Core.Api;
using ProxmoxClient.Core.Models;
using ProxmoxClient.Presentation.Guest;
using ProxmoxClient.UI.Localization;
using ProxmoxClient.UI.Services;

namespace ProxmoxClient.UI.ViewModels;

/// <summary>
///     콘솔(VNC·RDP)과 터미널이 함께 쓰는 것 — 연결될 때까지의 흐름, 가운데 안내, 게스트 전원.
///     게스트가 꺼져 있으면 [시작]을 보이고 켜지면 저절로 연결한다(다른 곳에서 켜도 된다).
///     뜻하지 않게 끊기면 간격을 늘려 가며 정해진 횟수만큼 다시 연결한다.
/// </summary>
public abstract partial class ConsoleViewModelBase(ServerSession? session) : ViewModelBase
{
    /// <summary>끊긴 뒤 다시 연결하기까지 기다리는 시간(초).</summary>
    private static readonly int[] RetryDelays = [1, 2, 5, 10, 15];

    /// <summary>이보다 오래 연결돼 있었으면 횟수를 처음부터 센다 — 붙자마자 끊는 서버에 끝없이 붙지 않게.</summary>
    private const int StableMs = 30_000;

    private const int PowerPollMs = 2000;

    /// <summary>네트워크가 끊겼으면 상태 읽기를 오래 기다리지 않고 다시 연결부터 해 본다.</summary>
    private const int StatusTimeoutMs = 5000;

    private CancellationTokenSource? _flow;
    private string? _problem;
    private int _retries;
    private long _connectedAt;

    /// <summary>전원·권한을 볼 서버(노드 셸은 게스트가 없어 쓰지 않는다).</summary>
    public ServerSession? Session { get; } = session;

    public abstract PveResource? Guest { get; }

    /// <summary>가운데 안내(연결 중·끊김·꺼짐) — 연결돼 있으면 null.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasStatus))]
    public partial string? Status { get; protected set; }

    public bool HasStatus => Status is not null;

    [ObservableProperty] public partial bool IsConnected { get; private set; }

    [ObservableProperty] public partial bool IsConnecting { get; private set; }

    /// <summary>끊겼거나 실패했다 — [다시 연결].</summary>
    [ObservableProperty] public partial bool CanReconnect { get; protected set; }

    /// <summary>저절로 다시 연결하는 중이다 — [그만].</summary>
    [ObservableProperty] public partial bool IsRetrying { get; private set; }

    /// <summary>게스트가 꺼져 있어 켜지기를 기다린다.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanStart))]
    public partial bool IsGuestOff { get; private set; }

    /// <summary>꺼져 있던 게스트를 켜는(재부팅하는) 작업이 진행 중이다.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanStart))]
    private partial bool IsBooting { get; set; }

    /// <summary>[시작] 을 보인다.</summary>
    public bool CanStart => IsGuestOff && CanPower && !IsBooting;

    /// <summary>전원 권한이 있는 게스트다.</summary>
    public bool CanPower => Guest is { IsTemplate: false } && Session?.Permissions.CanPowerMgmt == true;

    /// <summary>연결하거나 켜지기를 기다리는 중이다.</summary>
    protected bool IsWorking => _flow is not null;

    /// <summary>새 세션으로 한 번 연결한다 — 되면 null, 안 되면 까닭.</summary>
    protected abstract Task<string?> ConnectOnceAsync();

    /// <summary>하던 연결을 버린다.</summary>
    protected abstract void AbandonSession();

    /// <summary>다시 연결 — 하던 연결·기다림은 버리고 지금 새로 연결한다.</summary>
    public Task ReconnectAsync()
    {
        return IsRemoved ? Task.CompletedTask : RunAsync(null, false);
    }

    protected void OnConnected()
    {
        _connectedAt = Environment.TickCount64;
        IsConnected = true;
        CanReconnect = false;
        Status = null;
    }

    /// <summary>끊긴 까닭 — 소켓이 그냥 끊긴 것은 더 알려 줄 것이 없다(영어 기술 문구뿐).</summary>
    protected static string Describe(Exception? closed, string plainKey, string detailKey)
    {
        return closed is null or WebSocketException ? L.T(plainKey) : L.T(detailKey, ErrorText.Describe(closed));
    }

    /// <summary>연결이 끊겼다. <paramref name="retry" /> 면 저절로 다시 연결한다.</summary>
    protected void OnClosed(string problem, bool retry)
    {
        if (!IsConnected || IsRemoved) return; // 우리가 끊었다

        IsConnected = false;
        Status = problem;
        _ = RunAsync(problem, retry);
    }

    /// <summary>하던 연결·기다림을 멈추고 끊은 상태로 — 안내는 부르는 쪽이 정한다.</summary>
    protected void StopConnecting()
    {
        _flow?.Cancel();
        _flow = null;
        IsConnected = IsConnecting = IsRetrying = IsGuestOff = CanReconnect = false;
    }

    /// <summary>[그만] — 저절로 다시 연결하기를 멈춘다.</summary>
    public void CancelRetry()
    {
        StopConnecting();
        AbandonSession();
        Status = _problem;
        CanReconnect = true;
    }

    /// <summary>연결될 때까지 이어서 한다. <paramref name="problem" /> 은 방금 끊긴 까닭(새로 연결하면 null).</summary>
    private async Task RunAsync(string? problem, bool retry)
    {
        StopConnecting();
        var flow = _flow = new CancellationTokenSource();
        var token = flow.Token;
        CanReconnect = problem is not null;
        if (problem is null || Environment.TickCount64 - _connectedAt > StableMs) _retries = 0;
        try
        {
            while (true)
            {
                // 목록에서 꺼져 있으면 연결해 보기 전에, 연결이 안 됐으면 그때 — 정말 꺼졌는지 서버에 묻는다
                var looksOff = GuestPowerRules.IsAvailable(GuestPowerAction.Start, Guest);
                if ((looksOff || problem is not null) && await WaitWhileOffAsync(token))
                {
                    retry = true; // 켜진 직후에는 몇 번 실패할 수 있다
                    _retries = 0;
                }
                else if (problem is not null)
                {
                    if (!retry || _retries == RetryDelays.Length) break;

                    await CountDownAsync(problem, RetryDelays[_retries++], token);
                }

                CanReconnect = false;
                IsConnecting = true;
                problem = await ConnectOnceAsync();
                token.ThrowIfCancellationRequested();
                IsConnecting = false;
                if (problem is null) return;
            }

            IsRetrying = false;
            Status = problem;
            CanReconnect = true;
        }
        catch (OperationCanceledException)
        {
            // 새로 연결했거나 그만뒀거나 화면을 닫았다
        }
        finally
        {
            if (_flow == flow)
            {
                _flow = null;
                IsRetrying = false;
            }
        }
    }

    private async Task CountDownAsync(string problem, int seconds, CancellationToken token)
    {
        _problem = problem;
        IsRetrying = CanReconnect = true;
        for (; seconds > 0; seconds--)
        {
            Status = L.T("Con_RetryIn", problem, seconds, _retries, RetryDelays.Length);
            await Task.Delay(1000, token);
        }

        Status = L.T("Con_Retrying", _retries, RetryDelays.Length);
    }

    // ------------------------------------------------------------- 게스트 전원

    /// <summary>게스트가 꺼져 있으면 알리고 켜질 때까지 기다린다. 꺼져 있지 않으면 바로 false.</summary>
    private async Task<bool> WaitWhileOffAsync(CancellationToken token)
    {
        if (Session is not { } session || await IsOffAsync(token) != true) return false;

        IsRetrying = CanReconnect = false;
        IsGuestOff = true;
        session.Tasks.Changed += OnTaskChanged;
        try
        {
            do
            {
                IsBooting = HasBootTask();
                Status = L.T(IsBooting ? "Console_WaitingBoot" : "Con_GuestOff");
                await Task.Delay(PowerPollMs, token);
            } while (await IsOffAsync(token) != false);
        }
        finally
        {
            session.Tasks.Changed -= OnTaskChanged;
        }

        IsGuestOff = false;
        return true;
    }

    /// <summary>켜는 작업이 시작됐으면 바로 알린다. 끝난 것은 다음 상태 읽기에서 본다(켜졌으면 연결, 실패면 다시 [시작]).</summary>
    private void OnTaskChanged(PveTask task)
    {
        if (!HasBootTask()) return;

        IsBooting = true;
        Status = L.T("Console_WaitingBoot");
    }

    private bool HasBootTask()
    {
        return Guest is { } guest && Session?.Tasks.RunningFor(guest.VmId)?.Type is "qmstart" or "qmreboot" or "vzstart" or "vzreboot";
    }

    /// <summary>게스트가 꺼져 있나(서버에 묻는다) — 게스트가 없거나 읽지 못하면 null.</summary>
    private async Task<bool?> IsOffAsync(CancellationToken token)
    {
        if (Guest is not { } guest || Session is not { } session) return null;

        using var limit = CancellationTokenSource.CreateLinkedTokenSource(token);
        limit.CancelAfter(StatusTimeoutMs);
        try
        {
            var status = await session.Api.GetGuestCurrentStatusAsync(guest.Node, guest.Kind, guest.VmId, limit.Token);
            if (status.Length == 0) return null;

            if (status != guest.Status) guest.UpdateStatus(status);
            return status == "stopped";
        }
        catch (Exception) when (!token.IsCancellationRequested)
        {
            return null;
        }
    }

    /// <summary>게스트 상태를 다시 읽는다 — 전원 메뉴가 할 수 있는 것만 보이게.</summary>
    public Task RefreshGuestStatusAsync()
    {
        return IsOffAsync(CancellationToken.None);
    }

    /// <summary>전원 동작 — 확인을 받고 요청한다. 결과는 작업 추적(TaskTracker)이 알린다.</summary>
    public async Task RunPowerAsync(GuestPowerAction action)
    {
        if (Guest is not { } guest || Session is not { } session) return;

        var label = GuestPowerRules.Label(action);
        if (!await AppServices.Dialogs.ConfirmAsync(L.T("TableTab_ConfirmTitle"),
                L.T("GuestPower_Confirm", guest.Kind.Label(), guest.VmId, guest.Name, label), label,
                action is GuestPowerAction.Stop or GuestPowerAction.Reset))
            return;

        try
        {
            using (WriteConfirmation.Begin(label, confirmed: true)) await RequestAsync(session.Api, guest, action);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            await AppServices.Dialogs.AlertAsync(L.T("Task_FailedTitle"), ErrorText.Describe(ex));
        }
    }

    private static Task<string> RequestAsync(ProxmoxApiClient api, PveResource guest, GuestPowerAction action)
    {
        return action switch
        {
            GuestPowerAction.Start => api.StartGuestAsync(guest.Node, guest.Kind, guest.VmId),
            GuestPowerAction.Shutdown => api.ShutdownGuestAsync(guest.Node, guest.Kind, guest.VmId),
            GuestPowerAction.Stop => api.StopGuestAsync(guest.Node, guest.Kind, guest.VmId),
            GuestPowerAction.Reboot => api.RebootGuestAsync(guest.Node, guest.Kind, guest.VmId),
            GuestPowerAction.Suspend => api.SuspendGuestAsync(guest.Node, guest.Kind, guest.VmId),
            GuestPowerAction.Resume => api.ResumeGuestAsync(guest.Node, guest.Kind, guest.VmId),
            GuestPowerAction.Hibernate => api.HibernateGuestAsync(guest.Node, guest.Kind, guest.VmId),
            GuestPowerAction.Reset => api.ResetGuestAsync(guest.Node, guest.VmId),
            _ => throw new ArgumentOutOfRangeException(nameof(action), action, null)
        };
    }
}
