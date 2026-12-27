using System.Globalization;
using System.Text.Json;
using ProxmoxClient.Core.Models;

namespace ProxmoxClient.Core.Api;

/// <summary>노드 — 목록·상태·설정 묶음·시스템 로그.</summary>
public sealed partial class ProxmoxApiClient
{
    /// <summary>Lists all nodes (GET /nodes).</summary>
    [Versioning.PveApi("GET", "/nodes")]
    public Task<IReadOnlyList<PveNode>> GetNodesAsync(CancellationToken ct = default)
    {
        return GetListAsync<PveNode, NodeDto>(
            "nodes",
            dto => new PveNode
            {
                Node = dto.Node ?? string.Empty,
                Status = dto.Status ?? "unknown",
                CpuUsagePercent = (dto.Cpu ?? 0) * 100.0,
                CpuCount = (int)(dto.MaxCpu ?? 0),
                MemBytes = dto.Mem ?? 0,
                MaxMemBytes = dto.MaxMem ?? 0,
                DiskBytes = dto.Disk ?? 0,
                MaxDiskBytes = dto.MaxDisk ?? 0,
                UptimeSeconds = dto.Uptime ?? 0,
                Level = dto.Level
            },
            ct);
    }
    /// <summary>Gets detailed runtime status for one node (GET /nodes/{node}/status).</summary>
    [Versioning.PveApi("GET", "/nodes/{node}/status")]
    public async Task<PveNodeStatus> GetNodeStatusAsync(string node, CancellationToken ct = default)
    {
        var data = await GetJsonAsync($"nodes/{Escape(node)}/status", ct).ConfigureAwait(false);

        return new PveNodeStatus
        {
            Node = node,
            CpuUsagePercent = GetDouble(data, "cpu") * 100.0,
            IoWaitPercent = GetDoubleOrNull(data, "wait") * 100.0,
            CpuCores = TryObject(data, "cpuinfo", out var cpuInfo) ? GetInt(cpuInfo, "cpus") : 0,
            CpuSockets = TryObject(data, "cpuinfo", out cpuInfo) ? GetInt(cpuInfo, "sockets") : 0,
            CpuModel = TryObject(data, "cpuinfo", out cpuInfo) ? GetString(cpuInfo, "model") : string.Empty,
            KernelVersion = TryObject(data, "current-kernel", out var kernel)
                ? GetString(kernel, "release")
                : GetString(data, "kversion"),
            Machine = TryObject(data, "current-kernel", out kernel) ? GetString(kernel, "machine") : string.Empty,
            // "pve-manager/9.0.10/3b4e1f5d8c9a"
            PveVersion = GetString(data, "pveversion").Split('/').ElementAtOrDefault(1) ?? string.Empty,
            BootMode = TryObject(data, "boot-info", out var boot) ? GetString(boot, "mode") : string.Empty,
            SecureBoot = TryObject(data, "boot-info", out boot) && GetInt(boot, "secureboot") == 1,
            KsmSharedBytes = TryObject(data, "ksm", out var ksm) ? GetLong(ksm, "shared") : 0,
            UptimeSeconds = GetLong(data, "uptime"),
            // loadavg: ["0.12","0.34","0.56"] = 1·5·15분 평균
            LoadAverage1 = ParseLoadAverage(data, 0),
            LoadAverage5 = ParseLoadAverage(data, 1),
            LoadAverage15 = ParseLoadAverage(data, 2),
            MemUsedBytes = TryObject(data, "memory", out var mem) ? GetLong(mem, "used") : 0,
            MemTotalBytes = TryObject(data, "memory", out mem) ? GetLong(mem, "total") : 0,
            SwapUsedBytes = TryObject(data, "swap", out var swap) ? GetLong(swap, "used") : 0,
            SwapTotalBytes = TryObject(data, "swap", out swap) ? GetLong(swap, "total") : 0,
            RootFsTotalBytes = TryObject(data, "rootfs", out var rootFs) ? GetLong(rootFs, "total") : 0,
            RootFsUsedBytes = TryObject(data, "rootfs", out rootFs) ? GetLong(rootFs, "used") : 0,
            RootFsAvailableBytes = TryObject(data, "rootfs", out rootFs) ? GetLong(rootFs, "avail") : 0
        };
    }
    /// <summary>
    ///     노드의 설정 묶음을 문자열 맵으로 읽는다(DNS·시간·노트 등).
    ///     게스트 설정과 같은 모양이라 화면에서 같은 편집 흐름을 쓸 수 있다.
    /// </summary>
    /// <param name="section">nodes/{node} 아래 경로. 예: "dns", "time", "config".</param>
    [Versioning.PveApi("GET", "/nodes/{node}/dns")]
    [Versioning.PveApi("GET", "/nodes/{node}/time")]
    public Task<IReadOnlyDictionary<string, string>> GetNodeSectionAsync(
        string node, string section, CancellationToken ct = default)
    {
        return GetObjectAsync($"nodes/{Escape(node)}/{section}", ct);
    }
    /// <summary>바뀐 항목만 노드 설정에 적용한다(PUT nodes/{node}/{section}).</summary>
    [Versioning.PveApi("PUT", "/nodes/{node}/dns")]
    [Versioning.PveApi("PUT", "/nodes/{node}/time")]
    public Task<string> UpdateNodeSectionAsync(
        string node, string section, IReadOnlyDictionary<string, string> changes, CancellationToken ct = default)
    {
        return SendWriteAsync(HttpMethod.Put, $"nodes/{Escape(node)}/{section}", changes, ct);
    }
    /// <summary>
    ///     노드 시스템 로그의 마지막 <paramref name="lines" /> 줄 (GET nodes/{node}/journal) — 최신 줄이 뒤에 온다.
    ///     syslog 는 가장 오래된 줄부터 주므로 쓰지 않는다. 응답의 첫 줄과 끝 줄은 이어 읽기용 커서다.
    /// </summary>
    [Versioning.PveApi("GET", "/nodes/{node}/journal")]
    public async Task<IReadOnlyList<string>> GetNodeSyslogAsync(
        string node, int lines = 200, CancellationToken ct = default)
    {
        var data = await GetJsonAsync($"nodes/{Escape(node)}/journal?lastentries={lines}", ct).ConfigureAwait(false);
        return data.ValueKind == JsonValueKind.Array
            ? data.EnumerateArray().Skip(1).SkipLast(1).Select(line => line.ToString()).ToList()
            : [];
    }

