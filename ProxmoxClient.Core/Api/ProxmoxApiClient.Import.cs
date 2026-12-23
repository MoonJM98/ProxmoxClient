using ProxmoxClient.Core.Models;

namespace ProxmoxClient.Core.Api;

/// <summary>가져오기(ESXi·OVA) 정보.</summary>
public sealed partial class ProxmoxApiClient
{
    private static readonly Versioning.PveApiVersion ImportSince = new(8, 1);

    /// <summary>
    ///     가져올 게스트(볼륨 예: esxi:ha-datacenter/datastore1/vm1/vm1.vmx)의 새 VM 설정·디스크·네트워크·알려진 문제(8.1+).
    /// </summary>
    [Versioning.PveApi("GET", "/nodes/{node}/storage/{storage}/import-metadata", Since = "8.1")]
    public async Task<ImportMetadata> GetImportMetadataAsync(string node, string storage, string volume,
        CancellationToken ct = default)
    {
        if (!await SupportsAsync(ImportSince, ct).ConfigureAwait(false))
            throw new ProxmoxApiException(Localization.Res.T("Api_VersionRequired", ImportSince, ServerVersion));

        var data = await GetJsonAsync($"nodes/{Escape(node)}/storage/{Escape(storage)}/import-metadata"
                                      + $"?volume={Uri.EscapeDataString(volume)}", ct).ConfigureAwait(false);
        return ImportMetadata.Parse(data);
    }
}
