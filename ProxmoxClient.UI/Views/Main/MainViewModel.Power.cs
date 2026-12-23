using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ProxmoxClient.Core.Api;
using ProxmoxClient.Core.Models;
using ProxmoxClient.UI.Localization;
using ProxmoxClient.UI.Services;

namespace ProxmoxClient.UI.Views.Main;

/// <summary>
///     게스트 전원 동작 — 한 번 묻고 보낸다. 결과는 <see cref="TaskTracker" /> 가 알리므로 여기서는
///     작업이 도는 게스트의 단추만 잠그고, 끝나면 그 게스트의 상태를 바로 반영한다.
/// </summary>
public sealed partial class MainViewModel
{
    /// <summary>한꺼번에 보낼 때 동시에 보내는 요청 수 — PVE 의 일괄 작업 기본값(max_workers)과 같다.</summary>
    private const int BulkRequests = 4;

    /// <summary>확인 창에 이름을 보이는 게스트 수 — 넘으면 "외 N대".</summary>
    private const int BulkNames = 10;

    /// <summary>요청을 보내는 중이거나 끝난 뒤 상태를 읽는 중인 게스트 — 작업 줄이 없는 동안에도 잠가 둔다.</summary>
    private readonly Dictionary<int, GuestPowerAction> _powerPending = [];

    /// <summary>전원 작업이 도는 게스트(VMID → 동작) — 목록과 상세가 "종료 중…" 으로 보인다.</summary>
    [ObservableProperty]
    public partial IReadOnlyDictionary<int, GuestPowerAction> PowerActivity { get; private set; } =
        new Dictionary<int, GuestPowerAction>();

    private GuestPowerAction ActivityOf(PveResource? guest)
    {
        return guest is null ? GuestPowerAction.None : PowerActivity.GetValueOrDefault(guest.VmId);
    }

    /// <summary>권한과 게스트 상태로 본 동작 — 도는 작업은 보지 않는다.</summary>
    private bool AllowsPower(GuestPowerAction action, PveResource? guest)
    {
        return Session.Permissions.CanPowerMgmt && GuestPowerRules.IsAvailable(action, guest);
    }

    /// <summary>지금 이 게스트에 걸 수 있는 동작인지. 종료·재부팅이 끝나지 않을 때 빠져나갈 길로 강제 정지는 남긴다.</summary>
    private bool CanPower(GuestPowerAction action, PveResource? guest)
    {
        if (!AllowsPower(action, guest)) return false;

        return ActivityOf(guest) switch
        {
            GuestPowerAction.None => true,
            GuestPowerAction.Shutdown or GuestPowerAction.Reboot => action == GuestPowerAction.Stop,
            _ => false
        };
    }

    private bool CanPowerSelected(GuestPowerAction action)
    {
        return CanPower(action, SelectedGuest);
    }

    /// <summary>선택한 게스트에 전원 동작을 건다. 다른 게스트에 건 요청을 기다리는 동안에도 누를 수 있다.</summary>
    [RelayCommand(CanExecute = nameof(CanPowerSelected), AllowConcurrentExecutions = true)]
    private async Task PowerAsync(GuestPowerAction action)
    {
        if (SelectedGuest is not { } guest) return;

        var label = GuestPowerRules.Label(action);
        if (!await AppServices.Dialogs.ConfirmAsync(L.T("TableTab_ConfirmTitle"), ConfirmText(action, guest), label,
                action is GuestPowerAction.Stop or GuestPowerAction.Reset))
            return;

        try
        {
            using (WriteConfirmation.Begin(label, confirmed: true)) await RequestPowerAsync(action, guest);
        }
        catch (Exception ex) when (!_disposed)
        {
            await AppServices.Dialogs.AlertAsync(L.T("Error_Title"), L.T("MainViewModel_M09", label, ErrorText.Describe(ex)));
        }
    }

    private string ConfirmText(GuestPowerAction action, PveResource guest)
    {
        var text = L.T(action == GuestPowerAction.Hibernate ? "Main2_HibernateConfirm" : $"Power_{action}Confirm",
            $"{guest.Kind.Label()} {guest.VmId} {guest.Name}");
        return action == GuestPowerAction.Stop && ActivityOf(guest) is var running and not GuestPowerAction.None
            ? text + "\n\n" + L.T("Main2_StopAborts", GuestPowerRules.Label(running))
            : text;
    }

