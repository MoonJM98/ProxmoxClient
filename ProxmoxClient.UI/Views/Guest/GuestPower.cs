using ProxmoxClient.Core.Api;
using ProxmoxClient.Core.Models;
using ProxmoxClient.UI.Localization;
using ProxmoxClient.UI.Services;

namespace ProxmoxClient.UI.Views.Guest;

/// <summary>게스트 관리 화면의 전원 동작 — 확인 규칙·문구는 메인 화면과 같다(시작·재개는 통신 계층이 묻는다).</summary>
internal static class GuestPower
{
    public static string IconKey(GuestPowerAction action) => action switch
    {
        GuestPowerAction.Start => "IconPlay",
        GuestPowerAction.Shutdown => "IconPower",
        GuestPowerAction.Stop => "IconSquare",
        GuestPowerAction.Suspend => "IconPause",
        GuestPowerAction.Resume => "IconResume",
        GuestPowerAction.Hibernate => "IconMoon",
        _ => "IconRotate"
    };

    /// <returns>시작한 작업(UPID). 취소했으면 null.</returns>
    public static async Task<string?> RunAsync(ProxmoxApiClient api, PveResource guest, GuestPowerAction action)
    {
        var label = GuestPowerRules.Label(action);
        var asked = action is not (GuestPowerAction.Start or GuestPowerAction.Resume);
        if (asked && !await AppServices.Dialogs.ConfirmAsync(L.T("TableTab_ConfirmTitle"),
                L.T("GuestPower_Confirm", guest.Kind.Label(), guest.VmId, guest.Name, label), label,
                action is GuestPowerAction.Stop or GuestPowerAction.Reset))
            return null;

        using var flow = WriteConfirmation.Begin(label, confirmed: asked);
        try
        {
            return await SendAsync(api, guest, action);
        }
        catch (WriteCancelledException)
        {
            return null;
        }
    }

    private static Task<string> SendAsync(ProxmoxApiClient api, PveResource guest, GuestPowerAction action) => action switch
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
