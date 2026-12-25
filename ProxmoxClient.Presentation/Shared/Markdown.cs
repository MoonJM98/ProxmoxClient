using System.Net;
using System.Text.RegularExpressions;

namespace ProxmoxClient.Presentation.Shared;

internal enum MarkdownKind
{
    Text,
    Heading,
    Item,
    Code,
    Rule
}

/// <summary>메모의 한 덩어리 — Level 은 제목의 크기(1~6)나 목록의 깊이(0~), Marker 는 목록 앞의 글자("•", "1.").</summary>
internal sealed record MarkdownBlock(MarkdownKind Kind, IReadOnlyList<MarkdownSpan> Spans, int Level = 0, string Marker = "")
{
    public string Text => string.Concat(Spans.Select(span => span.Text));
}

/// <summary>같은 모양이 이어지는 글. 링크는 http·https 만.</summary>
internal sealed record MarkdownSpan(string Text, bool Bold = false, bool Italic = false, bool Code = false, Uri? Link = null);

/// <summary>
///     메모(description)에 쓰는 만큼의 마크다운 — 제목·목록·굵게·기울임·코드·링크. 표처럼 모르는 서식은 글자 그대로 두고,
///     줄바꿈은 적은 대로 지킨다. 설치 스크립트가 넣는 HTML 은 태그를 걷어 내고 글과 링크만 남긴다. 그림은 읽지 않는다.
/// </summary>
internal static partial class Markdown
{
    public static IReadOnlyList<MarkdownBlock> Parse(string source)
    {
        var blocks = new List<MarkdownBlock>();
        source = source.Replace("\r", string.Empty);
        var at = 0;
        foreach (Match fence in Fence().Matches(source))
        {
            AddText(blocks, source[at..fence.Index]);
            blocks.Add(new MarkdownBlock(MarkdownKind.Code, [new MarkdownSpan(fence.Groups["code"].Value.TrimEnd('\n'), Code: true)]));
            at = fence.Index + fence.Length;
        }

        AddText(blocks, source[at..]);
        return blocks;
    }

    /// <summary>서식을 뺀 글 — 한 줄로 보이는 자리와 툴팁에.</summary>
    public static string Plain(string source)
    {
        return string.Join('\n', Parse(source).Where(block => block.Kind != MarkdownKind.Rule)
            .Select(block => block.Marker.Length > 0 ? $"{block.Marker} {block.Text}" : block.Text));
    }

    /// <summary>앞의 몇 줄만 — 빈 줄은 세지 않는다. 다 들어가면 그대로.</summary>
    public static string Preview(string source, int lines)
    {
        var all = FromHtml(source.Replace("\r", string.Empty)).Split('\n').Where(line => line.Trim().Length > 0).ToList();
        return all.Count <= lines ? source : string.Join('\n', all.Take(lines));
    }

    private static void AddText(List<MarkdownBlock> blocks, string text)
    {
        var paragraph = new List<string>();
        foreach (var raw in FromHtml(text).Split('\n'))
        {
            var line = raw.Trim();
            var heading = Heading().Match(line);
            var item = Item().Match(raw);
            if (line.Length == 0) Flush();
            else if (Rule().IsMatch(line)) Add(new MarkdownBlock(MarkdownKind.Rule, []));
            else if (heading.Success)
                Add(new MarkdownBlock(MarkdownKind.Heading, Spans(heading.Groups["text"].Value, new MarkdownSpan("")), heading.Groups["level"].Length));
            else if (item.Success)
                Add(new MarkdownBlock(MarkdownKind.Item, Spans(item.Groups["text"].Value, new MarkdownSpan("")),
                    item.Groups["indent"].Value.Replace("\t", "    ").Length / 2,
                    item.Groups["number"] is { Success: true } number ? $"{number.Value}." : "•"));
            else paragraph.Add(line);
        }

        Flush();

        void Add(MarkdownBlock block)
        {
            Flush();
            blocks.Add(block);
        }

        void Flush()
        {
            if (paragraph.Count > 0) blocks.Add(new MarkdownBlock(MarkdownKind.Text, Spans(string.Join('\n', paragraph), new MarkdownSpan(""))));
            paragraph.Clear();
        }
    }

    private static List<MarkdownSpan> Spans(string text, MarkdownSpan style)
    {
        var spans = new List<MarkdownSpan>();
        var at = 0;
        foreach (Match match in Inline().Matches(text))
        {
            Add(text[at..match.Index]);
            at = match.Index + match.Length;
            if (match.Groups["escaped"] is { Success: true } escaped) Add(escaped.Value);
            else if (match.Groups["code"] is { Success: true } code) spans.Add(style with { Text = code.Value, Code = true });
            else if (match.Groups["bold"] is { Success: true } bold) spans.AddRange(Spans(bold.Value, style with { Bold = true }));
            else if (match.Groups["italic"] is { Success: true } italic) spans.AddRange(Spans(italic.Value, style with { Italic = true }));
            else AddLink(match);
        }

        Add(text[at..]);
        return spans;

        void Add(string plain)
        {
            if (plain.Length > 0) spans.Add(style with { Text = WebUtility.HtmlDecode(plain) });
        }

        void AddLink(Match match)
        {
            var label = match.Groups["label"].Value is { Length: > 0 } given ? given : match.Groups["url"].Value;
            if (style.Link is null && Uri.TryCreate(WebUtility.HtmlDecode(match.Groups["url"].Value), UriKind.Absolute, out var link))
                spans.AddRange(Spans(label, style with { Link = link }));
            else Add(match.Value); // 링크의 이름 안에 적힌 주소
        }
    }

