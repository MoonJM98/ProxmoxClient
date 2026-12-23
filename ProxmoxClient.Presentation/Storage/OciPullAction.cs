using ProxmoxClient.Core.Api;
using ProxmoxClient.Core.Api.Domains;
using ProxmoxClient.Presentation.Shared;
using static ProxmoxClient.Presentation.Shared.ActionHelpers;
using static ProxmoxClient.Presentation.Shared.FormHelpers;

namespace ProxmoxClient.Presentation.Storage;

/// <summary>
///     OCI 이미지를 CT 템플릿으로 받기(9.0+) — 저장소(예: docker.io/library/alpine)를 적고 태그를 목록에서 고른다.
/// </summary>
internal static class OciPullAction
{
    public static TableAction Create(ProxmoxApiClient api, string node, string storage)
    {
        return new TableAction
        {
            LabelKey = "OciPull_Action", IconKey = "IconDownload",
            Requires = api.Storage.Feature(nameof(StorageApi.OciPullAsync)),
            Run = (_, owner) => SubmitTaskAsync(api, owner, UiText.T("OciPull_Action"),
            [
                new FormField { Key = "repository", LabelKey = "OciPull_Repository", Required = true, Trim = true,
                    Hint = UiText.T("OciPull_RepositoryHint"),
                    Check = text => text.Contains('@') ? UiText.T("St_OciDigest") : null },
                new FormField { Key = "tag", LabelKey = "OciPull_Tag", Trim = true, Hint = UiText.T("OciPull_TagHint"),
                    Suggest = values => TagsAsync(api, node, values) },
                new FormField { Key = "filename", LabelKey = "OciPull_FileName", Trim = true,
                    Hint = UiText.T("OciPull_FileNameHint") }
            ], values => api.Storage.OciPullAsync(node, storage, Reference(values["repository"], values["tag"]), values["filename"]),
                "OciPull_Done")
        };
    }

    /// <summary>보낼 이름:태그 — 태그 칸이 비면 이름에 붙여 넣은 태그를, 그것도 없으면 latest.</summary>
    internal static string Reference(string image, string tag)
    {
        var (name, pasted) = Split(image);
        return $"{name}:{(tag.Length > 0 ? tag : pasted.Length > 0 ? pasted : "latest")}";
    }

    /// <summary>마지막 '/' 앞의 ':' 는 태그가 아니라 서버의 포트다(localhost:5000/app).</summary>
    private static (string Name, string Tag) Split(string image)
    {
        var colon = image.IndexOf(':', image.LastIndexOf('/') + 1);
        return colon < 0 ? (image, string.Empty) : (image[..colon], image[(colon + 1)..]);
    }

    private static async Task<IReadOnlyList<(string, string)>> TagsAsync(ProxmoxApiClient api, string node,
        IReadOnlyDictionary<string, string> values)
    {
        var repository = values.TryGetValue("repository", out var r) ? r.Trim() : string.Empty;
        if (repository.Length == 0)
            throw new InvalidOperationException(UiText.T("StorageScan_NeedField", UiText.T("OciPull_Repository")));

        return (await api.Storage.OciTagsAsync(node, Split(repository).Name)).Select(tag => (tag, string.Empty)).ToList();
    }
}
