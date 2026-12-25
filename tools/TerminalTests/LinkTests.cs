using ProxmoxClient.UI.Views.Terminal;

/// <summary>출력의 링크 — 글로 적힌 주소와 OSC 8.</summary>
public static class LinkTests
{
    private static TerminalBuffer.Link? At(TerminalBuffer t, int row, int col) => t.LinkAt((t.AbsoluteRow(row, 0), col));

    private static string Address(TerminalBuffer t, int row, int col) => At(t, row, col)?.Address.OriginalString ?? "";

    public static void PlainText(Checker c)
    {
        (string Text, string Address)[] samples =
        [
            ("보기: https://pve.example.com:8006/에서 엽니다", "https://pve.example.com:8006/"),
            ("(https://a.b/c).", "https://a.b/c"),
            ("https://a.b/Foo_(bar), 다음", "https://a.b/Foo_(bar)"),
            ("[글](http://a.b/c?x=1&y=2#z)", "http://a.b/c?x=1&y=2#z"),
            ("'https://a.b/c','x'", "https://a.b/c"),
            ("HTTPS://A.B/c", "HTTPS://A.B/c"),
            ("https://[2001:db8::1]:8006/", "https://[2001:db8::1]:8006/"),
            ("ftp://a.b/c file:///etc/passwd", ""),
            ("https:// 없음", "")
        ];
        foreach (var (text, address) in samples)
        {
            var t = Checker.Term(60);
            Checker.Feed(t, text);
            var found = Enumerable.Range(0, 60).Select(col => Address(t, 0, col)).FirstOrDefault(a => a.Length > 0) ?? "";
            c.Equal(address, found, text);
        }
    }

    public static void Wrapped(Checker c)
    {
        var t = Checker.Term(12);
        Checker.Feed(t, "가 https://example.com/long/path?q=1 뒤");
        c.Equal("https://example.com/long/path?q=1", Address(t, 1, 5), "접힌 주소를 이어서");
        var range = At(t, 2, 3)!.Range;
        c.Equal((t.AbsoluteRow(0, 0), 3, t.AbsoluteRow(2, 0)), (range.Start.Row, range.Start.Col, range.End.Row), "밑줄은 세 줄에");
        c.Is(At(t, 0, 0) is null, "주소 밖은 링크가 아니다");

        t = Checker.Term(12, 4);
        Checker.Feed(t, "https://a.bc\r\nroot@pve1:~#");
        c.Equal("https://a.bc", Address(t, 0, 2), "화면 끝에서 끝난 주소에 다음 줄이 붙지 않는다");

        // tmux·전체 화면 프로그램은 화면 끝에서 스스로 줄을 바꾼다
        t = Checker.Term(12, 4);
        Checker.Feed(t, "\x1b[?1049h\x1b[Hhttps://exam\x1b[2;1Hple.com/a b\x1b[3;1Hhttps://a.b\x1b[4;1Hc");
        c.Equal("https://example.com/a", Address(t, 1, 2), "맞닿은 다음 줄까지");
        c.Equal("https://example.com/a", t.GetText([t.WordAt((t.AbsoluteRow(0, 0), 2))!.Value]).Replace("\n", ""), "두 번 눌러 고르는 것도 여는 주소와 같다");
        c.Equal("https://a.b", Address(t, 2, 2), "줄 끝에 닿지 않으면 거기까지");
    }

    public static void Osc8(Checker c)
    {
        var t = Checker.Term(30);
        Checker.Feed(t, "\x1b]8;;https://a.b/x;y\x1b\\문서 보기\x1b]8;;\x1b\\ 뒤 \x1b]8;id=1;https://a.b/\x07https://a.b/\x1b]8;;\x07");
        var link = At(t, 0, 5);
        c.Equal("https://a.b/x;y", link?.Address.OriginalString, "글에 건 주소(; 이 든 주소)");
        c.Equal((0, 8), (link!.Range.Start.Col, link.Range.End.Col), "글 전체가 링크");
        c.Is(link.IsHidden, "글과 주소가 다르면 알린다");
        c.Is(At(t, 0, 10) is null, "끝난 뒤의 글은 링크가 아니다");
        c.Is(At(t, 0, 15) is { IsHidden: false }, "글이 곧 주소면 숨긴 것이 아니다");

        Checker.Feed(t, "\r\n\x1b]8;;https://evil.example/\x1b\\https://bank.example/\x1b]8;;\x1b\\");
        c.Is(At(t, 1, 3) is { IsHidden: true, Address.Host: "evil.example" }, "글이 다른 주소여도 건 주소를 따른다");
        Checker.Feed(t, "\r\n\x1b]8;;file:///etc/passwd\x1b\\파일\x1b]8;;javascript:alert(1)\x1b\\글\x1b]8;;\x1b\\");
        c.Is(At(t, 2, 0) is null && At(t, 2, 4) is null, "http·https 가 아니면 링크가 아니다");
        Checker.Feed(t, "\r\n\x1b]8;;https://b\u0430nk.example/\x1b\\bank\x1b]8;;\x1b\\"); // а 는 키릴 글자
        c.Is(At(t, 3, 0) is null, "비슷하게 생긴 다른 글자로 꾸민 주소는 받지 않는다");
    }

    public static void Osc8Life(Checker c)
    {
        var t = Checker.Term(12, 3);
        Checker.Feed(t, "\x1b]8;;https://a.b/\x1b\\0123456789\x1b]8;;\x1b\\");
        t.Resize(6, 3);
        c.Is(At(t, 0, 2) is { Range.End: (_, 3) } && At(t, 1, 1) is not null, "줄을 다시 접어도 링크가 남는다", At(t, 0, 2)?.Range);
        Checker.Feed(t, "\x1b[2J\x1b[Hab");
        c.Is(At(t, 0, 0) is null, "지우면 사라진다");

        // 표가 가득 차면 지난 링크를 잊고 새것은 이어서 만든다
        for (var i = 0; i < 10100; i++) Checker.Feed(t, $"\x1b]8;;https://a.b/{i}\x1b\\x\x1b]8;;\x1b\\\r");
        c.Equal("https://a.b/10099", Address(t, 0, 0), "많은 링크 뒤에도");
    }
}