    /// <summary>전원 요청을 보낸다(확인을 받은 뒤에만). 돌려주는 값은 작업 번호 — 진행과 결과는 작업 추적이 이어받는다.</summary>
    private async Task<string> RequestPowerAsync(GuestPowerAction action, PveResource guest)
    {
        _powerPending[guest.VmId] = action;
        UpdatePowerActivity();
        try
        {
            if (action == GuestPowerAction.Stop) await AbortShutdownAsync(guest);

            var upid = await SendPowerAsync(action, guest);
            _ = Session.Tasks.WaitAsync(upid); // 바로 등록해야 요청과 작업 사이에 잠금이 풀리지 않는다
            return upid;
        }
        finally
        {
            ReleasePower(guest.VmId, action);
            UpdatePowerActivity();
        }
    }

    /// <summary>잠금을 푼다 — 그 사이 다른 요청이 잠갔으면 그대로 둔다.</summary>
    private void ReleasePower(int vmid, GuestPowerAction action)
    {
        if (_powerPending.GetValueOrDefault(vmid) == action) _powerPending.Remove(vmid);
    }

    /// <summary>
    ///     도는 종료·재부팅을 멈춘다 — 그 작업이 게스트 설정을 잠그고 있어 그대로 두면 강제 정지가 기다리다 실패한다.
    ///     권한이 없거나 그 사이 끝나 멈추지 못해도 강제 정지는 시도한다.
    /// </summary>
    private async Task AbortShutdownAsync(PveResource guest)
    {
        var running = Tasks.Where(t => t.IsRunning && t.Id == guest.VmId.ToString()
                                                   && PowerTasks.ActionOf(t.Type) is GuestPowerAction.Shutdown
                                                       or GuestPowerAction.Reboot).ToList();
        foreach (var task in running)
        {
            Session.Tasks.Silence(task.Upid); // 일부러 멈춘 작업 — 실패로 알리지 않는다
            try
            {
                await Session.Api.Tasks.StopAsync(task.Node, task.Upid);
            }
            catch (Exception ex) when (IsTransientError(ex))
            {
            }
        }
    }

