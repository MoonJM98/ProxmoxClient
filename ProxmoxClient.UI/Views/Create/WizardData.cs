using System.Diagnostics;
using ProxmoxClient.UI.Views.Guest.Hardware;
using ProxmoxClient.UI.Localization;
using ProxmoxClient.UI.Services;
using ProxmoxClient.UI.Views.Shared;
using ProxmoxClient.Core.Api;
using ProxmoxClient.Core.Api.Domains;
using ProxmoxClient.Core.Models;

namespace ProxmoxClient.UI.Views.Create;

/// <summary>
///     만들기 마법사가 고를 목록 — 노드마다 다르다(저장소·ISO·템플릿·브리지). 노드를 바꾸면 다시 읽는다.
///     목록 하나를 못 읽어도(권한 등) 나머지로 마법사는 열린다.
/// </summary>
internal sealed class WizardData(ServerSession session, string node)
{
    private static readonly string[] FileContents = ["iso", "vztmpl"];

    private IReadOnlyDictionary<string, WizardFiles> _files = new Dictionary<string, WizardFiles>();
    private string? _usedId;

    public string NextId { get; private set; } = string.Empty;
    public IReadOnlyList<StorageInfo> ImageStorages { get; private init; } = [];

    /// <summary>새 디스크를 만들 수 없어 <see cref="ImageStorages" /> 에서 뺀 저장소 안내.</summary>
    public string? ImageStorageHint { get; private init; }

    public IReadOnlyList<StorageInfo> RootStorages { get; private init; } = [];

    /// <summary>ISO·CT 템플릿 파일 목록을 아직 읽는 중.</summary>
    public bool ContentPending => _files.Count == 0;

    /// <summary>ISO·CT 템플릿 파일 목록을 읽었다.</summary>
    public event Action? ContentLoaded;

    public IReadOnlyList<(string Value, string Label)> Bridges { get; private init; } = [];
    public IReadOnlyList<(string Value, string Label)> Pools { get; private init; } = [];
    public IReadOnlyList<(string Value, string Label)> CpuModels { get; private init; } = [];
    public int HostCpus { get; private init; }
    public int HostSockets { get; private init; }
    public long HostMemoryMiB { get; private init; }

    /// <summary>목록 하나를 기다리는 한도 — 응답 없는 저장소(끊긴 NFS 등) 하나가 마법사 전체를 붙잡지 않게.</summary>
    private static readonly TimeSpan ListTimeout = TimeSpan.FromSeconds(15);

    /// <summary>파일 목록 한도 — 뒤에서 읽으므로 화면을 막지 않는다. 응답 없는 저장소는 이만큼 뒤 빈 목록.</summary>
    private static readonly TimeSpan ContentTimeout = TimeSpan.FromSeconds(30);

    /// <summary>만들 수 있는(켜진) 노드 — 첫 노드가 기본값이다. 보던 노드를 맨 앞에, 나머지는 여유 메모리가 큰 순서.</summary>
    public static async Task<IReadOnlyList<(string Value, string Label)>> NodesAsync(ProxmoxApiClient api, string? preferred)
    {
        var nodes = (await api.GetNodesAsync()).Where(n => n.IsOnline)
            .Select(n => (n.Node, Free: n.MaxMemBytes - n.MemBytes))
            .OrderByDescending(n => n.Node == preferred).ThenByDescending(n => n.Free).ThenBy(n => n.Node, StringComparer.OrdinalIgnoreCase)
            .Select(n => (n.Node, n.Free > 0 ? Loc.T("Guest2_NodeFree", n.Node, Format.Bytes(n.Free)) : n.Node)) // 권한이 없으면 사용량을 모른다
            .ToList();
        return nodes.Count > 0 ? nodes : throw new InvalidOperationException(Loc.T("Wz_NoOnlineNode"));
    }

    /// <summary>
    ///     목록을 한꺼번에(동시에) 읽는다 — 하나씩 읽으면 요청 수 × 왕복 시간만큼 빈 화면으로 기다린다.
    ///     ISO·템플릿 파일 목록은 저장소마다 디스크를 훑어 가장 느리므로 기다리지 않고 뒤에서 채운다(<see cref="ContentLoaded" />).
    /// </summary>
    public static async Task<WizardData> LoadAsync(ServerSession session, string node)
    {
        var api = session.Api;
        using var cts = new CancellationTokenSource(ListTimeout);
        var ct = cts.Token;
        var host = TryAsync<PveNodeStatus?>(async () => await api.GetNodeStatusAsync(node, ct), null);
        var nextId = TryAsync<int?>(() => api.GetNextVmIdAsync(ct), null);
        var images = TryAsync(() => StorageInfo.LoadAsync(api, node, "images", ct), []);
        var roots = TryAsync(() => StorageInfo.LoadAsync(api, node, "rootdir", ct), []);
        var bridges = TryAsync(() => BridgeChoices.LoadAsync(api, node, ct), []);
        var pools = TryAsync(() => api.Pools.ListAsync(ct), []);
        var cpus = TryAsync(() => api.Guests.CpuModelsAsync(node, null, ct), []);
        await Task.WhenAll(host, nextId, images, roots, bridges, pools, cpus);

        var data = new WizardData(session, node)
        {
            NextId = nextId.Result?.ToString() ?? string.Empty,
            ImageStorages = images.Result.Where(s => !s.IsExistingOnly).ToList(),
            ImageStorageHint = PlaceChoices.NewVolumeHint(images.Result),
            RootStorages = roots.Result,
            Bridges = bridges.Result,
            Pools = pools.Result.Select(r => FormHelpers.Value(r, "poolid")).Where(p => p.Length > 0).Select(p => (p, p)).ToList(),
            CpuModels = cpus.Result.Select(r => FormHelpers.Value(r, "name")).Where(n => n.Length > 0)
                .OrderBy(n => n, StringComparer.OrdinalIgnoreCase).Select(n => (n, n)).ToList(),
            HostCpus = host.Result?.CpuCores ?? 0,
            HostSockets = Math.Max(host.Result?.CpuSockets ?? 1, 1),
            HostMemoryMiB = (host.Result?.MemTotalBytes ?? 0) / (1024 * 1024)
        };
        _ = data.LoadContentAsync();
        return data;
    }

