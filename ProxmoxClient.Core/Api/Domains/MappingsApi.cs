using System.Text.Json;
using ProxmoxClient.Core.Api.Versioning;
using Row = System.Collections.Generic.IReadOnlyDictionary<string, string>;

namespace ProxmoxClient.Core.Api.Domains;

/// <summary>
///     리소스 매핑(PVE 8.0+) — PCI·USB, 디렉터리(8.3+). 이름 하나로 여러 노드의 같은 장치를 묶는다.
///     map 은 노드마다 한 줄("node=…,path=…")이고 줄마다 키를 반복해 보낸다(각 줄 안의 쉼표는 그대로).
/// </summary>
public sealed class MappingsApi(ProxmoxApiClient api) : PveDomainApi(api)
{
    private const string Dir = "8.3";
    private const string LiveMigration = "8.3";

    /// <summary>이 서버가 아는 매핑 종류(dir 은 8.3+).</summary>
    public IReadOnlyList<string> Kinds =>
        Api.Supports(PveApiVersion.Parse(Dir)) ? ["pci", "usb", "dir"] : ["pci", "usb"];

    /// <summary>그 매핑 종류(pci·usb·dir)를 이 서버에서 쓸 수 있는지 — 하위 탭·선택지용.</summary>
    public ApiFeature KindFeature(string kind)
    {
        return new ApiFeature(() => IsSupported(nameof(ListAsync)) && Kinds.Contains(kind));
    }

    [PveApi("GET", "/cluster/mapping/pci", Since = "8.0")]
    [PveApi("GET", "/cluster/mapping/usb", Since = "8.0")]
    [PveApi("GET", "/cluster/mapping/dir", Since = Dir)]
    public async Task<IReadOnlyList<Row>> ListAsync(string kind, CancellationToken ct = default)
    {
        await RequireKindAsync(kind, ct).ConfigureAwait(false);
        return await Api.GetTableAsync($"cluster/mapping/{Seg(kind)}", ct).ConfigureAwait(false);
    }

    /// <summary>그 노드의 실제 장치와 맞지 않는 매핑 — 이름마다 서버가 말한 까닭.</summary>
    [PveApi("GET", "/cluster/mapping/pci", Since = "8.0")]
    [PveApi("GET", "/cluster/mapping/usb", Since = "8.0")]
    [PveApi("GET", "/cluster/mapping/dir", Since = Dir)]
    public async Task<Row> ProblemsAsync(string kind, string node, CancellationToken ct = default)
    {
        await RequireKindAsync(kind, ct).ConfigureAwait(false);
        var list = await Api.GetJsonAsync($"cluster/mapping/{Seg(kind)}?check-node={Uri.EscapeDataString(node)}", ct).ConfigureAwait(false);
        return Problems(list);
    }

    /// <summary>검사 결과는 checks 에, USB 만 errors 에 온다. 경고(그 노드의 설정이 없음)는 목록의 map 으로 알 수 있어 뺀다.</summary>
    internal static Row Problems(JsonElement list)
    {
        var problems = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var mapping in list.EnumerateArray())
        {
            if (!mapping.TryGetProperty("checks", out var checks) && !mapping.TryGetProperty("errors", out checks)) continue;

            var errors = checks.EnumerateArray().Where(check => check.GetProperty("severity").GetString() == "error")
                .Select(check => check.GetProperty("message").GetString()!.Replace("Invalid configuration: ", string.Empty).Trim()).ToList();
            if (errors.Count > 0) problems[mapping.GetProperty("id").GetString()!] = string.Join(", ", errors);
        }

