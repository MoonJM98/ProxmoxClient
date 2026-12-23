using System.Text.RegularExpressions;
using ProxmoxClient.Core.Api;
using ProxmoxClient.Core.Models;

namespace ProxmoxClient.Presentation.Guest;

/// <summary>게스트 목록에서 태그를 보이는 모양 — 이름까지, 색 점, 가는 색 막대, 숨김.</summary>
public enum TagShape
{
    Full,
    Circle,
    Dense,
    None
}

/// <summary>게스트 태그 — 형식 검사와, 데이터센터 설정에서 읽은 태그 색·모양·순서·붙일 수 있는 태그.</summary>
public static partial class GuestTags
{
    /// <summary>데이터센터 설정을 다시 읽었다 — 보이는 태그를 다시 그린다.</summary>
    public static event Action? Changed;

    /// <summary>이 사용자가 붙일 수 있는 태그(서버의 allowed-tags) — 편집 창이 추천한다.</summary>
    public static IReadOnlyList<string> Allowed { get; private set; } = [];

    /// <summary>데이터센터가 정한 태그 색(tag-style 의 color-map) — 태그 → 배경·글자(RRGGBB).</summary>
    public static IReadOnlyDictionary<string, (string Back, string Text)> Colors { get; private set; } =
        new Dictionary<string, (string, string)>();

    /// <summary>적은 순서를 지키는가 — 데이터센터 기본값은 서버가 저장할 때 가나다순으로 고친다.</summary>
    public static bool KeepsOrder { get; private set; }

    /// <summary>게스트 목록의 태그 모양(tag-style 의 shape) — 정하지 않았으면 이름까지 보인다.</summary>
    public static TagShape Shape { get; private set; }

    // pve-common JSONSchema 의 PVE_TAG_RE
    [GeneratedRegex(@"^[a-z0-9_][a-z0-9_\-+.]*\z", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex TagPattern();

    public static bool IsValid(string tag)
    {
        return TagPattern().IsMatch(tag);
    }

    /// <summary>쉼표·세미콜론·공백으로 적은 태그를 하나씩.</summary>
    public static string[] Split(string tags)
    {
        return tags.Split([',', ';', ' '], StringSplitOptions.RemoveEmptyEntries);
    }

    /// <summary>보일 순서 — 데이터센터가 "설정한 순서"로 정했으면 그대로, 아니면 이름순(대소문자 무시).</summary>
    public static IReadOnlyList<string> Ordered(IReadOnlyList<string> tags)
    {
        return KeepsOrder ? tags : [.. tags.OrderBy(tag => tag.ToLowerInvariant(), StringComparer.Ordinal).ThenBy(tag => tag, StringComparer.Ordinal)];
    }

    /// <summary>서버가 준 태그 값("web;prod") → 보일 글.</summary>
    public static string Text(string tags)
    {
        return string.Join(", ", Ordered(Split(tags)));
    }

    /// <summary>데이터센터의 태그 설정을 읽어 둔다. 못 읽어도 태그는 쓸 수 있으므로(기본 색·추천 없음) 알리지 않는다.</summary>
    public static async Task LoadAsync(ProxmoxApiClient api, CancellationToken ct = default)
    {
        try
        {
            Apply(await api.Cluster.GetOptionsAsync(ct));
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            PresentationLog.Warn($"[태그] 데이터센터 태그 설정 조회 실패: {ex.Message}");
            Apply(new Dictionary<string, string>()); // 앞에 접속한 서버의 색이 남지 않게
        }
    }

    internal static void Apply(IReadOnlyDictionary<string, string> options)
    {
        Allowed = Split(options.GetValueOrDefault("allowed-tags", ""));
        var style = PropertyString.Parse(PropertyString.FromJsonObject(options.GetValueOrDefault("tag-style", "")));
        Colors = style.Get("color-map").Split(';').Select(entry => entry.Split(':')).Where(parts => parts.Length > 1)
            .GroupBy(parts => parts[0])
            .ToDictionary(g => g.Key, g => (g.Last()[1], g.Last().ElementAtOrDefault(2) ?? TextOn(g.Last()[1])));
        Shape = Enum.TryParse<TagShape>(style.Get("shape"), true, out var shape) ? shape : TagShape.Full;
        KeepsOrder = style.Get("ordering") == "config";
        Changed?.Invoke();
    }

    /// <summary>배경(RRGGBB)에서 더 잘 읽히는 글자색 — 검정과 흰색 가운데 대비(WCAG)가 큰 쪽.</summary>
    public static string TextOn(string back)
    {
        var rgb = Convert.ToInt32(back, 16);
        var luminance = 0.2126 * Linear(rgb >> 16) + 0.7152 * Linear(rgb >> 8 & 255) + 0.0722 * Linear(rgb & 255);
        return luminance > 0.179 ? "000000" : "FFFFFF";

        static double Linear(int channel)
        {
            var value = channel / 255.0;
            return value <= 0.03928 ? value / 12.92 : Math.Pow((value + 0.055) / 1.055, 2.4);
        }
    }
}
