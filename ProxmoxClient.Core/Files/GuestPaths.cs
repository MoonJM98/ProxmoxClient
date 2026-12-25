namespace ProxmoxClient.Core.Files;

/// <summary>게스트 POSIX 경로('/' 구분) 다루기 — 링크는 풀지 않는다(게스트 쪽에서 푼다).</summary>
public static class GuestPaths
{
    public static string Combine(string directory, string name)
    {
        return directory.EndsWith('/') ? directory + name : directory + "/" + name;
    }

    public static string Parent(string directory)
    {
        var normal = Normalize(directory);
        var cut = normal.LastIndexOf('/');
        return cut <= 0 ? "/" : normal[..cut];
    }

    /// <summary>링크 대상 — 절대 경로면 그대로, 상대 경로면 담긴 폴더 기준.</summary>
    public static string ResolveLink(string directory, GuestFileEntry link)
    {
        var target = link.LinkTarget ?? string.Empty;
        return Normalize(target.StartsWith('/') ? target : Combine(directory, target));
    }

    /// <summary>"." ".." 과 겹 슬래시를 정리한 절대 경로.</summary>
    public static string Normalize(string path)
    {
        var parts = new List<string>();
        foreach (var part in path.Split('/', StringSplitOptions.RemoveEmptyEntries))
        {
            if (part == ".") continue;
            if (part == "..")
            {
                if (parts.Count > 0) parts.RemoveAt(parts.Count - 1);
                continue;
            }

            parts.Add(part);
        }

        return "/" + string.Join('/', parts);
    }

    /// <summary>/폴더 · C:\폴더 · \\서버\공유 — 셸에서 쓰는 ~ 나 지금 폴더 기준의 이름은 파일을 다루는 쪽이 모른다.</summary>
    public static bool IsFull(string path)
    {
        return path.StartsWith('/') || path.StartsWith(@"\\") || path is [_, ':', '\\' or '/', ..];
    }

    /// <summary>그 기기에서 쓰는 모양 — Windows 의 SFTP 는 C:\폴더 를 /C:/폴더 로 쓴다.</summary>
    public static string Native(string path)
    {
        return path is ['/', _, ':', '/', ..] ? path[1..].Replace('/', '\\') : path;
    }

    /// <summary>
    ///     셸 명령 줄에 그대로 넣을 수 있는 절대 경로 — 빈칸 같은 글자가 있으면 따옴표로 감싼다(Windows 경로는 큰따옴표).
    /// </summary>
    public static string Quote(string path)
    {
        var posix = path.StartsWith('/');
        var plain = posix ? "/._-+=:@%," : "\\._-+=:@,";
        if (path.All(c => char.IsLetterOrDigit(c) || plain.Contains(c))) return path;

        return posix ? "'" + path.Replace("'", "'\\''") + "'" : $"\"{path}\"";
    }

    /// <summary>
    ///     폴더에 없는 이름 — 있으면 확장자 앞에 -2, -3 … 을 붙인다. 제어 문자는 빼고, 자모로 풀린 한글(맥의 파일 이름)은
    ///     합친다 — Linux 는 이름을 바이트로 견주므로 키로 친 경로와 달라진다.
    /// </summary>
    public static string FreeName(string name, IReadOnlySet<string> taken)
    {
        name = string.Concat(name.EnumerateRunes()).Normalize(); // 짝이 깨진 글자는 먼저 바꿔 둔다 — 있으면 Normalize 가 실패한다
        name = string.Concat(name.Select(c => char.IsControl(c) || c is '/' or '\\' ? '_' : c));
        var extension = Path.GetExtension(name);
        var stem = name[..^extension.Length];
        var free = name;
        for (var i = 2; taken.Contains(free); i++) free = $"{stem}-{i}{extension}";
        return free;
    }

    /// <summary>항목 이름 확인 — 경로 구분자·빈 이름·"."·".." 은 받지 않는다(다른 곳을 건드리지 않게).</summary>
    public static string CheckName(string name)
    {
        if (name.Length == 0 || name is "." or ".." || name.Contains('/') || name.Contains('\0'))
            throw new GuestFileException(Localization.Res.T("GuestFiles_BadName", name));

        return name;
    }
}
