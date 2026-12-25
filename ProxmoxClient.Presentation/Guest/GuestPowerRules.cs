using ProxmoxClient.Core.Models;

namespace ProxmoxClient.Presentation.Guest;

public enum GuestPowerAction
{
    None,
    Start,
    Shutdown,
    Stop,
    Reboot,
    Suspend,
    Resume,
    Hibernate,

    /// <summary>VM 강제 재설정(전원 리셋 버튼) — 게스트 OS 를 거치지 않는다.</summary>
    Reset
}

/// <summary>게스트 상태별로 의미 있는 전원 동작 판정 — 메인 화면·메뉴·콘솔 창이 같은 규칙을 쓴다.</summary>
public static class GuestPowerRules
{
    public static bool IsAvailable(GuestPowerAction action, PveResource? guest)
    {
        if (guest is null || guest.IsTemplate) return false; // 템플릿은 전원 동작 불가

        var on = guest.IsPoweredOn;
        var isVm = guest.Kind == ResourceKind.Qemu;
        // prelaunch 는 꺼진 VM 을 백업하는 동안의 상태, io-error 는 저장소를 고친 뒤 이어서 켤 수 있다
        var halted = guest.Status is "paused" or "suspended" or "prelaunch";

        return action switch
        {
            GuestPowerAction.Start => guest.Status == "stopped",
            GuestPowerAction.Shutdown or GuestPowerAction.Reboot => on && !halted,
            GuestPowerAction.Stop => on,
            GuestPowerAction.Reset => on && isVm,
            GuestPowerAction.Suspend or GuestPowerAction.Hibernate => guest.IsRunning && isVm,
            GuestPowerAction.Resume => isVm && (halted || guest.Status == "io-error"),
            _ => false
        };
    }

    public static string Label(GuestPowerAction action)
    {
        return action switch
        {
            GuestPowerAction.Start => UiText.T("GuestPower_Start"),
            GuestPowerAction.Shutdown => UiText.T("GuestPower_Shutdown"),
            GuestPowerAction.Stop => UiText.T("GuestPower_Stop"),
            GuestPowerAction.Reboot => UiText.T("GuestPower_Reboot"),
            GuestPowerAction.Suspend => UiText.T("GuestPower_Suspend"),
            GuestPowerAction.Resume => UiText.T("GuestPower_Resume"),
            GuestPowerAction.Hibernate => UiText.T("GuestPower_Hibernate"),
            GuestPowerAction.Reset => UiText.T("GuestPower_Reset"),
            _ => string.Empty
        };
    }
}
