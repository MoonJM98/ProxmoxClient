using ProxmoxClient.UI.Localization;

namespace ProxmoxClient.UI.Views.Main;

/// <summary>전원 동작과 그 서버 작업.</summary>
internal static class PowerTasks
{
    /// <summary>"종료 중…"</summary>
    public static string Progress(GuestPowerAction action)
    {
        return L.T("Main2_Doing" + action);
    }

    /// <summary>서버 작업 종류 → 전원 동작. 최대 절전은 qmsuspend, 일시정지는 qmpause 이고 HA 게스트는 ha… 로 온다.</summary>
    public static GuestPowerAction ActionOf(string type)
    {
        return type switch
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
}
