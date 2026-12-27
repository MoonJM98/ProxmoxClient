using ProxmoxClient.UI.Views.Terminal;

/// <summary>고르는 단위(단어·줄·네모·모두)와 고른 글 — 저절로 접힌 줄은 이어진 한 줄이다.</summary>
public static class SelectionTests
{
    private static string Word(TerminalBuffer t, int row, int col)
    {
        return t.WordAt((t.AbsoluteRow(row, 0), col)) is { } word ? t.GetText([word]) : "";
    }

    public static void Words(Checker c)
    {
        var t = Checker.Term(60);
        Checker.Feed(t, "root@pve1:~# cat /etc/pve/qemu-server/100.conf | grep 'net0'\r\n");
        c.Equal("root@pve1:~", Word(t, 0, 3), "프롬프트");
        c.Equal("/etc/pve/qemu-server/100.conf", Word(t, 0, 30), "경로는 통째로");
        c.Equal("|", Word(t, 0, 47), "기호는 그 글자만");
        c.Equal("net0", Word(t, 0, 56), "따옴표는 뺀다");
        c.Equal("", Word(t, 0, 12), "빈칸은 고르지 않는다");
        Checker.Feed(t, "├─a.txt│한글 이름│ /etc/hosts. src/a.cs:12: 끝");
        c.Equal("a.txt", Word(t, 1, 3), "표의 선은 단어가 아니다");
        c.Equal("한글", Word(t, 1, 9), "넓은 글자의 뒤 칸을 눌러도");
        c.Equal("/etc/hosts", Word(t, 1, 22), "문장 끝의 마침표는 뺀다");
        c.Equal("src/a.cs:12", Word(t, 1, 34), "grep 의 '파일:줄:'");
    }

    public static void WrappedWord(Checker c)
    {
        var t = Checker.Term(10);
        Checker.Feed(t, "cd /var/lib/vz/images/100 ok\r\n다음");
        c.Equal("/var/lib/vz/images/100", Word(t, 1, 4), "접힌 경로를 통째로, 줄바꿈 없이");
        c.Equal("/var/lib/vz/images/100", Word(t, 0, 3), "첫 줄에서 눌러도");
        c.Equal("ok", Word(t, 2, 7), "이어서 온 단어");
        Checker.Feed(t, "\r\nhttps://a.b/c?d=1&e=2#f 뒤");
        c.Equal("https://a.b/c?d=1&e=2#f", Word(t, 4, 1), "접힌 주소를 통째로");
    }

    /// <summary>답변 속 명령·코드 — 들여 쓴 만큼 당기고, 한 줄로 잇는다.</summary>
    public static void Pasteable(Checker c)
    {
        c.Equal("def f():\n    return 1\n\nf()", TerminalView.Unindent("def f():\n      return 1\n\n  f()", 2), "첫 줄만큼 당긴다");
        c.Equal("a\n  b\nc", TerminalView.Unindent("a\n  b\nc", 2), "덜 들여 쓴 줄이 있으면 그대로");
        c.Equal("a\n  b", TerminalView.Unindent("a\n  b", 0), "줄 처음부터 골랐으면 그대로");
    }

