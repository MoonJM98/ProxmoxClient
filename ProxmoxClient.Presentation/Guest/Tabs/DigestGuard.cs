using ProxmoxClient.Core.Api;
using ProxmoxClient.Presentation.Shared;

namespace ProxmoxClient.Presentation.Guest.Tabs;

/// <summary>digest 로 지키는 쓰기 — 읽은 뒤 다른 곳에서 설정이 바뀌었으면 서버가 거절한다. 표(TableTab)의 작업은 표가 알린다.</summary>
internal static class DigestGuard
{
    /// <summary>
    ///     행(또는 설정)에 든 digest. 없으면 null — 그때는 보내지 않는다.
    ///     digest 를 보내지 않는 앱(<see cref="IAppParts.SendsDigest" />)도 null.
    /// </summary>
    public static string? Of(IReadOnlyDictionary<string, string>? row)
    {
        return AppParts.Current.SendsDigest && row is not null && row.TryGetValue("digest", out var digest)
                                             && digest.Length > 0
            ? digest
            : null;
    }

    /// <summary>표 밖의 쓰기 — 거절되면(<see cref="ProxmoxApiException.IsDigestMismatch" />) 실패 대신 다시 불러왔다는 문구를 돌려준다.</summary>
    public static async Task<string?> RunAsync(Func<Task<string?>> work)
    {
        try
        {
            return await work();
        }
        catch (ProxmoxApiException ex) when (ex.IsDigestMismatch)
        {
            return UiText.T("Digest_Changed");
        }
    }
}
