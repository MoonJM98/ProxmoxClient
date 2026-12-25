namespace ProxmoxClient.Presentation.Shared;

/// <summary>우선순위가 붙은 목록 — 서버 형식은 'pve1:2,pve2' 다(HA 의 노드). 적지 않은 우선순위는 0 이다.</summary>
public static class PriorityList
{
    public static readonly NumberRange Range = new(0, 1000);

    public static IReadOnlyList<(string Name, string Priority)> Parse(string list) =>
        list.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(item => item.Split(':') is [var name, var priority] ? (name, priority) : (item, string.Empty)).ToList();

    public static string Format(IEnumerable<(string Name, string Priority)> items) =>
        string.Join(',', items.Select(item => item.Priority.Length == 0 ? item.Name : $"{item.Name}:{item.Priority}"));

    /// <summary>화면에 보일 글 — pve1 (우선순위 2), pve2.</summary>
    public static string Describe(string list) =>
        string.Join(", ", Parse(list).Select(item => item.Priority.Length == 0 ? item.Name : UiText.T("Dc2_NodePriority", item.Name, item.Priority)));

    /// <summary>범위를 벗어난 첫 우선순위.</summary>
    public static string? Problem(string list) =>
        Parse(list).Select(item => Range.Problem(item.Priority) is { } problem ? $"{item.Name}: {problem}" : null).FirstOrDefault(problem => problem is not null);
}
