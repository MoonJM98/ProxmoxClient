using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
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

    private bool AllowsPower(GuestPowerAction action, PveResource? guest)
    {
        return GuestPower.IsAllowed(Session, guest, action);
    }

    private bool CanPower(GuestPowerAction action, PveResource? guest)
    {
        return GuestPower.CanRun(Session, guest, action, ActivityOf(guest));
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

        if (!await GuestPower.ConfirmAsync(Session, guest, action, ActivityOf(guest))) return;

        try
        {
            await RequestPowerAsync(action, guest);
        }
        catch (Exception ex)
        {
            if (Session.IsClosed) return; // 서버를 떠났다 — 기다리던 요청이 끊긴다

            await AppServices.Dialogs.AlertAsync(L.T("Error_Title"),
                L.T("MainViewModel_M09", GuestPowerRules.Label(action), ErrorText.Describe(ex)));
        }
    }

    /// <summary>전원 요청을 보낸다(확인을 받은 뒤에만). 돌려주는 값은 작업 번호 — 진행과 결과는 작업 추적이 이어받는다.</summary>
    private async Task<string> RequestPowerAsync(GuestPowerAction action, PveResource guest)
    {
        _powerPending[guest.VmId] = action;
        UpdatePowerActivity();
        try
        {
            var upid = await GuestPower.RequestAsync(Session.Api, guest, action);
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
        var names = targets.Take(BulkNames).Select(g => $"{g.VmId} {g.Name}" +
            (g.Lock is null ? "" : $" ({StatusNames.Guest(g.Status, g.Lock)})")).ToList();
        if (targets.Count > BulkNames) names.Add(L.T("Main2_BulkMore", targets.Count - BulkNames));
        var text = L.T($"Main2_Bulk{action}Confirm", targets.Count) + "\n\n" + string.Join("\n", names);
        if (SelectedGuests.Count - targets.Count is var skipped and > 0) text += "\n\n" + L.T("Main2_BulkSkipped", skipped);
        if (!await AppServices.Dialogs.ConfirmAsync(L.T("TableTab_ConfirmTitle"), text, label,
                GuestPower.IsForced(action)))
            return;

        (PveResource Guest, StatusLevel Level, string Reason)[] results;
        try
        {
            using var slots = new SemaphoreSlim(BulkRequests);
            results = await Task.WhenAll(targets.Select(guest => RunBulkItemAsync(action, guest, slots)));
        }
        catch (Exception) when (Session.IsClosed)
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
        catch (Exception ex) when (!Session.IsClosed)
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
            if (task.IsRunning && GuestPower.ActionOf(task.Type) is var action and not GuestPowerAction.None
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

        if (task.IsRunning) UpdatePowerActivity();
        else _ = ReflectFinishedTaskAsync(task);
    }

    private async Task ReflectFinishedTaskAsync(PveTask task)
    {
        if (GuestPower.ActionOf(task.Type) is var action and not GuestPowerAction.None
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
