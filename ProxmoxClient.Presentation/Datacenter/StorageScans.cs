using ProxmoxClient.Core.Api;
using ProxmoxClient.Presentation.Shared;
using static ProxmoxClient.Presentation.Shared.FormHelpers;
using Row = System.Collections.Generic.IReadOnlyDictionary<string, string>;

namespace ProxmoxClient.Presentation.Datacenter;

/// <summary>
///     저장소 추가 창의 찾아보기(웹 UI 의 scan 목록) — 유형·칸마다 서버에 물어볼 요청과, 결과에서 값·설명으로 쓸 열.
///     앞 칸(서버 주소·계정·볼륨 그룹)이 비어 있으면 먼저 채우라고 알린다.
/// </summary>
internal static class StorageScans
{
    /// <summary>찾아볼 노드 칸 — 화면 전용이라 서버로 보내지 않는다.</summary>
    public const string NodeKey = "scan-node";

    private delegate Task<IReadOnlyList<Row>> Scan(ProxmoxApiClient api, string node, Func<string, string> value);

    private sealed record Scanner(Scan Run, string ValueColumn, Func<Row, string> Description, params string[] Needs);

    private static readonly Scanner VolumeGroups = new((api, node, _) => api.Storage.ScanLvmAsync(node), "vg",
        row => string.Join(" · ", new[] { Size("Table_Size", row, "size"), Size("St_Free", row, "free") }.Where(text => text.Length > 0)));

    private static readonly Scanner Targets = new((api, node, v) => api.Storage.ScanIscsiAsync(node, v("portal")),
        "target", row => Value(row, "portal"), "portal");

    private static readonly Dictionary<(string Type, string Key), Scanner> Scanners = new()
    {
        [("nfs", "export")] = new Scanner((api, _, v) => api.Storage.ScanNfsAsync(v("server")),
            "path", row => Value(row, "options"), "server"),
        [("cifs", "share")] = new Scanner(
            (api, _, v) => api.Storage.ScanCifsAsync(v("server"), v("username"), v("password"), v("domain")),
            "share", row => Value(row, "description"), "server"),
        [("pbs", "datastore")] = new Scanner(
            (api, _, v) => api.Storage.ScanPbsAsync(v("server"), v("username"), v("password"), v("fingerprint"),
                v("port")),
            "store", row => Value(row, "comment"), "server", "username", "password"),
        [("iscsi", "target")] = Targets,
        [("zfs", "target")] = Targets,
        [("lvm", "vgname")] = VolumeGroups,
        [("lvmthin", "vgname")] = VolumeGroups,
        [("lvmthin", "thinpool")] = new Scanner((api, node, v) => api.Storage.ScanLvmThinAsync(node, v("vgname")),
            "lv", row => Size("Table_Size", row, "lv_size"), "vgname"),
        [("zfspool", "pool")] = new Scanner((api, node, _) => api.Storage.ScanZfsAsync(node), "pool", row => Size("St_Free", row, "size"))
    };

    /// <summary>이 칸을 서버에서 찾아볼 수 있으면 그 함수(없으면 null — 그냥 입력 칸).</summary>
    public static Func<IReadOnlyDictionary<string, string>, Task<IReadOnlyList<(string, string)>>>? For(
        ProxmoxApiClient api, StorageType type, IReadOnlyList<StorageField> fields, string key)
    {
        if (!Scanners.TryGetValue((type.Type, key), out var scanner)) return null;

        return async values =>
        {
            if (scanner.Needs.FirstOrDefault(k => Value(values, k).Length == 0) is { } missing)
            {
                var label = fields.FirstOrDefault(f => f.Field.Key == missing)?.Field.LabelKey ?? missing;
                throw new InvalidOperationException(UiText.T("StorageScan_NeedField", UiText.T(label)));
            }

            var node = Value(values, NodeKey);
            try
            {
                return (await scanner.Run(api, node.Length > 0 ? node : "localhost", k => Value(values, k)))
                    .Select(r => (Value(r, scanner.ValueColumn), scanner.Description(r)))
                    .Where(r => r.Item1.Length > 0)
                    .DistinctBy(r => r.Item1, StringComparer.Ordinal)
                    .ToList();
            }
            catch (ProxmoxApiException ex) when (ex.ReasonPhrase is { } reason)
            {
                throw new InvalidOperationException(node.Length > 0 ? $"{node} — {reason}" : reason, ex);
            }
        };
    }

    /// <summary>
    ///     볼륨 그룹·풀·대상을 찾아볼 노드 — 노드마다 다른 유형이고 켜진 노드가 둘 이상일 때만. 노드 목록을 볼 권한이 없으면
    ///     칸 없이 접속한 노드에서 찾는다.
    /// </summary>
    public static async Task<FormField?> NodeFieldAsync(ProxmoxApiClient api, StorageType type)
    {
        if (type.Type is not ("lvm" or "lvmthin" or "zfspool" or "iscsi" or "zfs")) return null;

        try
        {
            var nodes = (await api.Cluster.StatusAsync()).Where(r => Value(r, "type") == "node" && Value(r, "online") == "1").ToList();
            return NodeField(type, nodes.Where(r => Value(r, "local") == "1").Select(r => Value(r, "name")).FirstOrDefault(),
                nodes.Select(r => Value(r, "name")).Order(StringComparer.OrdinalIgnoreCase).ToList());
        }
        catch (ProxmoxApiException ex)
        {
            PresentationLog.Warn($"[저장소] 노드 목록 읽기 실패: {ex.Message}");
            return null;
        }
    }

    /// <param name="here">접속한 노드 — 기본으로 찾아볼 곳.</param>
    internal static FormField? NodeField(StorageType type, string? here, IReadOnlyList<string> nodes)
    {
        if (here is null || nodes.Count < 2) return null;

        var isShared = type.Type is "iscsi" or "zfs";
        return new FormField
        {
            Key = NodeKey, LabelKey = "St_ScanNode", Kind = FormFieldKind.Choice,
            Choices = [(here, UiText.T("St_ScanHere", here)), ..nodes.Where(n => n != here).Select(n => (n, n))], Initial = here,
            Hint = isShared ? null : UiText.T("St_ScanNodeHint"),
            // 그 노드에만 있는 저장소라 쓸 노드도 함께 정한다 — 다른 노드에서 오류로 뜨지 않게
            FillOthers = isShared
                ? null
                : values => Value(values, "shared") == "1" || Value(values, "nodes").Contains(',')
                    ? NoValues
                    : new Dictionary<string, string> { ["nodes"] = Value(values, NodeKey) }
        };
    }

    /// <summary>쓸 노드를 고르면 찾아볼 노드(<paramref name="scan" />)도 그 가운데서 — 쓰지 않을 노드에서 찾은 것을 고르지 않게.</summary>
    public static IReadOnlyDictionary<string, string> FollowNodes(FormField scan, IReadOnlyDictionary<string, string> values)
    {
        var nodes = Value(values, "nodes").Split(',').Where(node => scan.Choices!.Any(c => c.Value == node)).ToList();
        return nodes.Count == 0 || nodes.Contains(Value(values, NodeKey))
            ? NoValues
            : new Dictionary<string, string> { [NodeKey] = nodes[0] };
    }

    private static readonly IReadOnlyDictionary<string, string> NoValues = new Dictionary<string, string>();

    private static string Size(string labelKey, Row row, string key)
    {
        return Value(row, key) is { Length: > 0 } bytes ? $"{UiText.T(labelKey)} {TableFormats.Bytes(bytes)}" : string.Empty;
    }
}
