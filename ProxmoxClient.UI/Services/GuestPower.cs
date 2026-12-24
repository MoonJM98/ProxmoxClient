using ProxmoxClient.Core.Api;
using ProxmoxClient.Core.Models;
using ProxmoxClient.Presentation.Guest;
using ProxmoxClient.UI.Localization;

namespace ProxmoxClient.UI.Services;

/// <summary>게스트 전원 동작 — 확인·요청·강제 정지를 메인·관리 창·휴대폰·콘솔이 함께 쓴다. 결과는 <see cref="TaskTracker" /> 가 알린다.</summary>
public static class GuestPower
{
    public static string IconKey(GuestPowerAction action)
    {
        return action switch
        {
            GuestPowerAction.Start => "IconPlay",
            GuestPowerAction.Shutdown => "IconPower",
            GuestPowerAction.Stop => "IconSquare",
            GuestPowerAction.Suspend => "IconPause",
            GuestPowerAction.Resume => "IconResume",
            GuestPowerAction.Hibernate => "IconMoon",
            _ => "IconRotate"
        };
    }

    /// <summary>단추 이름 — 최대 절전한 VM 의 [시작]은 [이어서 켜기]다(요청은 같다).</summary>
    public static string Label(PveResource? guest, GuestPowerAction action)
    {
        return action == GuestPowerAction.Start && guest is { IsHibernated: true }
            ? L.T("Shell_Continue")
            : GuestPowerRules.Label(action);
    }

    /// <summary>운영체제를 거치지 않는 작업 — 저장하지 않은 데이터가 사라질 수 있다.</summary>
    public static bool IsForced(GuestPowerAction action)
    {
        return action is GuestPowerAction.Stop or GuestPowerAction.Reset;
    }

    /// <summary>"종료 중…"</summary>
    public static string Doing(GuestPowerAction action)
    {
        return L.T("Power_Doing" + action);
    }

    /// <summary>서버 작업 종류 → 전원 동작. 최대 절전은 qmsuspend, 일시정지는 qmpause 이고 HA 게스트는 ha… 로 온다.</summary>
    public static GuestPowerAction ActionOf(string? taskType)
    {
        return taskType switch
        {
            "qmstart" or "vzstart" or "hastart" => GuestPowerAction.Start,
            "qmshutdown" or "vzshutdown" or "hashutdown" => GuestPowerAction.Shutdown,
            "qmstop" or "vzstop" or "hastop" => GuestPowerAction.Stop,
            "qmreboot" or "vzreboot" => GuestPowerAction.Reboot,
            "qmpause" or "vzsuspend" => GuestPowerAction.Suspend,
            "qmresume" or "vzresume" => GuestPowerAction.Resume,
            "qmsuspend" => GuestPowerAction.Hibernate,
            "qmreset" => GuestPowerAction.Reset,
            _ => GuestPowerAction.None
        };
    }

    /// <summary>권한과 게스트 상태로 본 동작 — 도는 작업은 보지 않는다.</summary>
    public static bool IsAllowed(ServerSession session, PveResource? guest, GuestPowerAction action)
    {
        return session.Permissions.CanPowerMgmt && GuestPowerRules.IsAvailable(action, guest);
    }

    /// <summary>지금 걸 수 있는 동작 — 다른 전원 작업이 돌면 막는다. 종료·재부팅이 끝나지 않을 때 빠져나갈 길로 강제 정지는 남긴다.</summary>
    public static bool CanRun(ServerSession session, PveResource? guest, GuestPowerAction action, GuestPowerAction running)
    {
        return IsAllowed(session, guest, action) && running switch
        {
            GuestPowerAction.None => true,
            GuestPowerAction.Shutdown or GuestPowerAction.Reboot => action == GuestPowerAction.Stop,
            _ => false
        };
    }

