using ProxmoxClient.Presentation.Shared;

namespace ProxmoxClient.Presentation.Datacenter;

/// <summary>
///     여러 줄 칸 위의 고르는 칸 — 고르면 아래에 그 줄을 적어, 이름이나 형식을 외우지 않아도 된다.
///     적은 뒤에는 비워 또 고를 수 있다. 이름이 _ 로 시작하니 창이 서버로 보낼 때 뺀다.
/// </summary>
internal static class LinePicker
{
    /// <param name="line">지금 줄들과 고른 것으로 정하는 새 줄 — 이미 적혀 있으면 null.</param>
    public static FormField Create(string target, string labelKey, string hintKey, Func<List<string>, string, string?> line,
        IReadOnlyList<(string, string)>? choices = null, ChoiceSource? from = null)
    {
        var key = "_" + target;
        return new FormField
        {
            Key = key, LabelKey = labelKey, Kind = FormFieldKind.Choice, Choices = choices, ChoicesFrom = from, Hint = UiText.T(hintKey), OnlyFills = true,
            FillOthers = values =>
            {
                if (values[key] is not { Length: > 0 } picked) return new Dictionary<string, string>();

                var lines = Lines(values[target]);
                if (line(lines, picked) is { } added) lines.Add(added);
                return new Dictionary<string, string> { [target] = string.Join('\n', lines), [key] = string.Empty };
            }
        };
    }

    public static List<string> Lines(string text) => [.. text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)];

    /// <summary>이름만 적히고 값이 없는 줄.</summary>
    public static string? MissingValue(string text) => Lines(text).Find(line => line.EndsWith('=')) is { } line ? UiText.T("Dc2_NoValue", line) : null;
}
