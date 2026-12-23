using ProxmoxClient.Presentation.Shared;

namespace ProxmoxClient.Core.Tests;

public class MarkdownTests
{
    [Fact]
    public void HeadingsListsAndParagraphs()
    {
        var blocks = Markdown.Parse("# web-01\r\n담당: 운영팀\r\n두 번째 줄\r\n\r\n## 할 일 ##\n- 백업 확인\n  - 매주\n* 별표\n1. 첫째\n2) 둘째\n---\n끝");
        Assert.Equal(
        [
            "Heading1 web-01", "Text0 담당: 운영팀\n두 번째 줄", "Heading2 할 일", "Item0 •백업 확인", "Item1 •매주", "Item0 •별표",
            "Item0 1.첫째", "Item0 2.둘째", "Rule0 ", "Text0 끝"
        ], blocks.Select(b => $"{b.Kind}{b.Level} {b.Marker}{b.Text}"));
    }

    [Theory]
    [InlineData("그냥 글", "그냥 글")]
    [InlineData("**굵게** 보통", "b:굵게| 보통")]
    [InlineData("이것은 *중요*합니다", "이것은 |i:중요|합니다")]
    [InlineData("***둘 다***", "bi:둘 다")]
    [InlineData("`rm -rf *` 와 `a_b_c`", "c:rm -rf *| 와 |c:a_b_c")]
    [InlineData("__굵게__ _기울임_", "b:굵게| |i:기울임")]
    [InlineData("my_file_name 과 로그_파일_이름", "my_file_name 과 로그_파일_이름")]
    [InlineData("5*3=15, 4*2=8, 2 * 3 * 4", "5*3=15, 4*2=8, 2 * 3 * 4")]
    [InlineData("a < b, c > d &amp; <사용자>@<host>", "a < b, c > d & <사용자>@<host>")]
    [InlineData(@"\\nas\backup \*그대로\*", @"\\nas\backup |*|그대로|*")]
    public void Emphasis(string source, string expected)
    {
        Assert.Equal(expected, Describe(source));
    }

    [Theory]
    [InlineData("[위키](https://wiki.lan/a_(b)?x=1&amp;y=2 \"제목\")", "[위키→https://wiki.lan/a_(b)?x=1&y=2]")]
    [InlineData("주소는 https://wiki.lan/web-01. 끝", "주소는 |[https://wiki.lan/web-01→https://wiki.lan/web-01]|. 끝")]
    [InlineData("https://wiki.lan/web-01에 정리", "[https://wiki.lan/web-01→https://wiki.lan/web-01]|에 정리")]
    [InlineData("<https://10.0.0.1:8006/>", "[https://10.0.0.1:8006/→https://10.0.0.1:8006/]")]
    [InlineData("**[문서](http://x.lan/)**", "b:[문서→http://x.lan/]")]
    [InlineData("![그림](https://x.lan/a.png)", "[그림→https://x.lan/a.png]")]
    [InlineData("[https://good.lan](https://other.lan/)", "[https://good.lan→https://other.lan/]")]
    [InlineData("[나쁨](javascript:alert(1)) [파일](file:///etc/passwd)", "[나쁨](javascript:alert(1)) [파일](file:///etc/passwd)")]
    public void Links(string source, string expected)
    {
        Assert.Equal(expected, Describe(source));
    }

    [Fact]
    public void CodeBlockIsLeftAlone()
    {
        var blocks = Markdown.Parse("설정:\n```conf\n<div>**그대로**</div>\n\n# 주석\n```\n다음\n~~~\n닫지 않음");
        Assert.Equal(["Text 설정:", "Code <div>**그대로**</div>\n\n# 주석", "Text 다음", "Code 닫지 않음"], blocks.Select(b => $"{b.Kind} {b.Text}"));
    }

    [Fact]
    public void HtmlKeepsTextAndLinksOnly()
    {
        const string html = """
            <div align='center'>
              <a href='https://example.lan' target='_blank'>
                <img src='https://example.lan/logo.png' alt='Logo' style='width:81px;'/>
              </a>

              <h2 style='font-size: 24px;'>Docker LXC</h2>
              <!-- 설명 -->
              <span style='margin: 0 10px;'>
                <i class="fa fa-github fa-fw"></i>
                <a href='https://example.lan/repo?a=1&amp;b=2' target='_blank'>GitHub</a>
              </span>
              <ul><li><b> 굵게 </b></li><li>둘</li></ul>
              한 줄<br/>다음 줄 `<b>코드</b>` <a href="#v1:0:18">안쪽</a>
            </div>
            """;
        var blocks = Markdown.Parse(html);
        Assert.Equal(["Heading Docker LXC", "Text GitHub", "Item 굵게", "Item 둘", "Text 한 줄\n다음 줄 <b>코드</b> 안쪽"],
            blocks.Select(b => $"{b.Kind} {b.Text}"));
        Assert.Equal("https://example.lan/repo?a=1&b=2", blocks[1].Spans.Single(s => s.Link is not null).Link!.AbsoluteUri);
        Assert.True(blocks[2].Spans[0].Bold);
    }

    [Theory]
    [InlineData("")]
    [InlineData(" \r\n\n")]
    [InlineData("<div><img src='x'/></div>")]
    public void NothingToShow(string source)
    {
        Assert.Empty(Markdown.Parse(source));
        Assert.Equal(string.Empty, Markdown.Plain(source));
    }

    [Fact]
    public void PlainAndPreview()
    {
        const string source = "# 제목\n\n- **하나**\n- 둘\n\n끝";
        Assert.Equal("제목\n• 하나\n• 둘\n끝", Markdown.Plain(source));
        Assert.Equal("# 제목\n- **하나**\n- 둘", Markdown.Preview(source, 3));
        Assert.Equal(source, Markdown.Preview(source, 4));
    }

    /// <summary>모양이 바뀌는 자리마다 | — b 굵게, i 기울임, c 코드, [글→주소].</summary>
    private static string Describe(string source)
    {
        return string.Join('|', Markdown.Parse(source).Single().Spans.Select(s =>
        {
            var style = (s.Bold ? "b" : "") + (s.Italic ? "i" : "") + (s.Code ? "c" : "");
            var text = s.Link is { } link ? $"[{s.Text}→{link}]" : s.Text;
            return style.Length > 0 ? $"{style}:{text}" : text;
        }));
    }
}