    /// <summary>
    ///     엔터와 화면 폭 때문에 나뉜 줄 가리기 — 보통 셸은 정확히 알고, 스스로 줄을 나누는 프로그램은 짐작한다(↵ 빈칸 · ␣ 낱말 사이 · ~ 글자 사이).
    /// </summary>
    public static void Breaks(Checker c)
    {
        string Copy(int columns, params string[] lines)
        {
            var t = Checker.Term(columns, 12);
            Checker.Feed(t, string.Join("\r\n", lines));
            return t.GetText([t.Everything()], true).Replace('\n', '↵').Replace(TerminalBuffer.SpaceBreak, '␣').Replace(TerminalBuffer.EdgeBreak, '~');
        }

        const string full = "\x1b[?1049h\x1b[H";
        c.Equal("rm -rf /srv/old-files /srv/a↵ls /srv", Copy(20, "rm -rf /srv/old-files /srv/a", "ls /srv"), "보통 셸: 저절로 접힌 줄은 잇고 엔터는 그대로");
        c.Equal("rm -rf /srv/old↵ls-everything", Copy(20, "rm -rf /srv/old", "ls-everything"), "보통 셸: 다음 낱말이 넘쳤을 자리여도 받은 것은 엔터다");
        c.Equal("● VM 101이 느려진␣  까닭은 디스크입니다.↵  확인하세요.", Copy(20, full + "● VM 101이 느려진", "  까닭은 디스크입니다.", "  확인하세요."), "문단을 낱말 사이에서 나눴다");
        c.Equal("  - 처음 한 번은␣    전체 백업이라␣    오래 걸립니다.↵  - 용량은 충분하다", Copy(20, full + "  - 처음 한 번은", "    전체 백업이라", "    오래 걸립니다.", "  - 용량은 충분하다"), "목록: 새 항목은 엔터");
        c.Equal("  pvesm add nfs nas␣  --port 2049↵  ls", Copy(20, full + "  pvesm add nfs nas", "  --port 2049", "  ls"), "명령: 옵션부터 다음 줄로 넘긴 것은 잇는다");
        c.Equal("  while started <␣  limit:↵      sleep(5)", Copy(20, full + "  while started <", "  limit:", "      sleep(5)"), "더 들여 쓴 줄은 새 줄");
        c.Equal("▎ 백업 중에 노드를␣▎ 다시 켜지 마세요", Copy(20, full + "▎ 백업 중에 노드를", "▎ 다시 켜지 마세요"), "인용문");
        c.Equal("│ pve1 │ 1.2 TB   │↵│ pve2 │ 820 GB   │", Copy(20, full + "│ pve1 │ 1.2 TB   │", "│ pve2 │ 820 GB   │"), "표");
        c.Equal("Dec 27 02:00 started↵Dec 27 02:01 stopped", Copy(20, full + "Dec 27 02:00 started", "Dec 27 02:01 stopped"), "같은 말로 시작하는 줄(로그)");
        c.Equal("x = compute(alpha, b~eta)", Copy(20, full + "x = compute(alpha, b", "eta)"), "vim 은 화면 끝에서 글자를 끊는다");
        c.Equal("codex 가 스스로 나눈␣줄", Copy(20, "\x1b[?1004h" + "codex 가 스스로 나눈", "줄"), "보통 화면에서 도는 프로그램(포커스를 묻는다)");
    }

    /// <summary>Claude Code 가 떠 있는지는 창 제목으로 안다.</summary>
    public static void ClaudeCode(Checker c)
    {
        var t = Checker.Term();
        void After(string output, bool expected, string why)
        {
            Checker.Feed(t, output);
            c.Equal(expected, t.IsClaudeCode, why);
        }

        After("\x1b]0;Claude Code\x07\x1b[?1049h", false, "아직 뜨는 중");
        After("\x1b]0;✳ Claude Code\x07", true, "✳ 로 시작한다");
        After("\x1b]0;◐ 백업 점검\x07", true, "일하는 동안");
        After("\x1b[?1049l", false, "나왔다");
        After("\x1b[?1049h\x1b]2;✳ 백업\x07\x1b]2;root@pve1: ~\x07", false, "다른 프로그램이 제목을 바꿨다");
    }

