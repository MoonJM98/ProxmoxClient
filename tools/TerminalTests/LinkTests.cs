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
        c.Equal("https://example.com/a", t.GetText([t.WordAt((t.AbsoluteRow(0, 0), 2))!.Value]), "두 번 눌러 고르는 것도 여는 주소와 같다");
        c.Equal("https://a.b", Address(t, 2, 2), "줄 끝에 닿지 않으면 거기까지");
    }

    /// <summary>
    ///     프로그램이 긴 주소·경로를 화면 끝에서 스스로 끊고 다음 줄에 들여 쓴 것(Claude Code 의 답변) — 열 때도 복사할 때도 온전한 하나다.
    /// </summary>
    public static void Broken(Checker c)
    {
        string Word(TerminalBuffer t, int row, int col) => t.WordAt((t.AbsoluteRow(row, 0), col)) is { } word ? t.GetText([word]) : "";
        TerminalBuffer Screen(int columns, params string[] lines)
        {
            var t = Checker.Term(columns, 12);
            Checker.Feed(t, string.Join("\r\n", lines));
            return t;
        }

        const string address = "https://github.com/MoonJM98/ProxmoxClient/releases/download/v1.0.5/SHA256SUMS.txt";
        var t = Screen(48, "  curl -fsSL " + address[..35], "  " + address[35..], "  -o SHA256SUMS.txt");
        c.Equal(address, Address(t, 0, 20), "첫 줄에서 여는 주소");
        c.Equal(address, Address(t, 1, 5), "들여 쓴 다음 줄에서 여는 주소");
        c.Equal(address, Word(t, 0, 20), "고른 글도 같은 주소");
        c.Equal($"curl -fsSL {address}\n  -o SHA256SUMS.txt", t.GetText(t.AbsoluteRow(0, 0), 2, t.AbsoluteRow(2, 0), 47), "여러 줄을 골라도 주소는 끊기지 않는다");
        c.Equal(1, t.Links().Count, "모아 볼 때도 하나");

        string Linked(string text) => $"\x1b]8;id=1;{address}\x07{text}\x1b]8;;\x07";
        t = Screen(48, "  - 받는 곳(" + Linked(address[..36]), "    " + Linked(address[36..]) + ")에서");
        c.Equal(address, Word(t, 0, 20), "링크를 건 주소");
        c.Is(At(t, 1, 6) is { IsHidden: false } link && link.Range.Start == (t.AbsoluteRow(0, 0), 12), "끊긴 두 조각이 한 링크 — 글이 곧 주소", At(t, 1, 6));
        t = Screen(48, "▎ " + Linked(address[..46]), "▎ " + Linked(address[46..]));
        c.Equal(address, Word(t, 1, 5), "인용문의 세로줄은 빼고");
        t = Screen(20, "\x1b]8;id=1;https://a.b/\x07가나다라마바사아자차\x1b]8;;\x07", "\x1b]8;id=2;https://a.b/\x07다른 링크\x1b]8;;\x07");
        c.Equal(0L, At(t, 0, 0)!.Range.End.Row - t.AbsoluteRow(0, 0), "id 가 다르면 같은 주소여도 다른 링크");

        const string path = "/home/worker/.claude/projects/-home-worker/0a1b2c3d-4e5f-4a6b-8c7d/tool-results/b1.txt";
        t = Screen(40, "  " + path[..38], "  " + path[38..76], "  " + path[76..] + " 를 보세요");
        c.Equal(path, Word(t, 0, 10), "세 줄에 걸친 경로");
        c.Equal(path, Word(t, 2, 3), "마지막 줄에서 골라도");

        // 화면 끝에 우연히 닿은 줄은 붙이지 않는다
        const string full = "/usr/share/doc/proxmox-ve/images/logo.png"; // 41자
        (string First, string Second, string Why)[] apart =
        [
            (full, "/usr/share/doc/proxmox-ve/index.html", "찾은 파일 목록"),
            ("https://pve.example.com:8006/abcdefghijkl", "https://pve.example.com:8006/", "이어서 나온 다른 주소"),
            ("https://pve.example.com:8006/abcdefghijkl", "root@pve1:~# ls", "프롬프트"),
            ("https://pve.example.com:8006/abcdefghijkl", "$ ls", "짧은 프롬프트"),
            ("https://pve.example.com:8006/abcdefghijkl", "--output a.txt", "다음 옵션"),
            ("=========================================", "abcdefghijklmnopqrstuvwxyz", "구분선"),
            ("│ android-1.0.5-aaaaaaaaaaaaaaaaaaaaaaa │", "│ linux-1.0.5.tar.gz                    │", "표"),
            ("Setting up libproxmox-rs-perl (0.3.4) ...", "Setting up proxmox-widget-toolkit", "그냥 다음 줄")
        ];
        foreach (var (first, second, why) in apart)
        {
            t = Screen(41, "\x1b[?1004h" + first, second); // 스스로 줄을 끊는 프로그램(Claude Code)
            c.Equal($"{first}\n{second}", t.GetText([t.Everything()]), why);
        }

        // 보통 셸의 줄 끝은 정확히 안다 — 인증서·base64 의 줄이 화면 폭과 같아도 붙지 않는다
        var key = Enumerable.Range(0, 3).Select(i => new string((char)('A' + i), 64)).ToArray();
        t = Screen(64, key);
        c.Equal(string.Join('\n', key), t.GetText([t.Everything()]), "화면 폭과 같은 base64");
        t = Screen(128, key.Select(line => line + line).ToArray());
        t.Resize(64, 12);
        c.Equal(string.Join('\n', key.Select(line => line + line)), t.GetText([t.Everything()]), "창을 줄여 폭과 같아진 base64");

        // 빈칸처럼 보이는 글자만 있는 다음 줄
        foreach (var blank in new[] { "\u00a0", "\u3000", "\u00a0 \u00a0" })
        {
            t = Screen(41, "\x1b[?1004h" + full, "  " + blank);
            c.Equal(full, Word(t, 0, 10), "다음 줄이 특수한 빈칸뿐일 때");
        }

        t = Screen(20, "가 https://a.b/0123456789", "뒷줄");
        c.Equal("https://a.b/0123456789", Address(t, 1, 0), "저절로 접힌 주소는 그대로");
    }

    /// <summary>git log 에서 위로 되돌아간 화면(less) — 줄마다 커서를 옮겨 그려서 접힌 표시도 줄바꿈도 없다.</summary>
    public static void PagedBack(Checker c)
    {
        const string address = "https://github.com/example/project/issues/12/comments/987654321/attachments/file-12.txt";
        var t = Checker.Term(40, 8);
        foreach (var line in new[] { address[80..] + "\x1b[m\r\n", address[40..80] + "\x1b[m", address[..40] + "\x1b[m", "see\x1b[m\r\n" })
            Checker.Feed(t, "\r\x1b[K\x1b[H\x1bM" + line + "\x1b[8;1H\r\x1b[K:\x1b[K");
        c.Equal(address, Address(t, 1, 5), "첫 줄");
        c.Equal(address, Address(t, 2, 5), "가운데 줄");
        c.Equal(address, Address(t, 3, 5), "끝 줄");
        c.Equal(1, t.Links().Count, "모아 볼 때도 하나");
    }

    /// <summary>같은 링크가 앞줄 끝과 다음 줄 가운데에 있다 — 그 사이의 글과 링크는 그대로다.</summary>
    public static void SameLinkTwice(Checker c)
    {
        static string Linked(string address, string text) => $"\x1b]8;id=1;{address}\x07{text}\x1b]8;;\x07";
        var t = Checker.Term(20, 4);
        Checker.Feed(t, "see the docs " + Linked("https://a.b/1", "install") + "\r\n  " + Linked("https://a.b/2", "둘") + " and " + Linked("https://a.b/1", "install") + " 뒤");
        c.Equal('l', t.GetAbsoluteLine(t.AbsoluteRow(0, 0))!.Cells[^1].Rune, "링크가 앞줄 끝에 닿았다");
        c.Equal("see the docs install\n  둘 and install 뒤", t.GetText([t.Everything()]), "사이의 글이 빠지지 않는다");
        c.Equal("https://a.b/2", Address(t, 1, 2), "사이의 다른 링크");
        c.Equal("https://a.b/1 https://a.b/2", string.Join(' ', t.Links().Select(l => l.Address.OriginalString).Order()), "모아 보기");

        // 이은 줄에서 건너뛴 칸(들여쓰기)에도 링크가 걸려 있을 수 있다
        t = Checker.Term(20, 4);
        Checker.Feed(t, "0123456789012345" + Linked("https://a.b/1", "4567") + "\r\n" + Linked("https://a.b/2", "  ") + Linked("https://a.b/1", "89"));
        for (var col = 0; col < 20; col++) _ = At(t, 1, col);
        c.Equal("https://a.b/1", Address(t, 1, 3), "들여 쓴 다음 줄의 링크");
    }

    /// <summary>링크가 많은 로그 — 한 번만 훑는다.</summary>
    public static void ManyLinks(Checker c)
    {
        var t = Checker.Term(80, 24);
        var log = new System.Text.StringBuilder();
        for (var i = 0; i < 3000; i++) log.Append($"GET https://a.b/{i} https://a.b/same 200 {new string('h', 40)}\r\n");
        Checker.Feed(t, log.ToString());
        var watch = System.Diagnostics.Stopwatch.StartNew();
        var links = t.Links();
        c.Is(links.Count > 1000 && links[0].Address.OriginalString.EndsWith("/same") && watch.ElapsedMilliseconds < 5000, "링크 수천 개", $"{links.Count}개 · {watch.ElapsedMilliseconds}ms");
    }

    /// <summary>출력에 나온 링크 모으기 — 새것부터, 지난 출력까지.</summary>
    public static void Collected(Checker c)
    {
        var t = Checker.Term(30, 3);
        Checker.Feed(t, "http://a.b/1 https://a.b/2\r\n\x1b]8;;https://a.b/3\x1b\\문서\x1b]8;;\x1b\\\r\nhtml\r\nhttps://a.b/1#x\r\nhttps://a.b/2\r\n끝");
        c.Equal("https://a.b/2 https://a.b/1#x https://a.b/3 http://a.b/1", string.Join(' ', t.Links().Select(l => l.Address.OriginalString)), "새것부터, 겹치면 한 번");
        c.Is(t.Links()[2].IsHidden, "글에 걸어 둔 주소도");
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
