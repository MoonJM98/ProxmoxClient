using ProxmoxClient.Core.Api;
using ProxmoxClient.Presentation.Shared;

namespace ProxmoxClient.Presentation.Guest.Hardware;

/// <summary>저장소 하나 — 남은 공간(모르면 0)과 새 디스크에 쓸 수 있는 형식.</summary>
internal sealed record StorageInfo(string Id, string Type, long FreeBytes)
{
    /// <summary>VM 디스크 형식, 권하는 순서 — qcow2 는 어느 저장소에서나 스냅숏이 된다.</summary>
    private static readonly string[] KnownFormats = ["qcow2", "raw", "vmdk"];

    /// <summary>쓸 수 있는 형식 — 첫 항목이 권하는 형식이다.</summary>
    public required IReadOnlyList<string> Formats { get; init; }

    /// <summary>새 볼륨을 만들지 못하고 이미 있는 볼륨만 붙이는 저장소(iSCSI).</summary>
    public bool IsExistingOnly { get; init; }

    /// <summary>볼륨이 파일로 놓이는 저장소.</summary>
    public bool IsFileBased => Type is "dir" or "nfs" or "cifs" or "glusterfs" or "btrfs";

    /// <summary>그 내용을 담을 수 있는 켜진 저장소, 이름 순.</summary>
    /// <param name="content">images(VM 디스크)·vm-state(VM 메모리 상태)·rootdir·iso …</param>
    /// <param name="target">주면 그 노드와 함께 쓰는 저장소만 — 다른 노드로 복제할 때.</param>
    public static async Task<IReadOnlyList<StorageInfo>> LoadAsync(ProxmoxApiClient api, string node, string content,
        CancellationToken ct = default, string? target = null)
    {
        // 새 서버는 images 를 디스크(vm-vol)와 메모리 상태(vm-state)로 나누어 허용할 수 있다. 목록은 images 로 묻고 나머지 하나만 되는 곳을 뺀다
        var ofVm = content is "images" or "vm-state";
        var rows = await api.Storage.NodeStoragesAsync(node, ofVm ? "images" : content, ct, target);
        var part = content == "images" ? "vm-vol" : content;
        return rows.Where(row => !ofVm || FormHelpers.Value(row, "content").Split(',').Any(c => c == "images" || c == part))
            .Select(From).OrderBy(s => s.Id, StringComparer.Ordinal).ToList();
    }

    /// <summary>GET /nodes/{node}/storage?format=1 의 한 줄.</summary>
    public static StorageInfo From(IReadOnlyDictionary<string, string> row)
    {
        var type = FormHelpers.Value(row, "type");
        // 새 서버는 formats, 옛 서버는 format 에 JSON 으로 준다 — 어느 쪽이든 형식 이름이 따옴표 안에 있다
        var told = FormHelpers.Value(row, "formats") + FormHelpers.Value(row, "format");
        return new StorageInfo(FormHelpers.Value(row, "storage"), type,
            long.TryParse(FormHelpers.Value(row, "avail"), out var free) ? free : 0)
        {
            Formats = told.Length > 0 ? KnownFormats.Where(f => told.Contains($"\"{f}\"")).ToArray()
                : type is "dir" or "nfs" or "cifs" or "glusterfs" ? KnownFormats : ["raw"],
            IsExistingOnly = FormHelpers.Value(row, "select_existing") == "1"
        };
    }

    /// <summary>요청에 적을 형식 — 고르지 않았으면 권하는 형식, 하나뿐인 저장소면 웹 UI 처럼 적지 않는다(빈 글).</summary>
    public string FormatToSend(string chosen)
    {
        return Formats.Count <= 1 ? string.Empty : chosen.Length > 0 ? chosen : Formats[0];
    }

    /// <param name="current">옮길 디스크의 지금 형식 — 이 저장소가 받으면 맨 앞에 둔다.</param>
    public IReadOnlyList<(string Value, string Label)> FormatChoices(string? current = null)
    {
        return Formats.OrderBy(f => f != current).Select(f => (f,
            f == current ? UiText.T("HwEd_FormatKeep", f)
            : f == "qcow2" && Formats.Count > 1 ? UiText.T("Gs_FormatSnapshots", f)
            : f)).ToList();
    }
}
