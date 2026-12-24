using System.Net.Sockets;
using System.Text.RegularExpressions;
using ProxmoxClient.Presentation.Guest;
using ProxmoxClient.Presentation.Guest.Tabs;

namespace ProxmoxClient.Presentation.Create;

/// <summary>두 마법사가 함께 쓰는 입력 검사 — 서버가 거절할 값을 미리 막는다. 문제가 있으면 문구, 없으면 null.</summary>
internal static partial class WizardChecks
{
    /// <summary>VM 이름·CT 호스트 이름(PVE dns-name) — 영숫자·하이픈을 점으로 이은 것. 비우면 서버가 정한다.</summary>
    public static string? Name(string name)
    {
        return name.Trim().Length == 0 || IsDnsName(name.Trim()) ? null : UiText.T("Guest2_BadName");
    }

    private static bool IsDnsName(string value)
    {
        return value.Split('.').All(label => label.Length is > 0 and <= 63 && char.IsAsciiLetterOrDigit(label[0])
                                             && char.IsAsciiLetterOrDigit(label[^1])
                                             && label.All(c => char.IsAsciiLetterOrDigit(c) || c == '-'));
    }

    public static string? Tags(string text)
    {
        return GuestTags.Split(text).FirstOrDefault(tag => !GuestTags.IsValid(tag)) is { } bad ? UiText.T("Guest2_TagInvalid", bad) : null;
    }

    /// <summary>SSH 공개 키들(한 줄에 하나) — 서버는 까닭 없이 거절하므로 잘못 고른 개인 키와 다른 줄을 미리 알린다.</summary>
    public static string? SshKeys(string text)
    {
        if (text.Contains("PRIVATE KEY")) return UiText.T("Gs_SshPrivateKey");
        var bad = text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).FirstOrDefault(line => !PublicKey().IsMatch(line));
        return bad is null ? null : UiText.T("Gs_SshBadLine", bad.Length > 40 ? bad[..40] + "…" : bad);
    }

    /// <summary>예: ssh-ed25519 AAAAC3… me@pc — 앞에 authorized_keys 의 옵션이 올 수 있다.</summary>
    [GeneratedRegex(@"^(?!#)(.*\s)?(ssh|ecdsa|sk)-\S+\s+AAAA")]
    private static partial Regex PublicKey();

    /// <summary>디스크 크기(GiB).</summary>
    public static string? Size(string text)
    {
        return GuestInputChecks.TryParseGiB(text, out var gib) && gib is >= 0.001m and <= 131072m ? null : UiText.T("HwEd_DiskSizeRange");
    }

    /// <summary>브리지·VLAN·MAC.</summary>
    public static string? Network(string bridge, string vlan, string mac)
    {
        return bridge.Length == 0 ? UiText.T("Wz_PickBridge") : Vlan(vlan) ?? Mac(mac);
    }

    /// <summary>CT 안에서 보이는 장치 이름(eth0) — 리눅스 장치 이름은 15자까지다.</summary>
    public static string? NetName(string name)
    {
        return name.Trim() is { Length: > 0 and <= 15 } text && text.All(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '-' or '.')
            ? null
            : UiText.T("Guest2_BadNetName");
    }

    public static string? Vlan(string vlan)
    {
        return vlan.Trim().Length == 0 || int.TryParse(vlan, out var tag) && tag is >= 1 and <= 4094 ? null : UiText.T("Wz_VlanRange");
    }

    public static string? Mac(string mac)
    {
        return GuestInputChecks.IsMacOrEmpty(mac) ? null : UiText.T("Wz_BadMac");
    }

    /// <summary>고정 주소 — 비우면 주소 없이 만든다.</summary>
    public static string? Cidr(string ip, AddressFamily family)
    {
        return ip.Trim().Length == 0 || GuestInputChecks.IsCidr(ip.Trim(), family) ? null : UiText.T("Guest2_BadCidr", CidrExample(family));
    }

    public static string CidrExample(AddressFamily family)
    {
        return family == AddressFamily.InterNetwork ? "192.168.1.10/24" : "2001:db8::10/64";
    }

    public static string? Gateway(string gateway, AddressFamily family)
    {
        return gateway.Trim().Length == 0 || GuestInputChecks.IsAddress(gateway.Trim(), family) ? null : UiText.T("NodeNetwork_BadGateway", gateway);
    }

    /// <summary>쉼표·공백·세미콜론으로 나눈 목록(PVE split_list).</summary>
    public static string[] Items(string list)
    {
        return list.Split([' ', ',', ';'], StringSplitOptions.RemoveEmptyEntries);
    }

    public static string? SearchDomain(string domains)
    {
        return Items(domains).FirstOrDefault(domain => !IsDnsName(domain)) is { } bad ? UiText.T("Guest2_BadDomain", bad) : null;
    }

    public static string? DnsServers(string servers)
    {
        // 링크 로컬 주소는 뒤에 %장치 이름이 붙는다(fe80::1%eth0)
        return Items(servers).FirstOrDefault(server => !GuestInputChecks.IsAddress(server, AddressFamily.InterNetwork)
                                                       && !GuestInputChecks.IsAddress(server.Split('%')[0], AddressFamily.InterNetworkV6)) is { } bad
            ? UiText.T("Guest2_BadDns", bad)
            : null;
    }
}
