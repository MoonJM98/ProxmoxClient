using ProxmoxClient.Core.Api;
using ProxmoxClient.Core.Api.Domains;
using ProxmoxClient.Presentation.Shared;
using static ProxmoxClient.Presentation.Shared.ActionHelpers;
using static ProxmoxClient.Presentation.Shared.FormHelpers;

namespace ProxmoxClient.Presentation.Storage;

/// <summary>URL 에서 받기 — 서버가 주소의 파일을 저장소로 바로 받는다. [조회]로 이름·크기·종류를 먼저 볼 수 있다.</summary>
internal static class DownloadUrlAction
{
    private static readonly IReadOnlyList<(string Value, string Label)> Compressions =
        [("", "St_NoCompression"), ("gz", "GZIP (.gz)"), ("lzo", "LZO (.lzo)"), ("zst", "ZSTD (.zst)"), ("bz2", "BZIP2 (.bz2)")];

    public static TableAction Create(ProxmoxApiClient api, string node, string storage, string content)
    {
        var target = api.Storage.Feature(nameof(StorageApi.DownloadUrlAsync));
        return new TableAction
        {
            LabelKey = "StorageDownload_Button", IconKey = "IconDownload",
            Run = (_, owner) => SubmitTaskAsync(api, owner, UiText.T("StorageDownload_Button"),
                Fields(api, node, content, target.Accepts("compression")),
                values => api.Storage.DownloadUrlAsync(node, storage, Form(content, values)), "StorageDownload_Done", target: target)
        };
    }

    private static List<FormField> Fields(ProxmoxApiClient api, string node, string content, bool canUnpack)
    {
        var canAsk = api.Storage.Feature(nameof(StorageApi.QueryUrlMetadataAsync)).IsAvailable;
        var fields = new List<FormField>
        {
            new()
            {
                Key = "url", LabelKey = "StorageDownload_Url", Required = true, Hint = canAsk ? UiText.T("St_UrlHint") : null,
                Check = url => url.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
                               || url.StartsWith("https://", StringComparison.OrdinalIgnoreCase) ? null : UiText.T("StorageDownload_UrlInvalid"),
                Lookup = canAsk ? new FormLookup("St_QueryUrl", values => AskAsync(api, node, content, canUnpack, values)) : null
            },
            TransferFields.Name(api, content),
            TransferFields.Checksum(),
            new()
            {
                Key = "verify-certificates", LabelKey = "St_VerifyCertificate", Kind = FormFieldKind.Bool, Initial = "1",
                Advanced = true, Hint = UiText.T("St_VerifyCertificateHint")
            }
        };
        if (content == "iso")
            fields.Add(new FormField
            {
                Key = "compression", LabelKey = "St_Decompress", Kind = FormFieldKind.Choice, Choices = Compressions, Advanced = true
            });
        return fields;
    }

    /// <summary>보낼 값 — 체크섬은 방식을 붙이고, 인증서 확인은 끌 때만 보낸다.</summary>
    internal static Dictionary<string, string> Form(string content, IReadOnlyDictionary<string, string> values)
    {
        var form = NonEmpty(values);
        form["content"] = content;
        if (Value(values, "verify-certificates") != "0") form.Remove("verify-certificates");
        if (form.TryGetValue("checksum", out var checksum)) form["checksum-algorithm"] = TransferFields.Algorithm(checksum) ?? string.Empty;
        return form;
    }

    private static async Task<LookupAnswer> AskAsync(ProxmoxApiClient api, string node, string content, bool canUnpack,
        IReadOnlyDictionary<string, string> values)
    {
        try
        {
            var found = await api.Storage.QueryUrlMetadataAsync(node, values["url"], values["verify-certificates"] != "0");
            return Answer(found, content, canUnpack);
        }
        catch (ProxmoxApiException ex) when (ex.ReasonPhrase is { } reason)
        {
            var problem = UiText.T("St_UrlFailed", reason);
            var isCertificate = reason.Contains("certificate", StringComparison.OrdinalIgnoreCase);
            throw new InvalidOperationException(isCertificate ? $"{problem}\n{UiText.T("St_CertificateHelp")}" : problem, ex);
        }
    }

    /// <summary>조회 결과 — 이름을 채우고 크기와 종류를 보인다. 압축된 ISO 는 풀어서 받는다.</summary>
    internal static LookupAnswer Answer(IReadOnlyDictionary<string, string> found, string content, bool canUnpack)
    {
        var type = Value(found, "mimetype");
        if (type == "text/html") return new LookupAnswer(UiText.T("St_UrlIsWebPage"), new Dictionary<string, string>(), true);

        var size = Value(found, "size") is { Length: > 0 } bytes ? TableFormats.Bytes(bytes) : UiText.T("St_UnknownSize");
        var note = type.Length > 0 ? $"{size} · {type}" : size;
        var name = TransferFields.SafeName(Value(found, "filename"));
        if (name.Length == 0) return new LookupAnswer(note, new Dictionary<string, string>());

        var fill = new Dictionary<string, string> { ["filename"] = name, ["compression"] = string.Empty };
        var packed = Compressions.FirstOrDefault(c => c.Value.Length > 0 && name.EndsWith("." + c.Value, StringComparison.OrdinalIgnoreCase));
        if (content != "iso" || !canUnpack || packed.Value is null) return new LookupAnswer(note, fill);

        fill["filename"] = name[..^(packed.Value.Length + 1)];
        fill["compression"] = packed.Value;
        return new LookupAnswer($"{note} · {UiText.T("St_WillDecompress")}", fill);
    }
}
