using System.Globalization;
using System.Text.RegularExpressions;

namespace ProxmoxClient.Core.Profiles;

/// <summary>서버 주소 칸 — 브라우저 주소("https://pve.example:8006/#v1:0")를 그대로 붙여 넣어도 되게 한다.</summary>
public static partial class ServerAddress
{
    /// <summary>호스트와 (적혀 있으면) 포트. 주소로 읽을 수 없는 글(대괄호 없는 IPv6 포함)은 그대로 호스트로 둔다.</summary>
    public static (string Host, int? Port) Parse(string text)
    {
        text = text.Trim();
        var match = Pattern().Match(text);
        if (!match.Success) return (text, null);

        return (match.Groups["host"].Value, int.TryParse(match.Groups["port"].Value, NumberStyles.None,
            CultureInfo.InvariantCulture, out var port)
            ? port
            : null);
    }

    [GeneratedRegex(@"^(?:[a-z][a-z0-9+.-]*://)?(?:[^/?#@]*@)?(?<host>\[[^\]]+\]|[^:/?#\s]+)(?::(?<port>\d{1,5}))?(?:[/?#].*)?$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Pattern();
}
