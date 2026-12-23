using System.Globalization;
using ProxmoxClient.Core.Files;
using ProxmoxClient.Presentation.Shared;

namespace ProxmoxClient.Presentation.Files;

/// <summary>게스트 주소·열린 파일 서비스 포트를 미리 알아본 결과(설정 입력 안내·기본 주소용).</summary>
internal sealed record RemoteDetection(IReadOnlyList<string> Addresses, string? Host, IReadOnlySet<int> OpenPorts)
{
    public static readonly RemoteDetection None = new([], null, new HashSet<int>());

    /// <summary>알아본 포트와 이름(설정 입력 안내에 이 순서로).</summary>
    public static readonly (int Port, string Name)[] Services =
    [
        (22, "SSH/SFTP"), (RemoteFileSettings.SmbPort, "SMB"), (RemoteFileSettings.FtpPort, "FTP"),
        (RemoteFileSettings.FtpsImplicitPort, "FTPS")
    ];

    /// <summary>안내 문구 — 게스트 IP 와 열린 포트.</summary>
    public string Summary()
    {
        if (Addresses.Count == 0) return UiText.T("Remote_NoAddress");

        var open = Services.Where(s => OpenPorts.Contains(s.Port)).Select(s => $"{s.Name}({s.Port})").ToList();
        var ports = open.Count > 0 ? UiText.T("Remote_OpenPorts", string.Join(" · ", open)) : UiText.T("Remote_NoOpenPorts");
        return UiText.T("Remote_Detected", string.Join(", ", Addresses)) + "\n" + ports;
    }
}

/// <summary>SMB·FTP 접속 설정 입력 — 앱의 입력 대화상자(<see cref="AppUi.FormAsync" />)로 주소·공유/포트·암호화·사용자·비밀번호·기억을 묻는다.</summary>
internal static class RemoteConnectionForm
{
    /// <summary>설정 입력을 띄운다 — 확인하면 (설정, 입력한 비밀번호), 취소하면 null.</summary>
    public static async Task<(RemoteFileSettings Settings, string Password)?> ShowAsync(object? owner,
        GuestFileTransport transport, string guestTitle, RemoteFileSettings current, RemoteDetection detection)
    {
        var smb = transport == GuestFileTransport.Smb;
        var host = current.Host.Length > 0 ? current.Host : detection.Host ?? string.Empty;
        var fields = new List<FormField>
        {
            // 게스트에서 알아본 IP·열린 포트 — 툴팁이 아니라 위에 바로 보이게(구역 안내 글)
            new() { Key = "guest", LabelKey = "Remote_GuestInfo", Kind = FormFieldKind.Section,
                    Hint = detection.Summary() },
            new() { Key = "host", LabelKey = "Remote_Host", Required = true, Initial = host }
        };
        if (smb)
            fields.Add(new FormField
            {
                Key = "share", LabelKey = "Remote_Share", Required = true, Initial = current.Share,
                Hint = UiText.T("Remote_ShareHint"), Suggest = SmbShareSuggestions
            });
        else
        {
            fields.Add(new FormField
            {
                Key = "port", LabelKey = "Remote_Port", Hint = UiText.T("Remote_PortHint"), Number = NumberRange.Port,
                Initial = current.Port > 0 ? current.Port.ToString(CultureInfo.InvariantCulture) : string.Empty
            });
            fields.Add(new FormField
            {
                Key = "security", LabelKey = "Remote_Security", Kind = FormFieldKind.Choice,
                Initial = current.Security.ToString(),
                Choices =
                [
                    (nameof(FtpSecurity.Explicit), UiText.T("Remote_SecExplicit")),
                    (nameof(FtpSecurity.Implicit), UiText.T("Remote_SecImplicit")),
                    (nameof(FtpSecurity.None), UiText.T("Remote_SecNone"))
                ]
            });
        }

        fields.AddRange(CredentialFields(smb, current));
        var title = UiText.T(smb ? "Remote_SmbTitle" : "Remote_FtpTitle", guestTitle);
        var r = await AppUi.FormAsync(owner, title, fields, Validate);
        if (r is null) return null;

        var settings = new RemoteFileSettings
        {
            Host = r["host"], Share = r.GetValueOrDefault("share", string.Empty),
            Port = int.TryParse(r.GetValueOrDefault("port"), out var port) ? port : 0,
            Security = Enum.TryParse<FtpSecurity>(r.GetValueOrDefault("security"), out var security)
                ? security
                : FtpSecurity.Explicit,
            UserName = r["user"], RememberPassword = r["remember"] == "1"
        }.Normalize();
        return (settings, r["password"]);
    }

    /// <summary>공유 이름 고르기 — 지금 적은 주소·사용자·비밀번호로 서버의 공유 목록을 묻는다.</summary>
    private static async Task<IReadOnlyList<(string Value, string Description)>> SmbShareSuggestions(
        IReadOnlyDictionary<string, string> values)
    {
        var host = values.GetValueOrDefault("host", string.Empty).Trim();
        if (host.Length == 0) return [];

        var user = values.GetValueOrDefault("user", string.Empty).Trim();
        var password = values.GetValueOrDefault("password", string.Empty);
        var shares = await SmbShares.ListAsync(host, user, password.Length > 0 ? password : null);
        return shares.Select(s => (s.Name, s.Remark)).ToList();
    }

    private static IEnumerable<FormField> CredentialFields(bool smb, RemoteFileSettings current) =>
    [
        new() { Key = "user", LabelKey = "Remote_User", Initial = current.UserName,
                Hint = UiText.T(smb ? "Remote_UserHintSmb" : "Remote_UserHintFtp") },
        new() { Key = "password", LabelKey = "Remote_Password", Kind = FormFieldKind.Password,
                Hint = UiText.T("Remote_PasswordHint") },
        new() { Key = "remember", LabelKey = "Remote_Remember", Kind = FormFieldKind.Bool,
                Initial = current.RememberPassword ? "1" : "0" }
    ];

    private static string? Validate(IReadOnlyDictionary<string, string> values)
    {
        if (string.IsNullOrWhiteSpace(values["host"])) return UiText.T("Remote_BadHost");
        if (values.TryGetValue("share", out var share) && string.IsNullOrWhiteSpace(share))
            return UiText.T("Remote_BadShare");
        if (values.TryGetValue("port", out var port) && port.Trim().Length > 0
                                                     && !(int.TryParse(port, out var p) && p is >= 1 and <= 65535))
            return UiText.T("Remote_BadPort");
        return values["password"].Length > 1280 ? UiText.T("Sftp_PasswordLong") : null;
    }

    /// <summary>접속할 때 비밀번호를 묻는다 — (비밀번호, 기억) 또는 취소면 null.</summary>
    public static async Task<(string Password, bool Remember)?> AskPasswordAsync(object? owner,
        RemoteFileSettings settings, bool failed)
    {
        var title = UiText.T(failed ? "Remote_AuthFailed" : "Remote_PasswordFor", settings.UserName, settings.Host);
        var r = await AppUi.FormAsync(owner, title,
        [
            new() { Key = "password", LabelKey = "Remote_Password", Kind = FormFieldKind.Password },
            new() { Key = "remember", LabelKey = "Remote_Remember", Kind = FormFieldKind.Bool,
                    Initial = settings.RememberPassword ? "1" : "0" }
        ], v => v["password"].Length > 1280 ? UiText.T("Sftp_PasswordLong") : null);
        return r is null ? null : (r["password"], r["remember"] == "1");
    }
}
