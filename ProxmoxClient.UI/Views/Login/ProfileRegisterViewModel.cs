using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ProxmoxClient.Core.Api;
using ProxmoxClient.Core.Profiles;
using ProxmoxClient.UI.Localization;
using ProxmoxClient.UI.Services;
using ProxmoxClient.UI.ViewModels;
using ProxmoxClient.UI.Views.Shared;

namespace ProxmoxClient.UI.Views.Login;

/// <summary>
///     "새 서버 등록"(WPF ProfileRegisterWindow) — 주소를 확인한 뒤에만 등록할 수 있다.
///     아이디·비밀번호는 받지 않는다(로그인 화면에서 입력).
/// </summary>
public sealed partial class ProfileRegisterViewModel(Action<ConnectionProfile>? registered) : StatusViewModelBase, IUnsavedChanges
{
    private const string DefaultPort = "8006";

    /// <summary>확인이 끝난 서버 — 주소를 고치면 지운다(확인하지 않은 주소나 고치기 전 주소가 등록되지 않게).</summary>
    private ConnectionProfile? _verified;

    /// <summary>주소 칸을 고칠 때마다 오른다 — 확인하는 동안 고쳤는지 안다.</summary>
    private int _edits;

    [ObservableProperty] public partial string Name { get; set; } = string.Empty;

    [ObservableProperty] public partial string Host { get; set; } = string.Empty;

    [ObservableProperty] public partial string Port { get; set; } = DefaultPort;

    [ObservableProperty] public partial bool SelfSigned { get; set; } = true;

    /// <summary>두 칸부터 묻는다 — 입력 창(<see cref="FormSheet.HasDraft" />)과 같다.</summary>
    public bool HasUnsavedChanges => new[] { Name.Length > 0, Host.Length > 0, Port != DefaultPort, !SelfSigned }.Count(edited => edited) > 1;

    /// <summary>화면째 버린다.</summary>
    public void DiscardChanges()
    {
    }

    [ObservableProperty] public partial bool IsVerifying { get; set; }

    [ObservableProperty] public partial bool ServerInfoVisible { get; set; }

    [ObservableProperty] public partial string ServerInfo { get; set; } = string.Empty;

    [ObservableProperty] public partial string AuthTypes { get; set; } = string.Empty;

    /// <summary>등록 단추 — 확인이 끝난 뒤에만 켠다(WPF BtnRegister.IsEnabled).</summary>
    [ObservableProperty] public partial bool CanRegister { get; set; }

    partial void OnPortChanged(string value)
    {
        // WPF 의 정수 입력 칸처럼 숫자만 받는다
        var digits = new string(value.Where(char.IsAsciiDigit).ToArray());
        if (digits != value) Port = digits;
        else Unverify();
    }

    partial void OnHostChanged(string value) => Unverify();

    partial void OnSelfSignedChanged(bool value) => Unverify();

    /// <summary>주소가 바뀌었거나 화면을 떠났다 — 확인한 것도, 확인하는 중인 것도 버린다.</summary>
    internal void Unverify()
    {
        _edits++;
        _verified = null;
        CanRegister = false;
        ServerInfoVisible = false;
        ShowStatus(string.Empty);
    }

    [RelayCommand]
    private async Task Verify()
    {
        if (IsVerifying) return;

        // 브라우저 주소를 그대로 붙여 넣어도 호스트와 포트만 남긴다
        var (host, typedPort) = ServerAddress.Parse(Host);
        Host = host;
        if (typedPort is not null) Port = typedPort.Value.ToString();
        if (host.Length == 0)
        {
            ShowStatus(L.T("ProfileRegisterWindow_M01"), StatusLevel.Error);
            return;
        }

        if (!int.TryParse(Port, out var port) || port is < 1 or > 65535)
        {
            ShowStatus(L.T("ProfileRegisterWindow_M02"), StatusLevel.Error);
            return;
        }

        Unverify();
        var edits = _edits;
        IsVerifying = true;
        ShowStatus(L.T("ProfileRegisterWindow_M03"));
        var probe = new ConnectionProfile { Host = host, Port = port, AcceptSelfSignedCertificate = SelfSigned };
        try
        {
            using var client = new ProxmoxApiClient(probe);
            // 첫 연결 — 자체 서명 인증서면 지문을 확인받고, 신뢰한 지문을 등록할 프로필에 담는다
            var domains = await LoginTrust.GetRealmsAsync(client,
                async rejection => edits == _edits && await LoginTrust.ConfirmAsync(rejection, probe));
            var version = await ReadVersionAsync(client);
            if (edits != _edits) return;

            _verified = probe;
            ServerInfo = domains.Count == 0 ? $"{host}:{port}" : $"{version} · {host}:{port}";
            AuthTypes = L.T("ProfileRegister_AuthTypes", domains.Count == 0
                ? L.T("ProfileRegister_AuthUnknown")
                : string.Join(", ", domains
                    .OrderByDescending(d => d.IsDefault)
                    .ThenBy(d => d.Realm, StringComparer.OrdinalIgnoreCase)
                    .Select(d => d.DisplayLabel)));
            ServerInfoVisible = true;
            CanRegister = true;
            // 인증 영역은 로그인 없이도 주므로, 못 받았으면 다른 서버일 수 있다
            if (domains.Count == 0) ShowStatus(L.T("Access_NotPve"), StatusLevel.Warning);
            else ShowStatus(L.T("ProfileRegisterWindow_M04"), StatusLevel.Good);
        }
        catch (Exception ex)
        {
            if (edits == _edits) ShowStatus(L.T("ProfileRegisterWindow_M05", ErrorText.Describe(ex)), StatusLevel.Error);
        }
        finally
        {
            IsVerifying = false;
        }
    }

    /// <summary>"Proxmox VE 9.0" — 버전은 로그인해야 알려 주는 서버가 있어 못 읽으면 이름만.</summary>
    private static async Task<string> ReadVersionAsync(ProxmoxApiClient client)
    {
        try
        {
            return $"Proxmox VE {(await client.GetVersionAsync()).Version}";
        }
        catch (ProxmoxApiException)
        {
            return "Proxmox VE";
        }
    }

    [RelayCommand]
    private async Task Register()
    {
        if (_verified is not { } profile) return;

        profile.Name = string.IsNullOrWhiteSpace(Name) ? profile.Host : Name.Trim();
        if (!await TryAsync(() => AppServices.Profiles.SaveAsync(profile))) return;

        registered?.Invoke(profile);
        await AppServices.Navigator.PopAsync();
    }

    [RelayCommand]
    private Task Close() => AppServices.Navigator.PopAsync();
}