    private Task<string> SendPowerAsync(GuestPowerAction action, PveResource guest)
    {
        var api = Session.Api;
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

    // ---- 여러 대 한꺼번에

    private bool CanBulkPower(GuestPowerAction action)
    {
        return SelectedGuests.Any(guest => CanPower(action, guest));
    }

    /// <summary>고른 게스트에 한꺼번에 — 할 수 없는 것은 빼고, 한 번 묻고, 결과는 하나로 모아 알린다.</summary>
    [RelayCommand(CanExecute = nameof(CanBulkPower), AllowConcurrentExecutions = true)]
    private async Task BulkPowerAsync(GuestPowerAction action)
    {
        var targets = SelectedGuests.Where(g => CanPower(action, g)).ToList();
        if (targets.Count == 0) return;

        var label = GuestPowerRules.Label(action);
        var names = targets.Take(BulkNames).Select(g => $"{g.VmId} {g.Name}").ToList();
        if (targets.Count > BulkNames) names.Add(L.T("Main2_BulkMore", targets.Count - BulkNames));
        var text = L.T($"Main2_Bulk{action}Confirm", targets.Count) + "\n\n" + string.Join("\n", names);
        if (SelectedGuests.Count - targets.Count is var skipped and > 0) text += "\n\n" + L.T("Main2_BulkSkipped", skipped);
        if (!await AppServices.Dialogs.ConfirmAsync(L.T("TableTab_ConfirmTitle"), text, label,
                action == GuestPowerAction.Stop))
            return;

        (PveResource Guest, StatusLevel Level, string Reason)[] results;
        try
        {
            using var slots = new SemaphoreSlim(BulkRequests);
            using (WriteConfirmation.Begin(label, confirmed: true))
                results = await Task.WhenAll(targets.Select(guest => RunBulkItemAsync(action, guest, slots)));
        }
        catch (Exception) when (_disposed)
        {
            return; // 서버를 떠났다
        }

        var problems = results.Where(r => r.Level != StatusLevel.Good).ToList();
        if (problems.Count < targets.Count)
            AppServices.Dialogs.Toast(L.T("Main2_BulkDone", label, targets.Count - problems.Count));
        if (problems.Count == 0) return;

        AppServices.Dialogs.Notify(new Notice(L.T("Main2_BulkProblems", label, targets.Count, problems.Count),
            string.Join("\n", problems.Select(r => $"{r.Guest.VmId} {r.Guest.Name} — {r.Reason}")))
        {
            IsWarning = problems.All(r => r.Level != StatusLevel.Error)
        });
    }

    private async Task<(PveResource, StatusLevel, string)> RunBulkItemAsync(GuestPowerAction action, PveResource guest,
        SemaphoreSlim slots)
    {
        string upid;
        await slots.WaitAsync();
        try
        {
            upid = await RequestPowerAsync(action, guest);
        }
        catch (Exception ex) when (!_disposed)
        {
            return (guest, StatusLevel.Error, ErrorText.Describe(ex));
        }
        finally
        {
            slots.Release();
        }

        Session.Tasks.Silence(upid); // 결과는 모아서 한 번만 알린다
        var task = await Session.Tasks.WaitAsync(upid);
        var level = StatusNames.TaskLevel(task.Status);
        return (guest, level, level == StatusLevel.Neutral ? StatusNames.Task(task.Status) : task.Status);
    }

    // ---- 진행 상태

    /// <summary>작업 목록과 보내는 중인 요청에서 게스트별 진행 상태를 다시 만든다. 바뀌었을 때만 알린다.</summary>
    private void UpdatePowerActivity()
    {
        var activity = new Dictionary<int, GuestPowerAction>(_powerPending);
        foreach (var task in Tasks) // 새 작업이 위 — 겹치면 새 것
            if (task.IsRunning && PowerTasks.ActionOf(task.Type) is var action and not GuestPowerAction.None
                               && int.TryParse(task.Id, out var vmid))
                activity.TryAdd(vmid, action);

        if (activity.Count == PowerActivity.Count
            && activity.All(pair => PowerActivity.GetValueOrDefault(pair.Key) == pair.Value))
            return;

        PowerActivity = activity;
        RaiseGuestState();
        BulkPowerCommand.NotifyCanExecuteChanged();
    }

    /// <summary>이 앱이 시작한 작업이 시작됐거나 끝났다 — 다음 새로 고침을 기다리지 않고 바로 반영한다.</summary>
    private void OnTaskChanged(PveTask task)
    {
        if (_disposed) return;

        UpsertTask(task);
        if (task.IsRunning) UpdatePowerActivity();
        else _ = ReflectFinishedTaskAsync(task);
    }

    private async Task ReflectFinishedTaskAsync(PveTask task)
    {
        if (PowerTasks.ActionOf(task.Type) is var action and not GuestPowerAction.None
            && Guests.FirstOrDefault(g => g.VmId.ToString() == task.Id) is { } guest)
        {
            // 상태를 읽기 전에 풀면 잠깐 "실행 중" 으로 되돌아가 보인다
            _powerPending.TryAdd(guest.VmId, action);
            await ApplyLiveGuestStatusAsync(guest);
            ReleasePower(guest.VmId, action);
        }

        UpdatePowerActivity();
        await _refresh; // 이미 도는 새로 고침은 작업이 끝나기 전 값을 읽었을 수 있다
        await RefreshDataAsync();
    }

    /// <summary>실시간 상태를 바로 넣는다 — 클러스터 목록은 몇 초 늦다.</summary>
    private async Task ApplyLiveGuestStatusAsync(PveResource guest)
    {
        try
        {
            if (await Session.Api.GetGuestCurrentStatusAsync(guest.Node, guest.Kind, guest.VmId)
                    is { Length: > 0 } status) guest.HoldStatus(status);
        }
        catch (Exception ex) when (IsTransientError(ex))
        {
            // 실시간 조회 실패 — 다음 새로고침이 값을 맞춘다
        }
    }
}
