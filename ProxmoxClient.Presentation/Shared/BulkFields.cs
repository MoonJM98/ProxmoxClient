using ProxmoxClient.Core.Models;

namespace ProxmoxClient.Presentation.Shared;

/// <summary>게스트 일괄 작업 창(클러스터·노드)이 함께 쓰는 칸.</summary>
internal static class BulkFields
{
    /// <summary>종료를 기다리는 시간 — 서버가 받는 범위는 두 시간까지다.</summary>
    public static NumberRange ShutdownTimeout => new(0, 7200);

    /// <summary>끄면 로컬 디스크를 쓰는 켜진 VM 은 이전하지 못한다.</summary>
    public static FormField LocalDisks => new()
    {
        Key = "with-local-disks", LabelKey = "NodePower_LocalDisks", Kind = FormFieldKind.Bool, Initial = "1"
    };

    public static FormField Workers => new()
    {
        Key = "max-workers", LabelKey = "NodePower_MaxWorkers", Number = new NumberRange(1, 64), Advanced = true,
        Hint = UiText.T("Dc2_ServerDefault")
    };

    /// <summary>고른 것 가운데 켜진 컨테이너 — 켜 둔 채 옮길 수 없어 껐다 켠다.</summary>
    public static FormField CtRestart(IReadOnlyList<PveResource> guests)
    {
        return new FormField
        {
            Key = "_restart", LabelKey = "Dc2_CtRestart", Kind = FormFieldKind.Notice,
            NoticeText = values =>
            {
                // 클러스터 창에만 있는 칸 — 끄면 재시작하지 않고 거절한다
                if (values.GetValueOrDefault("online") == "0") return null;

                var picked = values["vms"].Split(',').ToHashSet();
                var restarted = guests.Where(g => g is { Kind: ResourceKind.Lxc, IsRunning: true } && g.Node != values["target"]
                    && picked.Contains(g.VmId.ToString())).Select(g => $"{g.VmId} {g.Name}").ToList();
                return restarted.Count == 0 ? null : UiText.T("Dc2_CtRestartNames", restarted.Count, FormHelpers.Names(restarted));
            }
        };
    }
}
