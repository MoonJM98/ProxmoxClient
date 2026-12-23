using System.Text.Json;
using System.Text.Json.Serialization;
using ProxmoxClient.Core.Models;

namespace ProxmoxClient.Core.Api;

/// <summary>작업(UPID) 목록·상태·완료 대기.</summary>
public sealed partial class ProxmoxApiClient
{
    /// <summary>쓰기 요청이 서버 작업(UPID)을 시작했다 — 앱이 끝까지 지켜보고 결과를 알린다. 요청을 보낸 흐름에서 불린다.</summary>
    public event Action<string>? TaskStarted;

    /// <summary>이 앱이 작업을 멈추려 한다(true) · 멈추지 못했다(false) — 일부러 멈춘 작업은 실패로 알리지 않는다.</summary>
    public event Action<string, bool>? TaskStopping;

    internal void NoteStopping(string upid, bool stopping)
    {
        TaskStopping?.Invoke(upid, stopping);
    }

    /// <summary>쓰기 응답의 data 문자열 — 서버 작업이 시작됐으면(UPID) 알린다.</summary>
    private string WriteResult(JsonDocument doc)
    {
        var data = DataElement(doc);
        var text = data.ValueKind == JsonValueKind.String ? data.GetString() ?? string.Empty : string.Empty;
        if (text.StartsWith("UPID:", StringComparison.Ordinal)) TaskStarted?.Invoke(text);
        return text;
    }

