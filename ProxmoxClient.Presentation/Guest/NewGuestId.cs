using System.Net.Http;
using ProxmoxClient.Core.Api;

namespace ProxmoxClient.Presentation.Guest;

/// <summary>새 게스트의 번호 — 볼 권한이 없는 게스트가 쓰는 번호일 수도 있어 보내기 직전에 서버에 묻는다.</summary>
public static class NewGuestId
{
    /// <summary>이미 쓰는 번호면 그 까닭과 빈 번호, 써도 되면 null. 묻지 못하면 넘긴다 — 만들 때 서버가 다시 본다.</summary>
    public static async Task<string?> ProblemAsync(ProxmoxApiClient api, int vmid)
    {
        try
        {
            return await api.IsVmIdFreeAsync(vmid) ? null : UiText.T("Guest2_VmIdInUse", vmid, await api.GetNextVmIdAsync());
        }
        catch (Exception ex) when (ex is ProxmoxApiException or HttpRequestException or TaskCanceledException)
        {
            PresentationLog.Warn($"[새 게스트] {vmid}번이 비어 있는지 묻지 못함: {ex.Message}");
            return null;
        }
    }

    /// <summary>입력 창의 보내기에서 — 쓰는 번호면 던져서, 창과 적은 값을 둔 채 까닭을 보인다.</summary>
    public static async Task EnsureFreeAsync(ProxmoxApiClient api, int vmid)
    {
        if (await ProblemAsync(api, vmid) is { } problem) throw new InvalidOperationException(problem);
    }
}
