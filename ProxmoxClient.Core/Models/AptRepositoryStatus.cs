using ProxmoxClient.Core.Api;
using Row = System.Collections.Generic.IReadOnlyDictionary<string, string>;

namespace ProxmoxClient.Core.Models;

public enum AptProblemKind
{
    /// <summary>서버가 읽지 못한 저장소 파일.</summary>
    Unreadable,

    /// <summary>켜진 Proxmox VE 저장소가 없다.</summary>
    NoRepository,

    /// <summary>서버가 켜진 저장소에 붙인 경고(배포판 이름이 맞지 않음 등).</summary>
    Reported,

    /// <summary>구독 없이 기업용 저장소를 켰다.</summary>
    EnterpriseWithoutSubscription,

    /// <summary>무구독 저장소.</summary>
    Free,

    /// <summary>시험용 저장소.</summary>
    Test
}

/// <summary>저장소 설정에서 찾은 문제 — 글은 화면이 만든다.</summary>
/// <param name="Detail">서버가 준 까닭(읽지 못한 파일·경고).</param>
public sealed record AptProblem(AptProblemKind Kind, string Detail = "", bool IsCeph = false)
{
    /// <summary>업데이트를 받지 못한다.</summary>
    public bool IsCritical => Kind is AptProblemKind.Unreadable or AptProblemKind.NoRepository;

    /// <summary>업데이트는 받는다 — 운영 환경에 권하지 않을 뿐이다.</summary>
    public bool IsAdvice => Kind is AptProblemKind.Free or AptProblemKind.Test;
}

/// <summary>APT 저장소와 구독을 보고 노드가 업데이트를 제대로 받는지 판정한다.</summary>
public static class AptRepositoryStatus
{
    /// <param name="hasSubscription">살아 있는 구독이 있는지. 모르면(null) 구독에 관한 판단만 뺀다.</param>
    public static IReadOnlyList<AptProblem> Judge(AptRepositories all, bool? hasSubscription)
    {
        var problems = all.Errors
            .Select(e => new AptProblem(AptProblemKind.Unreadable, $"{Text(e, "path")}: {Text(e, "error")}")).ToList();
        var on = all.Standard.Where(repo => IsOn(repo, "status")).Select(repo => Text(repo, "handle")).ToList();
        if (on.TrueForAll(IsCeph)) problems.Add(new AptProblem(AptProblemKind.NoRepository));

        foreach (var repo in all.Repositories.Where(repo => IsOn(repo, "Enabled")))
            problems.AddRange(Warnings(all, repo)
                .Select(warning => new AptProblem(AptProblemKind.Reported, $"{Text(repo, "path")}: {warning}")));
        foreach (var handle in on)
            if (KindOf(handle, hasSubscription) is { } kind)
                problems.Add(new AptProblem(kind, IsCeph: IsCeph(handle)));
        return problems.Distinct().OrderBy(problem => problem.IsAdvice).ToList();
    }

    /// <summary>저장소 한 줄의 문제 — 꺼져 있거나 문제가 없으면 null.</summary>
    public static AptProblemKind? Of(Row repo, AptRepositories all, bool? hasSubscription)
    {
        if (!IsOn(repo, "Enabled")) return null;
        if (Warnings(all, repo).Any()) return AptProblemKind.Reported;

        // 다른 곳의 저장소도 test 같은 이름을 쓴다
        var components = Text(repo, "Components");
        return components.StartsWith("pve", StringComparison.Ordinal) || Text(repo, "URIs").Contains("proxmox.com/", StringComparison.Ordinal)
            ? KindOf(components, hasSubscription)
            : null;
    }

    public static bool IsOn(Row row, string key) => Text(row, key) is "1" or "true";

    /// <param name="name">표준 저장소 이름(ceph-squid-test)이나 구성 요소(pve-no-subscription).</param>
    private static AptProblemKind? KindOf(string name, bool? hasSubscription)
    {
        if (name.EndsWith("no-subscription", StringComparison.Ordinal)) return AptProblemKind.Free;
        if (name.EndsWith("test", StringComparison.Ordinal)) return AptProblemKind.Test;
        return name.EndsWith("enterprise", StringComparison.Ordinal) && hasSubscription == false
            ? AptProblemKind.EnterpriseWithoutSubscription
            : null;
    }

    private static bool IsCeph(string handle) => handle.StartsWith("ceph-", StringComparison.Ordinal);

    /// <summary>다음 배포판을 미리 적어 둔 저장소는 종류가 따로 온다(ignore-pre-upgrade-warning).</summary>
    private static IEnumerable<string> Warnings(AptRepositories all, Row repo)
    {
        return all.Infos.Where(info => Text(info, "kind") is "warning" or "ignore-pre-upgrade-warning"
                                       && Text(info, "path") == Text(repo, "path") && Text(info, "index") == Text(repo, "index"))
            .Select(info => Text(info, "message"));
    }

    private static string Text(Row row, string key) => row.GetValueOrDefault(key, string.Empty);
}