    /// <summary>마지막으로 실행한 명령의 결과만 — 명령 줄과 지금 프롬프트는 뺀다.</summary>
    public static void LastOutput(Checker c)
    {
        var t = Checker.Term(20, 5);
        Run("ls", "\r\na.txt\r\nb.txt\r\n");
        Checker.Feed(t, "$ ");
        c.Equal(("ls", "a.txt\nb.txt"), t.LastOutput(), "결과");
        Run("cd /tmp", "\r\n");
        Checker.Feed(t, "$ ec");
        c.Equal(("ls", "a.txt\nb.txt"), t.LastOutput(), "결과가 없는 명령은 건너뛴다");
        Checker.Feed(t, "\r\x1b[K");
        Run("echo 0123456789 0123456789", "\r\n1\r\n\r\n2\r\n3\r\n4\r\n5\r\n");
        c.Equal(("echo 0123456789 0123456789", "1\n\n2\n3\n4\n5"), t.LastOutput(), "접힌 명령, 화면 밖으로 밀린 결과, 아직 도는 명령");
        t.Resize(12, 5);
        c.Equal(("echo 0123456789 0123456789", "1\n\n2\n3\n4\n5"), t.LastOutput(), "좁혀도");
        t.Resize(60, 9);
        c.Equal(("echo 0123456789 0123456789", "1\n\n2\n3\n4\n5"), t.LastOutput(), "넓혀도");
        Checker.Feed(t, "$ \x1b[?1049h화면");
        c.Is(t.LastOutput() is null, "전체 화면 프로그램에서는 없다");
        Checker.Feed(t, "\x1b[?1049l\x1b[H\x1b[2J\x1b[3J$ ");
        c.Is(t.LastOutput() is null, "clear 로 지웠으면 없다");

        void Run(string command, string output)
        {
            Checker.Feed(t, (t.CursorX == 0 ? "$ " : "") + command);
            t.MarkCommand();
            Checker.Feed(t, output);
        }
    }

    public static void Lines(Checker c)
    {
        var t = Checker.Term(10);
        Checker.Feed(t, "앞\r\nabcdefghijklmno\r\n뒤");
        var line = t.LineAt(t.AbsoluteRow(2, 0));
        c.Equal("abcdefghijklmno", t.GetText([line]), "접힌 줄은 한 줄");
        c.Equal((t.AbsoluteRow(1, 0), t.AbsoluteRow(2, 0)), (line.Start.Row, line.End.Row), "두 행에 걸친다");
    }

    /// <summary>이어지던 줄이 바뀌면(vim 의 :set nowrap·줄 지우기) 더는 앞줄에 붙지 않는다.</summary>
    public static void Unwrapped(Checker c)
    {
        string All(TerminalBuffer t) => t.GetText([t.Everything()]);
        TerminalBuffer Wrapped()
        {
            var t = Checker.Term(10, 5);
            Checker.Feed(t, "0123456789abc\r\n뒤");
            return t;
        }

        var t = Wrapped();
        c.Equal("0123456789abc\n뒤", All(t), "처음");
        Checker.Feed(t, "\x1b[H9876543210\x1b[2;1Hxyz");
        c.Equal("9876543210\nxyz\n뒤", All(t), "줄을 꽉 채워 덮어쓰기");
        Checker.Feed(t, "\x1b[Habcdefghijk");
        c.Equal("abcdefghijkyz\n뒤", All(t), "다시 넘치게 쓰면 이어진다");
        t = Wrapped();
        Checker.Feed(t, "\x1b[1;10H\x1b[X");
        c.Equal("012345678\nabc\n뒤", All(t), "마지막 칸 지우기");
        t = Wrapped();
        Checker.Feed(t, "\x1b[2;1H\x1b[Lnew");
        c.Equal("0123456789\nnew\nabc\n뒤", All(t), "사이에 줄 끼우기");
        t = Wrapped();
        Checker.Feed(t, "\x1b[2;1H\x1b[M");
        c.Equal("0123456789\n뒤", All(t), "이어진 줄 지우기");
        t = Checker.Term(10, 3);
        Checker.Feed(t, "0123456789abc\r\n1\r\n2\x1b[H\x1b[2J$ ls");
        c.Equal("0123456789\n$ ls", All(t), "앞부분이 지난 출력으로 넘어간 뒤 Ctrl+L");

        // vim — 줄을 넘기면 넘어간 첫 칸을 한 번 더 쓰고, 화면에서 바뀌지 않은 앞줄은 다시 쓰지 않는다
        t = Checker.Term(10, 5);
        Checker.Feed(t, "\x1b[?1049h\x1b[H01234567899\x1b[2;1Habc");
        c.Equal("0123456789abc", All(t), "vim 의 접힌 줄");
        Checker.Feed(t, "\x1b[5;1H:nowrap\r\x1b[2;1HABC");
        c.Equal("0123456789\nABC\n\n\n:nowrap", All(t), "vim 에서 접기를 끈 뒤");
    }

