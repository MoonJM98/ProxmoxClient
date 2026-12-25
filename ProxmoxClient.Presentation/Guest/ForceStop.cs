using ProxmoxClient.Core.Api;
using ProxmoxClient.Core.Models;

namespace ProxmoxClient.Presentation.Guest;

/// <summary>강제 정지 — 도는 종료·재부팅이 게스트를 잠그고 있으면 정지가 기다리다 실패하므로 먼저 멈춘다.</summary>
public static class ForceStop
{
    public static async Task<string> RequestAsync(ProxmoxApiClient api, PveResource guest)
    {
        try
        {
            foreach (var task in await api.GetNodeTasksAsync(guest.Node, true, guest.VmId))
                if (task.Type is "qmshutdown" or "vzshutdown" or "qmreboot" or "vzreboot")
                    await api.Tasks.StopAsync(task.Node, task.Upid);
        }
        catch (ProxmoxApiException)
        {
            // 남이 시작한 작업은 멈출 권한이 없을 수 있다 — 그래도 정지는 보내 본다
        }

        return await api.StopGuestAsync(guest.Node, guest.Kind, guest.VmId);
    }
}
