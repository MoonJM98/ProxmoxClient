using System.Globalization;
using ProxmoxClient.Core.Api;
using ProxmoxClient.Core.Models;
using ProxmoxClient.Presentation.Shared;
using static ProxmoxClient.Presentation.Shared.FormHelpers;

namespace ProxmoxClient.Presentation.Storage;

/// <summary>
///     디스크 이미지를 쓰는 게스트 — 서버는 쓰고 있는 디스크도 지우므로, 지우기 전에 게스트 설정에서 찾는다.
/// </summary>
/// <param name="Owner">이름에 적힌 번호의 게스트 — 지워졌거나 볼 권한이 없으면 null.</param>
/// <param name="User">이 디스크가 설정이나 스냅숏에 있는 게스트.</param>
/// <param name="Place">그 자리 — 설정 칸(scsi0)이나 스냅숏 이름.</param>
/// <param name="Problem">설정을 다 읽지 못한 까닭 — 이때는 쓰는 게스트가 없다고 말할 수 없다.</param>
/// <param name="IsReplica">다른 노드의 게스트를 이 노드로 복제해 둔 사본이다.</param>
internal sealed record DiskUse(
    PveResource? Owner,
    PveResource? User = null,
    string Place = "",
    bool InSnapshot = false,
    string? Problem = null,
    bool IsReplica = false)
{
    private const int ReadsAtOnce = 8;
    private const int MaxProblems = 3;

    public static async Task<DiskUse> FindAsync(ProxmoxApiClient api, string node, string storage,
        IReadOnlyDictionary<string, string> disk)
    {
        ClusterOverview overview;
        try
        {
            overview = await api.GetClusterOverviewAsync();
        }
        catch (ProxmoxApiException ex)
        {
            return new DiskUse(null, Problem: ex.Message);
        }

        var owner = overview.Guests.FirstOrDefault(g =>
            g.VmId.ToString(CultureInfo.InvariantCulture) == Value(disk, "vmid"));
        var place = overview.Storages.FirstOrDefault(s => s.Node == node && s.Storage == storage);
        // 이 노드에만 있는 저장소면 다른 노드의 게스트는 이름만 같은 다른 디스크를 쓴다
        var shared = place is not { IsShared: false };
        var guests = overview.Guests.Where(g => shared || g.Node == node).OrderByDescending(g => g == owner);
        var offline = overview.Nodes.Where(n => !n.IsOnline).Select(n => n.Node).ToHashSet(StringComparer.Ordinal);

        var problems = new List<string>();
        foreach (var some in guests.Chunk(ReadsAtOnce))
        {
            var found = await Task.WhenAll(some.Select(g => offline.Contains(g.Node)
                ? Task.FromResult(new DiskUse(owner, Problem: UiText.T("St_GuestNodeOffline", g.Node)))
                : LookAsync(api, g, owner, Value(disk, "volid"))));
            if (found.FirstOrDefault(use => use.User is not null) is { } used) return used;

            problems.AddRange(found.Select(use => use.Problem).OfType<string>());
        }

        var isReplica = false;
        // 복제는 ZFS 저장소에서만 된다 — 다른 저장소의 것은 남은 디스크다
        if (place is { IsShared: false, PluginType: "zfspool" } && owner is not null && owner.Node != node)
            try
            {
                isReplica = (await api.Jobs.ListReplicationAsync()).Any(job => Value(job, "guest") == Value(disk, "vmid") && Value(job, "target") == node);
            }
            catch (ProxmoxApiException ex)
            {
                problems.Add(ex.Message);
            }

        return new DiskUse(owner, IsReplica: isReplica,
            Problem: problems.Count == 0 ? null : string.Join('\n', problems.Distinct().Take(MaxProblems)));
    }

    private static async Task<DiskUse> LookAsync(ProxmoxApiClient api, PveResource guest, PveResource? owner, string volid)
    {
        try
        {
            // 떼기로 하고 아직 재부팅하지 않은 디스크도 쓰는 중이다
            var config = await api.GetGuestPendingAsync(guest.Node, guest.Kind, guest.VmId);
            if ((KeyOf(config.Current, volid) ?? KeyOf(config.Effective, volid)) is { } key)
                return new DiskUse(owner, guest, key);

            if (guest != owner) return new DiskUse(owner);

            foreach (var snapshot in await api.GetSnapshotsAsync(guest.Node, guest.Kind, guest.VmId))
                if (snapshot.Name != "current" &&
                    KeyOf(await api.GetSnapshotConfigAsync(guest.Node, guest.Kind, guest.VmId, snapshot.Name), volid) is not null)
                    return new DiskUse(owner, guest, snapshot.Name, InSnapshot: true);

            return new DiskUse(owner);
        }
        catch (ProxmoxApiException ex)
        {
            return new DiskUse(owner, Problem: $"{guest.VmId} · {guest.Name}: {ex.Message}");
        }
    }

    /// <summary>이 볼륨이 적힌 설정 칸(scsi0·rootfs·unused0·vmstate …). 없으면 null.</summary>
    public static string? KeyOf(IReadOnlyDictionary<string, string> config, string volid)
    {
        return config.FirstOrDefault(option => option.Value.Split(',')
            .Any(part => part == volid || part.EndsWith("=" + volid, StringComparison.Ordinal))).Key;
    }
}
