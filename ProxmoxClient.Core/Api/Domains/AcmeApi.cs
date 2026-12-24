using ProxmoxClient.Core.Api.Versioning;
using Row = System.Collections.Generic.IReadOnlyDictionary<string, string>;

namespace ProxmoxClient.Core.Api.Domains;

/// <summary>
///     ACME(데이터센터) — 계정·DNS 플러그인·디렉터리·약관. 계정의 외부 계정 연결(eab-kid·eab-hmac-key)은 8.1+.
/// </summary>
public sealed class AcmeApi(ProxmoxApiClient api) : PveDomainApi(api)
{
    [PveApi("GET", "/cluster/acme/account")]
    public Task<IReadOnlyList<Row>> ListAccountsAsync(CancellationToken ct = default)
    {
        return Api.GetTableAsync("cluster/acme/account", ct);
    }

    /// <summary>계정 정보 — directory·location·tos 와, 인증 기관이 답한 account(status·contact·createdAt 등).</summary>
    [PveApi("GET", "/cluster/acme/account/{name}")]
    public Task<Row> AccountAsync(string name, CancellationToken ct = default)
    {
        return Api.GetObjectAsync($"cluster/acme/account/{Seg(name)}", ct);
    }

    /// <summary>계정 등록(작업 UPID) — name·contact·directory·tos_url.</summary>
    [PveApi("POST", "/cluster/acme/account")]
    [PveParam("eab-kid", "8.1")]
    [PveParam("eab-hmac-key", "8.1")]
    public Task<string> RegisterAccountAsync(IReadOnlyDictionary<string, string> form, CancellationToken ct = default)
    {
        return Api.PostActionAsync("cluster/acme/account", Supported(form), ct);
    }

    /// <summary>계정 연락처(메일) 바꾸기 — 인증 기관에 반영한다(작업 UPID).</summary>
    [PveApi("PUT", "/cluster/acme/account/{name}")]
    public Task<string> UpdateAccountAsync(string name, string contact, CancellationToken ct = default)
    {
        return Api.PutActionAsync($"cluster/acme/account/{Seg(name)}",
            new Dictionary<string, string> { ["contact"] = contact }, ct);
    }

    /// <summary>계정 해지(작업 UPID).</summary>
    [PveApi("DELETE", "/cluster/acme/account/{name}")]
    public Task<string> DeactivateAccountAsync(string name, CancellationToken ct = default)
    {
        return Api.DeleteActionAsync($"cluster/acme/account/{Seg(name)}", ct);
    }

    [PveApi("GET", "/cluster/acme/directories")]
    public Task<IReadOnlyList<Row>> DirectoriesAsync(CancellationToken ct = default)
    {
        return Api.GetTableAsync("cluster/acme/directories", ct);
    }

    /// <summary>인증 기관 정보 — termsOfService·externalAccountRequired·website·caaIdentities. 8.1 보다 낮은 서버는 약관 주소만 알려 준다.</summary>
    [PveApi("GET", "/cluster/acme/meta", Since = "8.1")]
    [PveApi("GET", "/cluster/acme/tos", Until = "8.1", Legacy = true)]
    public async Task<Row> DirectoryMetaAsync(string directory, CancellationToken ct = default)
    {
        var query = $"directory={Uri.EscapeDataString(directory)}";
        return await SupportsAsync("8.1", ct).ConfigureAwait(false)
            ? await Api.GetObjectAsync($"cluster/acme/meta?{query}", ct).ConfigureAwait(false)
            : new Dictionary<string, string> { ["termsOfService"] = await Api.GetTextAsync($"cluster/acme/tos?{query}", ct).ConfigureAwait(false) };
    }

    [PveApi("GET", "/cluster/acme/plugins")]
    public Task<IReadOnlyList<Row>> ListPluginsAsync(CancellationToken ct = default)
    {
        return Api.GetTableAsync("cluster/acme/plugins", ct);
    }

    [PveApi("POST", "/cluster/acme/plugins")]
    public Task<string> CreatePluginAsync(IReadOnlyDictionary<string, string> form, CancellationToken ct = default)
    {
        return Api.PostActionAsync("cluster/acme/plugins", form, ct);
    }

    [PveApi("PUT", "/cluster/acme/plugins/{id}")]
    public Task<string> UpdatePluginAsync(string id, IReadOnlyDictionary<string, string> form,
        string? digest = null, CancellationToken ct = default)
    {
        return Api.PutActionAsync($"cluster/acme/plugins/{Seg(id)}", FirewallApi.WithDigest(form, digest), ct);
    }

    [PveApi("DELETE", "/cluster/acme/plugins/{id}")]
    public Task<string> DeletePluginAsync(string id, CancellationToken ct = default)
    {
        return Api.DeleteActionAsync($"cluster/acme/plugins/{Seg(id)}", ct);
    }

    /// <summary>DNS 플러그인 종류와 입력 칸 스키마.</summary>
    [PveApi("GET", "/cluster/acme/challenge-schema")]
    public Task<IReadOnlyList<Row>> ChallengeSchemaAsync(CancellationToken ct = default)
    {
        return Api.GetTableAsync("cluster/acme/challenge-schema", ct);
    }
}