    /// <summary>저널을 심각도·유닛으로 거르고 줄마다 심각도를 주는 서버인지. 버전을 모르면 아니라고 본다 — 옛 서버는 요청을 거절한다.</summary>
    public bool FiltersJournal => _serverVersion is { } v && v >= Versioning.PveApiVersion.Parse("9.3");

    /// <summary>노드 시스템 저널의 일부 — 최신 줄이 뒤에 온다.</summary>
    [Versioning.PveApi("GET", "/nodes/{node}/journal")]
    public async Task<JournalPage> GetNodeJournalAsync(string node, JournalQuery query, CancellationToken ct = default)
    {
        var structured = FiltersJournal;
        var data = await GetJsonAsync($"nodes/{Escape(node)}/journal?{query.ToQueryString(structured)}", ct).ConfigureAwait(false);
        return data.ValueKind != JsonValueKind.Array ? new JournalPage([], null, null, [])
            : structured ? StructuredJournal(data)
            : PlainJournal(data);
    }

    /// <summary>글자 줄 — 첫 줄과 끝 줄은 커서("s=…;i=…")다.</summary>
    private static JournalPage PlainJournal(JsonElement data)
    {
        var lines = data.EnumerateArray().SelectMany(line => line.ToString().ReplaceLineEndings("\n").Split('\n')).ToList();
        var cursors = lines.Where(IsCursor).ToList();
        return new JournalPage(lines.Where(line => !IsCursor(line)).Select(line => new JournalEntry(line)).ToList(),
            cursors.FirstOrDefault(), cursors.LastOrDefault(), []);

        static bool IsCursor(string line) => line.StartsWith("s=", StringComparison.Ordinal);
    }

    /// <summary>나눈 값 — 기록은 t(마이크로초)·id·pid·msg·p, 나머지(커서·유닛 목록·재부팅)는 ty 로 가른다.</summary>
    private static JournalPage StructuredJournal(JsonElement data)
    {
        string? first = null, last = null;
        IReadOnlyList<string> units = [];
        var entries = new List<JournalEntry>();
        foreach (var line in data.EnumerateArray())
            switch (Text(line, "ty"))
            {
                case "cursor":
                    last = Text(line, "c");
                    first ??= last;
                    break;
                case "units" when line.TryGetProperty("names", out var names):
                    units = names.EnumerateArray().Select(name => name.ToString()).ToList();
                    break;
                case "reboot":
                    entries.Add(new JournalEntry($"{Time(line)}-- Reboot --".TrimStart()));
                    break;
                case "":
                    var pid = Text(line, "pid") is { Length: > 0 } number ? $"[{number}]" : string.Empty;
                    int? priority = int.TryParse(Text(line, "p"), out var level) ? level : null;
                    var text = Text(line, "msg").ReplaceLineEndings("\n").Split('\n');
                    entries.Add(new JournalEntry($"{Time(line)}{Text(line, "id")}{pid}: {text[0]}", priority));
                    entries.AddRange(text.Skip(1).Select(more => new JournalEntry("    " + more, priority)));
                    break;
            }

        return new JournalPage(entries, first, last, units);

        static string Text(JsonElement line, string key) => line.TryGetProperty(key, out var value) ? value.ToString() : string.Empty;
        static string Time(JsonElement line) => long.TryParse(Text(line, "t"), out var micros)
            ? DateTimeOffset.FromUnixTimeMilliseconds(micros / 1000).LocalDateTime.ToString("MM-dd HH:mm:ss ", CultureInfo.InvariantCulture)
            : string.Empty;
    }
}