    /// <summary>Lists cluster-wide tasks, newest first (GET /cluster/tasks).</summary>
    [Versioning.PveApi("GET", "/cluster/tasks")]
    public Task<IReadOnlyList<PveTask>> GetClusterTasksAsync(CancellationToken ct = default)
    {
        return GetListAsync<PveTask, TaskDto>("cluster/tasks", MapTask, ct);
    }
    /// <summary>
    ///     Lists tasks on one node (GET /nodes/{node}/tasks?source=all|active&amp;limit=100[&amp;vmid=]).
    ///     source=all 은 실행 중과 끝난 작업을 함께 준다(기본 archive 는 끝난 것만). vmid 를 주면 그 게스트 작업만
    ///     서버가 골라 준다(노드의 최근 100개 안에서만 거르지 않게). Running tasks are reported as "running".
    /// </summary>
    [Versioning.PveApi("GET", "/nodes/{node}/tasks")]
    public Task<IReadOnlyList<PveTask>> GetNodeTasksAsync(string node, bool activeOnly = false, int? vmid = null,
        CancellationToken ct = default)
    {
        var filter = vmid is { } id ? $"&vmid={id}" : string.Empty;
        return GetListAsync<PveTask, TaskDto>(
            $"nodes/{Escape(node)}/tasks?source={(activeOnly ? "active" : "all")}&limit=100{filter}",
            MapTask,
            ct);
    }
    /// <summary>조건에 맞는 노드 작업(최근 것부터)과, 서버에 있는 그런 작업의 전체 개수.</summary>
    [Versioning.PveApi("GET", "/nodes/{node}/tasks")]
    public async Task<(IReadOnlyList<PveTask> Tasks, int Total)> FindNodeTasksAsync(string node, TaskQuery query,
        CancellationToken ct = default)
    {
        using var doc = await GetDocumentAsync($"nodes/{Escape(node)}/tasks?{query.ToQueryString()}", ct)
            .ConfigureAwait(false);
        var data = DataElement(doc);
        IReadOnlyList<PveTask> tasks = data.ValueKind == JsonValueKind.Array
            ? data.Deserialize<List<TaskDto>>(JsonOptions)!.Select(MapTask).ToList()
            : [];
        return (tasks, doc.RootElement.TryGetProperty("total", out var total) && int.TryParse(ToText(total), out var count)
            ? count
            : tasks.Count);
    }
    /// <summary>
    ///     Gets the current status of one task by UPID
    ///     (GET /nodes/{node}/tasks/{upid}/status). The node is parsed from the UPID.
    ///     Terminal tasks report "OK" / "ERROR: ..." (exitstatus); running ones "running".
    /// </summary>
    [Versioning.PveApi("GET", "/nodes/{node}/tasks/{upid}/status")]
    public async Task<PveTask> GetTaskStatusAsync(string upid, CancellationToken ct = default)
    {
        var baseTask = ParseUpid(upid);
        var data = await GetJsonAsync(
            $"nodes/{Escape(baseTask.Node)}/tasks/{Escape(upid)}/status",
            ct).ConfigureAwait(false);

        // Finished tasks expose status "stopped" plus exitstatus ("OK"/"ERROR: ...").
        var status = GetString(data, "exitstatus");
        if (status.Length == 0) status = GetString(data, "status");

        var endTime = GetLong(data, "endtime");
        var startTime = GetLong(data, "starttime"); // 목록과 같은 값 — UPID 로 읽은 값은 예비
        return new PveTask
        {
            Upid = baseTask.Upid,
            Node = baseTask.Node,
            Type = baseTask.Type,
            Id = baseTask.Id,
            User = baseTask.User,
            StartTimeUtc = startTime > 0
                ? DateTimeOffset.FromUnixTimeSeconds(startTime).UtcDateTime
                : baseTask.StartTimeUtc,
            EndTimeUtc = endTime > 0
                ? DateTimeOffset.FromUnixTimeSeconds(endTime).UtcDateTime
                : null,
            Status = status.Length > 0 ? status : "running"
        };
    }
    /// <summary>
    ///     Polls a task (default every 2 s) until it leaves the "running" state and
    ///     returns the final task snapshot. Cancellation stops the wait.
    ///     연결 끊김·시간 초과·5xx 는 <see cref="PollRetryPolicy.Default" /> 대로 다시 묻는다(작업은 서버에서 계속 돈다) —
    ///     2분 넘게 계속 실패하거나 4xx 면 오류를 알린다.
    /// </summary>
    [Versioning.PveApi("GET", "/nodes/{node}/tasks/{upid}/status")]
    public Task<PveTask> WaitTaskAsync(string upid, TimeSpan? pollInterval = null, CancellationToken ct = default)
    {
        return PollRetryPolicy.Default.PollAsync(
            token => GetTaskStatusAsync(upid, token),
            task => !task.IsRunning,
            pollInterval ?? TimeSpan.FromSeconds(2),
            ct);
    }
    private static PveTask MapTask(TaskDto dto)
    {
        var upid = dto.Upid ?? string.Empty;
        var fromUpid = ParseUpid(upid);
        var status = dto.Status;
        if (string.IsNullOrEmpty(status) && dto.ExitStatus is not null)
            status = dto.ExitStatus;
        else if (string.IsNullOrEmpty(status))
            // Task list entries without a status are still running.
            status = "running";

        return new PveTask
        {
            Upid = upid,
            Node = dto.Node ?? fromUpid.Node,
            Type = dto.Type ?? fromUpid.Type,
            Id = dto.Id ?? fromUpid.Id,
            User = dto.User ?? fromUpid.User,
            StartTimeUtc = dto.StartTime is > 0
                ? DateTimeOffset.FromUnixTimeSeconds(dto.StartTime.Value).UtcDateTime
                : fromUpid.StartTimeUtc,
            EndTimeUtc = dto.EndTime is > 0
                ? DateTimeOffset.FromUnixTimeSeconds(dto.EndTime.Value).UtcDateTime
                : null,
            Status = status
        };
    }
    private sealed class TaskDto
    {
        [JsonPropertyName("upid")] public string? Upid { get; set; }
        [JsonPropertyName("node")] public string? Node { get; set; }
        [JsonPropertyName("type")] public string? Type { get; set; }
        [JsonPropertyName("id")] public string? Id { get; set; }
        [JsonPropertyName("user")] public string? User { get; set; }
        [JsonPropertyName("starttime")] public long? StartTime { get; set; }
        [JsonPropertyName("endtime")] public long? EndTime { get; set; }
        [JsonPropertyName("status")] public string? Status { get; set; }
        [JsonPropertyName("exitstatus")] public string? ExitStatus { get; set; }
    }
}
