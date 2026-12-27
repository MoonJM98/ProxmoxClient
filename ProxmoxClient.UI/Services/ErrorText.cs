using System.Net.Http;
using System.Net.Sockets;
using System.Text.RegularExpressions;
using ProxmoxClient.Core.Api;
using ProxmoxClient.UI.Localization;

namespace ProxmoxClient.UI.Services;

/// <summary>실패를 사용자에게 보여 줄 글로 바꾼다. 흔한 것은 앞줄에 쉬운 말로 적고, 서버의 글은 그 아래에 남긴다.</summary>
public static partial class ErrorText
{
    public static string Describe(Exception ex)
    {
        return ex switch
        {
            ProxmoxApiException { IsDigestMismatch: true } => L.T("Digest_Changed"),
            ProxmoxApiException { ReasonPhrase: { } reason, StatusCode: var code } when Plain(reason, code) is { } plain =>
                $"{plain}\n{reason} · HTTP {code}",
            ProxmoxApiException api => api.Message,
            CertificateTrustException trust => trust.Message,
            HttpRequestException { InnerException: SocketException socket } =>
                L.T("Error_Unreachable", socket.Message),
            HttpRequestException http => L.T("Error_Unreachable", http.Message),
            TimeoutException or TaskCanceledException => L.T("Error_Timeout"),
            _ => Explain(ex.Message)
        };
    }

    /// <summary>서버가 적은 실패 까닭(작업의 상태 글) — 흔한 것이면 쉬운 말을 앞줄에 붙인다.</summary>
    public static string Explain(string text)
    {
        return Plain(text) is { } plain ? $"{plain}\n{text}" : text;
    }

    /// <summary>쉬운 말. 모르는 글은 null.</summary>
    private static string? Plain(string text, int code = 0)
    {
        return code switch
        {
            403 => L.T("Error_NoPermission"),
            502 or 503 => L.T("Error_NotReady"),
            595 => L.T("Error_NodeUnreachable"), // pveproxy 가 다른 노드에 잇지 못했다
            _ when LockName().Match(text) is { Success: true } locked => locked.Groups[1].Value == "suspended"
                ? L.T("Error_Hibernated")
                : L.T("Error_GuestLocked", StatusNames.Guest(null, locked.Groups[1].Value)),
            _ when text.Contains(".conf' does not exist") => L.T("Error_GuestGone"),
            _ when text.Contains("can't lock file") || text.Contains("got lock request timeout") => L.T("Error_OtherTask"),
            _ when text.Contains("powerdown failed") => L.T("Error_NotShutDown"),
            _ when code == 504 || text.Contains("got timeout") || text.Contains("timed out") => L.T("Error_NoAnswer"),
            _ => null
        };
    }

    [GeneratedRegex(@" is locked \(([\w-]+)\)")]
    private static partial Regex LockName();
}
