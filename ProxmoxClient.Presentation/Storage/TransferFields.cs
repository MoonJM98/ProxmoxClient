using System.Text.RegularExpressions;
using ProxmoxClient.Core.Api;
using ProxmoxClient.Core.Api.Versioning;
using ProxmoxClient.Presentation.Shared;

namespace ProxmoxClient.Presentation.Storage;

/// <summary>올리기와 URL 에서 받기가 같이 쓰는 칸 — 서버에 남을 파일 이름과 체크섬.</summary>
public static partial class TransferFields
{
    /// <summary>서버는 확장자가 맞지 않으면 다 받은 뒤에야 거절한다 — 보내기 전에 본다.</summary>
    public static FormField Name(ProxmoxApiClient api, string content, string initial = "")
    {
        return new FormField
        {
            Key = "filename", LabelKey = "StorageDownload_FileName", Required = true, Initial = SafeName(initial),
            Hint = UiText.T("St_FileNameHint"), Check = name => NameProblem(name, Extensions(api, content))
        };
    }

    public static FormField Checksum()
    {
        return new FormField
        {
            Key = "checksum", LabelKey = "StorageDownload_Checksum", Advanced = true, Hint = UiText.T("St_ChecksumHint"),
            Check = text => Algorithm(text) is null ? UiText.T("St_BadChecksum", text.Length) : null
        };
    }

    /// <summary>체크섬의 방식 — 서버가 받는 여섯 방식은 길이가 모두 다르다. 어느 것도 아니면 null.</summary>
    public static string? Algorithm(string checksum)
    {
        if (!checksum.All(Uri.IsHexDigit)) return null;

        return checksum.Length switch
        {
            32 => "md5",
            40 => "sha1",
            56 => "sha224",
            64 => "sha256",
            96 => "sha384",
            128 => "sha512",
            _ => null
        };
    }

    /// <summary>서버가 저장할 이름 — 경로를 떼고, 쓸 수 없는 글자를 _ 로 바꾼다.</summary>
    public static string SafeName(string name)
    {
        return Unsafe().Replace(name[(name.LastIndexOfAny(['/', '\\']) + 1)..], "_");
    }

    /// <summary>가져오기 저장소가 디스크 이미지도 받는 것은 8.4 부터다(8.3 은 OVA 만).</summary>
    public static IReadOnlyList<string> Extensions(ProxmoxApiClient api, string content)
    {
        return content == "import" && !api.Supports(new PveApiVersion(8, 4)) ? [".ova"] : ProxmoxApiClient.UploadExtensions(content);
    }

    internal static string? NameProblem(string name, IReadOnlyList<string> extensions)
    {
        if (ProxmoxApiClient.HasExtension(name, extensions)) return null;

        var problem = UiText.T("St_BadExtension", string.Join(" · ", extensions));
        return extensions.Contains(".qcow2") && name.EndsWith(".img", StringComparison.OrdinalIgnoreCase)
            ? $"{problem} {UiText.T("St_ImgFormat")}"
            : problem;
    }

    [GeneratedRegex("[^a-zA-Z0-9_.-]")]
    private static partial Regex Unsafe();
}