    /// <summary>글을 꾸미는 HTML 은 같은 뜻의 마크다운으로, 나머지 태그는 지운다. 모르는 태그와 `코드` 안은 그대로 둔다.</summary>
    private static string FromHtml(string text)
    {
        text = Comment().Replace(text, string.Empty);
        text = Pair().Replace(text, match =>
        {
            if (!match.Groups["name"].Success) return match.Value;

            var inner = Spaces().Replace(FromHtml(match.Groups["inner"].Value), " ").Trim();
            if (inner.Length == 0) return string.Empty; // 그림만 감싼 링크, 아이콘

            return match.Groups["name"].Value.ToLowerInvariant() switch
            {
                "a" when Href().Match(match.Groups["attributes"].Value) is { Success: true } href => $"[{inner}]({href.Groups["url"].Value})",
                "b" or "strong" => $"**{inner}**",
                "i" or "em" => $"*{inner}*",
                "code" => $"`{inner}`",
                ['h', var level] => $"\n{new string('#', level - '0')} {inner}\n",
                _ => inner
            };
        });
        return Tag().Replace(text, match => match.Groups["name"].Value.ToLowerInvariant() switch
        {
            "" => match.Value,
            "li" when match.Value[1] != '/' => "\n- ",
            "hr" => "\n---\n",
            "br" or "p" or "div" or "ul" or "ol" or "li" or "tr" or "table" or "pre" or "center" or "blockquote" => "\n",
            "td" or "th" => " ",
            _ => string.Empty
        });
    }

    [GeneratedRegex(@"^[ \t]*(?<mark>```|~~~)[^\n]*\n(?<code>.*?)(?:^[ \t]*\k<mark>[ \t]*$|\z)", RegexOptions.Multiline | RegexOptions.Singleline)]
    private static partial Regex Fence();

    [GeneratedRegex(@"^(?<level>#{1,6})\s+(?<text>.+?)(?:\s+#+)?$")]
    private static partial Regex Heading();

    [GeneratedRegex(@"^([-*_])(\s*\1){2,}$")]
    private static partial Regex Rule();

    [GeneratedRegex(@"^(?<indent>\s*)(?:[-*+]|(?<number>\d{1,9})[.)])\s+(?<text>.*\S)")]
    private static partial Regex Item();

    /// <summary>
    ///     글 안의 서식. *·** 은 영문·숫자에 붙어 있으면(5*3) 서식이 아니고, _·__ 은 낱말 안(my_file)이면 아니다.
    ///     그냥 적은 주소는 한글이 나오면 끝난다("https://…/web-01에서").
    ///     길이를 묶어 둔 것은 닫지 않은 기호가 가득한 메모(남이 적는다)에 화면이 멎지 않게 하려는 것이다.
    /// </summary>
    [GeneratedRegex("""
        \\(?<escaped>[*_`\[\]#~<>|-])
        | (?<!`)(?<tick>(?>`{1,3}))(?!`)(?<code>.{1,1000}?)(?<!`)\k<tick>(?!`)
        | !?\[(?<label>[^\[\]]*)\]\((?<url>https?://(?:[^\s()<>]|\([^\s()<>]*\))+)(?:\s+"[^"]*")?\)
        | <(?<url>https?://[^\s<>]+)>
        | (?<url>https?://(?:[!-~-[\s()<>`]]|\([!-~-[()<>]]*\))*[!-~-[\s()<>`!\[\]{};:'".,?*_~]])
        | (?<![A-Za-z0-9*])\*\*(?=\S)(?<bold>.{1,1000}?)(?<=\S)\*\*(?![A-Za-z0-9*])
        | (?<!\w)__(?=\S)(?<bold>.{1,1000}?)(?<=\S)__(?!\w)
        | (?<![A-Za-z0-9*])\*(?=\S)(?<italic>[^*]+?)(?<=\S)\*(?![A-Za-z0-9*])
        | (?<!\w)_(?=\S)(?<italic>[^_]+?)(?<=\S)_(?!\w)
        """, RegexOptions.IgnoreCase | RegexOptions.IgnorePatternWhitespace)]
    private static partial Regex Inline();

    [GeneratedRegex("<!--.*?-->", RegexOptions.Singleline)]
    private static partial Regex Comment();

    /// <summary>안의 글을 꾸미는 태그 — 여는 것부터 닫는 것까지(같은 태그가 겹치면 안쪽 것).</summary>
    [GeneratedRegex(@"`[^`\n]+`|<(?<name>a|b|strong|i|em|code|h[1-6])(?<attributes>\s[^<>]*)?>(?<inner>(?>(?:[^<]|<(?!/?\k<name>\b))*))</\k<name>\s*>",
        RegexOptions.IgnoreCase)]
    private static partial Regex Pair();

    [GeneratedRegex(@"`[^`\n]+`|</?(?<name>a|b|big|blockquote|br|center|code|div|em|font|h[1-6]|hr|i|img|li|ol|p|pre|small|span|strong|sub|sup|table|tbody|td|th|thead|tr|u|ul)(?:\s[^<>]*)?/?>",
        RegexOptions.IgnoreCase)]
    private static partial Regex Tag();

    [GeneratedRegex("""\bhref\s*=\s*(["']?)(?<url>https?://[^\s"'<>]+)\1""", RegexOptions.IgnoreCase)]
    private static partial Regex Href();

    [GeneratedRegex(@"\s+")]
    private static partial Regex Spaces();
}