    /// <summary>ISO·CT 템플릿 파일 목록을 (다시) 읽는다.</summary>
    public async Task LoadContentAsync()
    {
        using var cts = new CancellationTokenSource(ContentTimeout);
        var files = await Task.WhenAll(FileContents.Select(content => FilesAsync(content, cts.Token)));
        _files = files.ToDictionary(f => f.Content);
        ContentLoaded?.Invoke();
    }

    /// <summary>이 노드의 모든 저장소에 있는 ISO("iso")·CT 템플릿("vztmpl") — 볼륨 ID 와 크기.</summary>
    public IReadOnlyList<(string Value, string Label)> Files(string content)
    {
        return _files.TryGetValue(content, out var files) ? files.Items : [];
    }

    public bool HasFile(string content, string volid) => Files(content).Any(file => file.Value == volid);

    /// <summary>만들면서 HA 에 넣을 수 있는가.</summary>
    public bool CanAddToHa => session.Permissions.CanSysConsole && session.Api.Guests.Feature(nameof(GuestsApi.CreateAsync), "ha-managed").IsAvailable;

    /// <summary>그 파일을 담는 저장소와, 저장소마다 받거나 올리는 작업. 권한이 없으면 비어 있다.</summary>
    public IEnumerable<(string Storage, IEnumerable<TableAction> Actions)> Downloads(string content)
    {
        if (!session.Permissions.Has("Datastore.AllocateTemplate") || !_files.TryGetValue(content, out var files)) return [];

        return files.Storages.Zip(PlaceChoices.Of(files.Storages), (storage, choice) => (choice.Label,
            StorageTabs.DownloadActions(session.Api, node, storage.Id, content, session.Permissions).Where(a => a.Requires is not { IsAvailable: false })));
    }

    /// <summary>번호가 비어 있는지 서버에 묻는다 — 답은 <see cref="IdProblem" /> 이 쓴다.</summary>
    public async Task CheckIdAsync(string id)
    {
        _usedId = null;
        if (!IsId(id) || await session.Api.IsVmIdFreeAsync(int.Parse(id))) return;

        _usedId = id;
        NextId = $"{await session.Api.GetNextVmIdAsync()}";
    }

    public string? IdProblem(string id)
    {
        if (!IsId(id)) return Loc.T("CreateGuest_VmidMin", 100);
        return id == _usedId ? Loc.T("Guest2_VmIdInUse", id, NextId) : null;
    }

    private static bool IsId(string id) => int.TryParse(id, out var number) && number >= 100;

    public IReadOnlyList<(string Value, string Label)> FormatChoices(string storage)
    {
        return ImageStorages.FirstOrDefault(s => s.Id == storage)?.FormatChoices() ?? [];
    }

    /// <summary>요청에 적을 디스크 형식 — 저장소와 고른 형식(고르지 않았으면 빈 글)으로 정한다.</summary>
    public string FormatOf(string storage, string chosen)
    {
        return ImageStorages.FirstOrDefault(s => s.Id == storage)?.FormatToSend(chosen) ?? string.Empty;
    }

    private static async Task<T> TryAsync<T>(Func<Task<T>> load, T fallback)
    {
        try
        {
            return await load();
        }
        catch (Exception ex) when (ex is ProxmoxApiException or OperationCanceledException)
        {
            Trace.TraceWarning($"[만들기] 목록 조회 실패(나머지로 연다): {ex.Message}");
            return fallback;
        }
    }

    private async Task<WizardFiles> FilesAsync(string content, CancellationToken ct)
    {
        var storages = await TryAsync(() => StorageInfo.LoadAsync(session.Api, node, content, ct), []);
        var lists = await Task.WhenAll(storages.Select(storage =>
            TryAsync(() => session.Api.GetStorageContentAsync(node, storage.Id, content, ct), [])));
        return new WizardFiles(content, storages, PlaceChoices.OfFiles(lists.SelectMany(files => files)));
    }

    /// <summary>
    ///     만들기 요청을 보내고 작업이 끝날 때까지 기다린다 — 작업이 실패하면 예외(마법사 창은 열린 채 상태 줄에 남는다).
    /// </summary>
    public static async Task<PveResource> CreateAsync(ProxmoxApiClient api, string node, ResourceKind kind,
        IReadOnlyDictionary<string, string> values, string name)
    {
        var upid = await api.Guests.CreateAsync(node, kind, values);
        var status = upid.Length == 0 ? "OK" : (await AppUi.Current.WaitTaskAsync(api, upid)).Status;
        // "WARNINGS: n" 은 끝까지 성공한 작업이다(게스트는 만들어졌다)
        if (status != "OK" && !status.StartsWith("WARNINGS", StringComparison.Ordinal))
            throw new InvalidOperationException(status);

        var id = values["vmid"];
        return new PveResource
        {
            Id = $"{kind.ApiSegment()}/{id}", Kind = kind, VmId = int.Parse(id), Node = node,
            Name = name.Length > 0 ? name : $"{kind.Label()}-{id}", Status = values.ContainsKey("start") ? "running" : "stopped"
        };
    }

    private sealed record WizardFiles(string Content, IReadOnlyList<StorageInfo> Storages, IReadOnlyList<(string Value, string Label)> Items);
}
