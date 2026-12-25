using System.Text.RegularExpressions;

namespace ProxmoxClient.Presentation.Guest;

/// <summary>태그에 정한 색(RRGGBB) — 글자색이 비었으면 배경에 맞춰 고른다.</summary>
public sealed record TagColor(string Name, string Back, string Text = "")
{
    public string TextColor => Text.Length > 0 ? Text : GuestTags.TextOn(Back);
}

/// <summary>데이터센터의 태그 색 설정(tag-style 의 color-map) — <c>이름:배경[:글자];…</c></summary>
public static partial class TagColors
{
    /// <summary>색을 정하지 않은 태그에 쓰는 색이자, 색을 정할 때 먼저 권하는 색.</summary>
    public static readonly string[] Palette = ["4F8CFF", "3FB96E", "E57000", "9C6BDE", "D95A5A", "2FA8A0", "C99E3F", "6E8B45"];

    [GeneratedRegex(@"^[0-9A-F]{6}\z", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ColorPattern();

    public static bool IsColor(string text)
    {
        return ColorPattern().IsMatch(text);
    }

    public static IReadOnlyList<TagColor> Parse(string map)
    {
        return map.Split(';', StringSplitOptions.RemoveEmptyEntries).Select(entry => entry.Split(':'))
            .Select(parts => new TagColor(parts[0], parts.ElementAtOrDefault(1) ?? "", parts.ElementAtOrDefault(2) ?? "")).ToList();
    }

    public static string Format(IEnumerable<TagColor> colors)
    {
        return string.Join(';', colors.Select(c => c.Text.Length > 0 ? $"{c.Name}:{c.Back}:{c.Text}" : $"{c.Name}:{c.Back}"));
    }

    /// <summary>저장할 수 없는 까닭. 맞으면 null.</summary>
    public static string? Problem(string map)
    {
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (name, back, text) in Parse(map))
        {
            if (name.Length == 0) return UiText.T("Lk_TagNoName");
            if (!GuestTags.IsValid(name)) return UiText.T("Guest2_TagInvalid", name);
            if (!names.Add(name)) return UiText.T("Lk_TagTwice", name);
            if (!IsColor(back) || text.Length > 0 && !IsColor(text)) return UiText.T("Lk_TagBadColor", name);
        }

        return null;
    }

    /// <summary>달라진 태그만 — 저장하기 전 확인에 보인다.</summary>
    public static string Changes(string before, string after)
    {
        var (old, now) = (ByName(before), ByName(after));
        return string.Join(", ", now.Where(c => old.GetValueOrDefault(c.Key) != c.Value)
            .Select(c => old.TryGetValue(c.Key, out var was) ? $"{c.Key} {was} → {c.Value}" : $"{c.Key} {c.Value}")
            .Concat(old.Keys.Except(now.Keys).Select(name => UiText.T("Lk_TagRemoved", name))));

        static Dictionary<string, string> ByName(string map) => Parse(map).GroupBy(c => c.Name)
            .ToDictionary(g => g.Key, g => g.Last() is { Text.Length: > 0 } both ? $"#{both.Back}/#{both.Text}" : $"#{g.Last().Back}");
    }
}