        return problems;
    }

    [PveApi("GET", "/cluster/mapping/pci/{id}", Since = "8.0")]
    [PveApi("GET", "/cluster/mapping/usb/{id}", Since = "8.0")]
    [PveApi("GET", "/cluster/mapping/dir/{id}", Since = Dir)]
    public async Task<Row> GetAsync(string kind, string id, CancellationToken ct = default)
    {
        await RequireKindAsync(kind, ct).ConfigureAwait(false);
        return await Api.GetConfigLinesAsync($"cluster/mapping/{Seg(kind)}/{Seg(id)}", ct).ConfigureAwait(false);
    }

    /// <summary>values: id, map(줄마다), description, (PCI) mdev·live-migration-capable.</summary>
    [PveApi("POST", "/cluster/mapping/pci", Since = "8.0")]
    [PveApi("POST", "/cluster/mapping/usb", Since = "8.0")]
    [PveApi("POST", "/cluster/mapping/dir", Since = Dir)]
    [PveParam("live-migration-capable", LiveMigration)]
    public async Task<string> CreateAsync(string kind, IReadOnlyDictionary<string, string> values,
        CancellationToken ct = default)
    {
        await RequireKindAsync(kind, ct).ConfigureAwait(false);
        return await Api.SendPairsAsync(HttpMethod.Post, $"cluster/mapping/{Seg(kind)}",
            ToPairs(values, false, Api.Supports(PveApiVersion.Parse(LiveMigration))), ct).ConfigureAwait(false);
    }

    /// <summary>map 을 통째로 바꾼다. 비운 설명은 delete.</summary>
    /// <param name="digest">읽은 뒤 다른 곳에서 바뀌었으면 서버가 거절한다.</param>
    [PveApi("PUT", "/cluster/mapping/pci/{id}", Since = "8.0")]
    [PveApi("PUT", "/cluster/mapping/usb/{id}", Since = "8.0")]
    [PveApi("PUT", "/cluster/mapping/dir/{id}", Since = Dir)]
    [PveParam("live-migration-capable", LiveMigration)]
    public async Task<string> UpdateAsync(string kind, string id, IReadOnlyDictionary<string, string> values,
        string? digest = null, CancellationToken ct = default)
    {
        await RequireKindAsync(kind, ct).ConfigureAwait(false);
        var pairs = ToPairs(values, true, Api.Supports(PveApiVersion.Parse(LiveMigration)));
        if (digest is not null) pairs.Add(new("digest", digest));
        return await Api.SendPairsAsync(HttpMethod.Put, $"cluster/mapping/{Seg(kind)}/{Seg(id)}", pairs, ct)
            .ConfigureAwait(false);
    }

    [PveApi("DELETE", "/cluster/mapping/pci/{id}", Since = "8.0")]
    [PveApi("DELETE", "/cluster/mapping/usb/{id}", Since = "8.0")]
    [PveApi("DELETE", "/cluster/mapping/dir/{id}", Since = Dir)]
    public async Task<string> DeleteAsync(string kind, string id, CancellationToken ct = default)
    {
        await RequireKindAsync(kind, ct).ConfigureAwait(false);
        return await Api.DeleteActionAsync($"cluster/mapping/{Seg(kind)}/{Seg(id)}", ct).ConfigureAwait(false);
    }

    /// <summary>
    ///     화면 값 → 요청 쌍: map 은 줄마다 반복, 체크 칸은 추가 때 켠 것만(수정은 항상), 비운 설명은 수정 때 delete.
    ///     liveMigration 이 false(8.3 전 서버)면 live-migration-capable 을 보내지 않는다.
    /// </summary>
    public static List<KeyValuePair<string, string>> ToPairs(IReadOnlyDictionary<string, string> values,
        bool isEdit, bool liveMigration = true)
    {
        var pairs = values["map"].Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(line => new KeyValuePair<string, string>("map", line)).ToList();
        if (values.TryGetValue("id", out var id)) pairs.Add(new("id", id));
        var flags = liveMigration ? new[] { "mdev", "live-migration-capable" } : ["mdev"];
        foreach (var key in flags)
            if (values.TryGetValue(key, out var flag) && (isEdit || flag == "1")) pairs.Add(new(key, flag));
        var description = values.TryGetValue("description", out var d) ? d : string.Empty;
        if (description.Length > 0) pairs.Add(new("description", description));
        else if (isEdit) pairs.Add(new("delete", "description"));
        return pairs;
    }

    private async Task RequireKindAsync(string kind, CancellationToken ct)
    {
        await Api.RequireAsync(GetType(), ct, nameof(ListAsync)).ConfigureAwait(false);
        if (kind == "dir" && !await SupportsAsync(Dir, ct).ConfigureAwait(false))
            throw new ProxmoxApiException(Localization.Res.T("Api_VersionRequired", Dir, Api.ServerVersion));
    }
}
