using ProxmoxClient.Core.Api;
using ProxmoxClient.Core.Models;
using ProxmoxClient.Presentation.Shared;

namespace ProxmoxClient.Presentation.Node;

/// <summary>노드의 APT 저장소와 구독 — 저장소 설정의 문제를 업데이트·저장소 화면과 노드 요약에 같은 말로 알린다.</summary>
internal sealed record AptStatus(AptRepositories Repositories, bool? HasSubscription)
{
    public static async Task<AptStatus> ReadAsync(ProxmoxApiClient api, string node)
    {
        return new AptStatus(await api.GetAptRepositoriesAsync(node), await api.Nodes.HasSubscriptionAsync(node));
    }

    /// <param name="withAdvice">운영 환경에 권하지 않는 저장소도 말한다 — 저장소 화면에서만. 다른 곳에서는 늘 떠 있게 된다.</param>
    public TableBanner? Banner(bool withAdvice, params IReadOnlyList<TableAction> actions)
    {
        var problems = AptRepositoryStatus.Judge(Repositories, HasSubscription).Where(p => withAdvice || !p.IsAdvice).ToList();
        if (problems.Count == 0) return null;

        var bullet = problems.Count > 1 ? "• " : string.Empty; // 좁은 화면에서는 줄이 접혀 어디부터 다른 문제인지 모른다
        return new TableBanner(string.Join('\n', problems.Select(p => bullet + Text(p))), problems.Exists(p => p.IsCritical), actions);
    }

    private static string Text(AptProblem problem)
    {
        var ceph = problem.IsCeph ? "Ceph " : string.Empty;
        return problem.Kind switch
        {
            AptProblemKind.Unreadable => UiText.T("Nh_AptUnreadable", problem.Detail),
            AptProblemKind.NoRepository => UiText.T("Nh_AptNoRepository"),
            AptProblemKind.Reported => UiText.T("Nh_AptReported", problem.Detail),
            AptProblemKind.EnterpriseWithoutSubscription => UiText.T("Nh_AptNeedsSubscription", ceph),
            AptProblemKind.Free => UiText.T("Nh_AptFree", ceph),
            _ => UiText.T("Nh_AptTest", ceph)
        };
    }
}