    /// <param name="running">이 게스트에서 도는 전원 작업 — 강제 정지가 중단시킨다고 알린다.</param>
    public static Task<bool> ConfirmAsync(ServerSession session, PveResource guest, GuestPowerAction action, GuestPowerAction running)
    {
        var label = Label(guest, action);
        var text = L.T(action == GuestPowerAction.Start && guest.IsHibernated ? "Shell_ContinueConfirm" : $"Power_{action}Confirm",
            $"{guest.Kind.Label()} {guest.VmId} {guest.Name}");
        if (action == GuestPowerAction.Stop && running != GuestPowerAction.None)
            text += "\n\n" + L.T("Power_StopAborts", GuestPowerRules.Label(running));
        else if (guest is { Lock: not null, IsHibernated: false }) // 목록은 몇 초 늦다 — 막지 않고 알리기만 한다
            text += "\n\n" + L.T("Shell_LockedHint", StatusNames.Guest(guest.Status, guest.Lock));
        return AppServices.Dialogs.ConfirmAsync(label, text, label, IsForced(action),
            more: action == GuestPowerAction.Reboot ? AppliedByRebootAsync(session.Api, guest) : null);
    }

    /// <summary>재부팅하면 적용될 변경. 없거나 읽지 못하면 null — 재부팅을 막지 않는다.</summary>
    private static async Task<string?> AppliedByRebootAsync(ProxmoxApiClient api, PveResource guest)
    {
        try
        {
            var changes = PendingChanges.Names(await api.GetGuestPendingAsync(guest.Node, guest.Kind, guest.VmId), guest.Kind);
            return changes.Count == 0 ? null : L.T("Gs_RebootApplies", string.Join(", ", changes));
        }
        catch (Exception ex)
        {
            PresentationLog.Warn($"[전원] {guest.VmId} 대기 중 변경 조회 실패: {ex.Message}");
            return null;
        }
    }

    /// <summary>전원 요청을 보낸다(확인을 받은 뒤에만). 돌려주는 값은 작업 번호.</summary>
    public static async Task<string> RequestAsync(ProxmoxApiClient api, PveResource guest, GuestPowerAction action)
    {
        using var flow = WriteConfirmation.Begin(GuestPowerRules.Label(action), confirmed: true);
        return await (action switch
        {
            GuestPowerAction.Start => api.StartGuestAsync(guest.Node, guest.Kind, guest.VmId),
            GuestPowerAction.Shutdown => api.ShutdownGuestAsync(guest.Node, guest.Kind, guest.VmId),
            GuestPowerAction.Stop => ForceStop.RequestAsync(api, guest),
            GuestPowerAction.Reboot => api.RebootGuestAsync(guest.Node, guest.Kind, guest.VmId),
            GuestPowerAction.Suspend => api.SuspendGuestAsync(guest.Node, guest.Kind, guest.VmId),
            GuestPowerAction.Resume => api.ResumeGuestAsync(guest.Node, guest.Kind, guest.VmId),
            GuestPowerAction.Hibernate => api.HibernateGuestAsync(guest.Node, guest.Kind, guest.VmId),
            GuestPowerAction.Reset => api.ResetGuestAsync(guest.Node, guest.VmId),
            _ => throw new ArgumentOutOfRangeException(nameof(action), action, null)
        });
    }

    /// <summary>한 번 묻고 보낸다. 보내지 못하면 까닭을 창으로 알린다. 보냈으면 true.</summary>
    public static async Task<bool> RunAsync(ServerSession session, PveResource guest, GuestPowerAction action)
    {
        if (!await ConfirmAsync(session, guest, action, ActionOf(session.Tasks.RunningFor(guest.VmId)?.Type))) return false;

        try
        {
            await RequestAsync(session.Api, guest, action);
            return true;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            await AppServices.Dialogs.AlertAsync(L.T("Task_FailedTitle"),
                L.T("MainViewModel_M09", GuestPowerRules.Label(action), ErrorText.Describe(ex)));
            return false;
        }
    }
}
