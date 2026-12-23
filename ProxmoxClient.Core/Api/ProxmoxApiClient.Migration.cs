using System.Text.Json;
using ProxmoxClient.Core.Models;

namespace ProxmoxClient.Core.Api;

/// <summary>게스트 이전 사전 확인.</summary>
public sealed partial class ProxmoxApiClient
{
    private static readonly Versioning.PveApiVersion CtMigrationCheck = new(9, 0);

    /// <summary>이전 조건을 읽는다. 사전 확인이 없는 서버(CT 는 9.0 전)면 null.</summary>
    [Versioning.PveApi("GET", "/nodes/{node}/qemu/{vmid}/migrate")]
    [Versioning.PveApi("GET", "/nodes/{node}/lxc/{vmid}/migrate", Since = "9.0")]
    public async Task<MigrationCheck?> GetMigrationCheckAsync(string node, ResourceKind kind, int vmid,
        CancellationToken ct = default)
    {
        if (kind == ResourceKind.Lxc && !await SupportsAsync(CtMigrationCheck, ct).ConfigureAwait(false))
            return null;

        try
        {
            var data = await GetJsonAsync($"nodes/{Escape(node)}/{kind.ApiSegment()}/{vmid}/migrate", ct)
                .ConfigureAwait(false);
            return data.ValueKind == JsonValueKind.Object ? MigrationCheck.Parse(data) : null;
        }
        catch (ProxmoxApiException ex) when (ex.StatusCode == 501)
        {
            return null; // 이 게스트의 노드가 더 옛 버전이다
        }
    }
}
