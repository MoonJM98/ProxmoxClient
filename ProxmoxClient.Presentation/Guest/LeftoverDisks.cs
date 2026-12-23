using ProxmoxClient.Core.Api;
using ProxmoxClient.Core.Models;
using ProxmoxClient.Presentation.Shared;
using static ProxmoxClient.Presentation.Shared.FormHelpers;

namespace ProxmoxClient.Presentation.Guest;

/// <summary>설정에는 없지만 저장소에 이 번호로 남은 디스크 — 예전 게스트의 것일 수 있어 지우기 전에 보인다.</summary>
internal static class LeftoverDisks
{
    private const int MaxListed = 15;

    /// <summary>남은 디스크를 보이고 함께 지울지 묻는다. 남은 것이 없으면 묻지 않는다.</summary>
    public static async Task<bool> ConfirmAsync(ProxmoxApiClient api, PveResource guest, object? owner)
    {
        var content = guest.Kind == ResourceKind.Lxc ? "rootdir" : "images";
        var config = await api.GetGuestConfigAsync(guest.Node, guest.Kind, guest.VmId);
        // local-lvm:vm-100-disk-0,size=32G — 앞에 file= 이나 volume= 이 붙기도 한다
        var used = config.Values.SelectMany(value => value.Split(',')).Select(part => part[(part.IndexOf('=') + 1)..]).ToHashSet(StringComparer.Ordinal);
        // 스냅숏에 담은 메모리는 스냅숏과 함께 언제나 지워진다
        var memory = (await api.GetSnapshotsAsync(guest.Node, guest.Kind, guest.VmId))
            .Where(snapshot => snapshot.HasRam).Select(snapshot => $"vm-{guest.VmId}-state-{snapshot.Name}").ToHashSet(StringComparer.Ordinal);
        var disks = new List<string>();
        var unread = new List<string>();
        foreach (var storage in (await api.Storage.NodeStoragesAsync(guest.Node, content)).Select(row => row["storage"]))
            try
            {
                disks.AddRange((await api.Storage.ContentAsync(guest.Node, storage, content, guest.VmId))
                    .Where(volume => !used.Contains(volume["volid"]) && !memory.Contains(Path.GetFileNameWithoutExtension(volume["volid"].Split(':')[^1])))
                    .Select(volume => $"{volume["volid"]} · {TableFormats.Bytes(Value(volume, "size"))}"));
            }
            catch (ProxmoxApiException ex)
            {
                PresentationLog.Warn($"[삭제] {storage} 목록 읽기 실패: {ex.Message}");
                unread.Add(storage);
            }

        if (disks.Count == 0 && unread.Count == 0) return true;

        var lines = disks.Take(MaxListed).ToList();
        if (disks.Count > MaxListed) lines.Add(UiText.T("Prune_More", disks.Count - MaxListed));
        if (disks.Count > 0) lines.InsertRange(0, [UiText.T("Bk_LeftoverDisks", disks.Count), string.Empty]);
        if (unread.Count > 0) lines.Add(UiText.T("Bk_LeftoverUnread", string.Join(", ", unread)));
        return await AppUi.ConfirmAsync(owner, string.Join('\n', lines), UiText.T("GuestLife_DestroyUnreferenced"), destructive: true);
    }
}
