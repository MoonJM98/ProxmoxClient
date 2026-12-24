using ProxmoxClient.Core.Api;
using ProxmoxClient.Core.Models;
using ProxmoxClient.UI.Localization;
using ProxmoxClient.UI.Services;
using ProxmoxClient.UI.Views.Shared;

namespace ProxmoxClient.UI.Views.Guest.Tabs;

/// <summary>스냅숏 찍기 창 — 게스트 목록의 메뉴, 휴대폰 상세, 스냅숏 탭이 함께 쓴다.</summary>
internal static class SnapshotForm
{
    /// <summary>
    ///     이름과 설명을 받아 찍기 시작하고 이름과 작업 번호를 돌려준다(취소하면 null). 끝난 결과는 <see cref="TaskTracker" /> 가 알린다.
    /// </summary>
    public static async Task<(string Name, string Upid)?> ShowAsync(ProxmoxApiClient api, PveResource guest, string? name = null)
    {
        var options = await SnapshotOptions.LoadAsync(api, guest);
        var title = L.T("Shell_TakeSnapshotTitle", GuestTasks.Title(guest));
        var upid = string.Empty;
        var values = await FormDialog.SubmitAsync(title, options.Fields(name ?? $"snap-{DateTime.Now:yyyyMMdd-HHmm}"), async form =>
        {
            // 어느 게스트를 어떤 이름으로 찍을지 보고 눌렀다 — 다시 묻지 않는다
            using var flow = WriteConfirmation.Begin(title, confirmed: true);
            upid = await api.CreateSnapshotAsync(guest.Node, guest.Kind, guest.VmId, form["name"], form["description"],
                form.GetValueOrDefault("ram") == "1");
        });
        return values is null ? null : (values["name"], upid);
    }

    /// <summary>찍을 수 없는 까닭. 찍을 수 있거나 서버에 묻지 못했으면 null — 그때는 찍어 보고 서버의 답을 보인다.</summary>
    public static async Task<string?> WhyNotAsync(ServerSession session, PveResource guest)
    {
        if (session.Permissions.Missing("VM.Snapshot") is { } lacking) return L.T("Rs_NeedsPrivilege", lacking);

        return await SnapshotOptions.IsSupportedAsync(session.Api, guest) ? null : L.T("Gs_NoSnapshot");
    }
}