    /// <summary>vim·less 를 열었을 때 그 첫 줄은 지난 출력의 접힌 줄에 이어진 것이 아니다.</summary>
    public static void AlternateTop(Checker c)
    {
        var t = Checker.Term(10, 3);
        Checker.Feed(t, "0123456789abc\r\n1\r\n2\x1b[?1049h\x1b[Hvim");
        c.Equal("vim", Word(t, 0, 1), "단어");
        c.Equal("vim", t.GetText([t.LineAt(t.AbsoluteRow(0, 0))]), "줄");
        Checker.Feed(t, "\x1b[?1049l");
        c.Equal("0123456789abc", Word(t, 0, 1), "닫으면 다시 이어진다");
    }

    /// <summary>넓은 글자가 줄 끝에 들어가지 않으면 한 칸을 비우고 다음 줄로 간다 — 그 칸은 글이 아니다.</summary>
    public static void WideWrap(Checker c)
    {
        var t = Checker.Term(5, 4);
        Checker.Feed(t, "한글한글한글 a b");
        c.Equal("한글한글한글 a b", t.GetText([t.LineAt(t.AbsoluteRow(0, 0))]), "접힌 곳에 빈칸이 끼지 않는다");
        c.Equal("한글한글한글", Word(t, 0, 0), "단어도 이어진다");
        c.Equal("한글한글한글 a b", TerminalAssist.CursorLine(t).Text, "명령 기록");
        c.Is(t.WordAt((t.AbsoluteRow(0, 0), 4)) is null, "비운 칸은 빈칸");
    }

    public static void Block(Checker c)
    {
        var t = Checker.Term(12, 4);
        Checker.Feed(t, "NAME  STATE\r\nweb   run\r\n한글명 stop\r\ndb");
        var top = t.AbsoluteRow(0, 0);
        c.Equal("STATE\nrun\n stop\n", t.GetText(t.Block((top, 6), (top + 3, 11))), "열만 — 짧은 줄은 빈 줄");
        c.Equal("STATE\nrun\n stop\n", t.GetText(t.Block((top + 3, 11), (top, 6))), "아래에서 위로 끌어도");
        c.Equal("AM\neb\n한글", t.GetText(t.Block((top, 1), (top + 2, 2))), "반쪽만 걸친 넓은 글자는 온전히");
    }

    public static void Everything(Checker c)
    {
        var t = Checker.Term(10, 3);
        for (var i = 1; i <= 5; i++) Checker.Feed(t, $"{i}\r\n");
        c.Equal("1\n2\n3\n4\n5", t.GetText([t.Everything()]), "지난 출력부터 글이 있는 마지막 줄까지");
        Checker.Feed(t, "\x1b[?1049h\x1b[Hvim");
        c.Equal("vim", t.GetText([t.Everything()]), "대체 화면은 보이는 것만");
        c.Equal("1\n2\n3\n4\n5\nvim", t.GetAllText(), "전체 복사·저장에는 그 뒤에 가려진 화면도");
        Checker.Feed(t, "\x1b[?1049l");
        c.Equal("1\n2\n3\n4\n5", t.GetAllText(), "닫으면 지난 출력부터 그대로");
    }
}
