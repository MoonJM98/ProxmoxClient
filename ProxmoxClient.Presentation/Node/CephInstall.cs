using ProxmoxClient.Core.Api;
using ProxmoxClient.Core.Api.Domains;
using ProxmoxClient.Core.Api.Versioning;
using ProxmoxClient.Presentation.Shared;
using static ProxmoxClient.Presentation.Shared.FormHelpers;
using Row = System.Collections.Generic.IReadOnlyDictionary<string, string>;

namespace ProxmoxClient.Presentation.Node;

/// <summary>
///     Ceph 설치 전에 고르는 것 — 버전과 패키지 저장소. 고른 값은 노드 셸의 pveceph install 에 넘긴다.
///     서버 기본 저장소는 유료(enterprise)라 고르지 않으면 구독이 없는 노드에서 설치가 되지 않는다.
/// </summary>
internal static class CephInstall
{
    /// <summary>pveceph install --repository 가 생긴 버전.</summary>
    private static readonly PveApiVersion RepositorySince = PveApiVersion.Parse("8.0");

    /// <summary>--repository manual 은 9.0.11 에 생겼다 — 버전은 주·부 번호까지만 견준다.</summary>
    private static readonly PveApiVersion ManualSince = PveApiVersion.Parse("9.1");

    /// <returns>pveceph install 에 넘길 인자(<see cref="Options" />). 취소했으면 null.</returns>
    public static async Task<string?> AskAsync(ProxmoxApiClient api, string node, object? owner)
    {
        // 서버는 root@pam 이 아니면 설치 대신 로그인 화면을 띄운다
        if (api.Profile.UserName != "root@pam") throw new InvalidOperationException(UiText.T("St_CephInstallRoot"));

        var releases = api.Ceph.Feature(nameof(CephApi.ReleasesAsync)).IsAvailable
            ? (await api.Ceph.ReleasesAsync(node)).Where(r => IsOn(r, "available")).ToList()
            : [];
        var fields = new List<FormField>
        {
            new()
            {
                Key = "about", Kind = FormFieldKind.Section, LabelKey = "St_CephInstallAbout",
                Hint = UiText.T(releases.Count > 0 ? "St_CephInstallKeepOpen" : "St_CephInstallAsksVersion")
            }
        };
        if (releases.Count > 0)
            fields.Add(new FormField
            {
                Key = "version", LabelKey = "CephTab_Version", Kind = FormFieldKind.Choice, Required = true,
                Choices = releases.Select(r => (Value(r, "release"), ReleaseName(r))).ToList(),
                Initial = releases.Where(r => IsOn(r, "is-default")).Select(r => Value(r, "release")).FirstOrDefault("")
            });
        if (api.Supports(RepositorySince)) fields.AddRange(RepositoryFields(await IsSubscribedAsync(api, node), api.Supports(ManualSince)));

        return await AppUi.FormAsync(owner, UiText.T("St_CephInstallTitle", node), fields) is { } values
            ? Options(values)
            : null;
    }

    /// <summary>pveceph install 의 인자 — termproxy 의 cmd-opts 는 널 문자로 나눈다.</summary>
    internal static string Options(IReadOnlyDictionary<string, string> values)
    {
        return string.Join('\0', new[] { "version", "repository" }.Where(key => Value(values, key).Length > 0)
            .SelectMany(key => new[] { "--" + key, values[key] }));
    }

    /// <param name="subscribed">유효한 구독이 있는가. 읽지 못했으면 null — 기본값 없이 고르게 한다.</param>
    internal static IEnumerable<FormField> RepositoryFields(bool? subscribed, bool hasManual)
    {
        yield return new FormField
        {
            Key = "repository", LabelKey = "St_CephRepo", Kind = FormFieldKind.Choice, Required = true,
            Initial = subscribed switch { true => "enterprise", false => "no-subscription", null => "" },
            Choices =
            [
                ("enterprise", "St_CephRepoEnterprise"), ("no-subscription", "St_CephRepoFree"), ("test", "St_CephRepoTest"),
                .. hasManual ? new[] { ("manual", "St_CephRepoManual") } : []
            ]
        };
        if (subscribed != true)
            yield return Note("enterprise", subscribed is null ? "St_CephRepoUnchecked" : "St_CephRepoNoSubscription");
        yield return Note("no-subscription", "St_CephRepoFreeNote");
        yield return Note("test", "St_CephRepoTestNote");
        yield return Note("manual", "St_CephRepoManualNote");

        static FormField Note(string repository, string textKey) => new()
        {
            Key = "note-" + repository, Kind = FormFieldKind.Section, LabelKey = textKey,
            VisibleWhen = values => Value(values, "repository") == repository
        };
    }

    private static async Task<bool?> IsSubscribedAsync(ProxmoxApiClient api, string node)
    {
        try
        {
            return string.Equals(Value(await api.Nodes.GetSubscriptionAsync(node), "status"), "active",
                StringComparison.OrdinalIgnoreCase);
        }
        catch (ProxmoxApiException)
        {
            return null; // 저장소를 고르는 데만 쓴다 — 모르면 사용자가 고른다
        }
    }

    private static string ReleaseName(Row release)
    {
        var name = $"{Value(release, "release")} {Value(release, "version")}";
        return IsOn(release, "unsupported") ? $"{name} · {UiText.T("St_CephReleaseTest")}" : name;
    }

    private static bool IsOn(Row row, string key)
    {
        return Value(row, key) is "1" or "true";
    }
}
