using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ProxmoxClient.Core.Api;
using ProxmoxClient.Core.Models;
using ProxmoxClient.Core.Profiles;
using ProxmoxClient.Core.Vpn;
using ProxmoxClient.UI.Localization;
using ProxmoxClient.UI.Platform;
using ProxmoxClient.UI.Services;
using ProxmoxClient.UI.Views.Login;

namespace ProxmoxClient.UI.ViewModels;

/// <summary>
///     데스크톱 로그인 화면(WPF LoginWindow) 상태 — 저장된 서버 고르기, 아이디·비밀번호·인증 영역 또는 API 토큰, 로그인.
///     연결 자체는 기존 <see cref="ProfilesViewModel" /> 의 로그인(<c>LoginAsync</c>: 인증서 확인·쓰기 확인·권한 미리 읽기)을 그대로 쓴다.
/// </summary>
public sealed partial class ProfilesViewModel
{
    /// <summary>서버가 인증 영역을 못 돌려줄 때 쓰는 기본값(WPF 와 같다).</summary>
    private static readonly IReadOnlyList<PveAuthDomain> DefaultRealms =
    [
        new() { Realm = "pam", Type = "pam" },
        new() { Realm = "pve", Type = "pve" }
    ];

    private readonly LastLoginStore _lastLoginStore = new();
    private LastLogin? _lastLogin;

    /// <summary>마지막으로 고른 서버 — 목록을 다시 읽어도 같은 서버를 고른다(WPF ReloadAfterManagerAsync).</summary>
    private Guid? _rememberedServerId;

    /// <summary>최신 인증 영역 요청만 반영 — 서버를 빠르게 바꿀 때 이전 응답이 나중에 도착해 목록을 덮지 않도록.</summary>
    private int _realmRequestId;

    /// <summary>고른 서버·방식으로 저장해 둔 비밀값(없으면 null).</summary>
    private string? _savedSecret;

    /// <summary>진행 중인 로그인(브라우저 로그인 대기 포함) — [취소]를 누르거나 화면을 떠나면 멈춘다.</summary>
    private CancellationTokenSource? _signIn;

    /// <summary>입력할 칸으로 포커스를 옮겨 달라는 요청 — true 면 사용자(토큰 ID) 칸, false 면 비밀번호 칸.</summary>
    public event Action<bool>? EntryRequested;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowCredentials), nameof(CanSignIn))]
    public partial ProfileItem? SelectedServer { get; set; }

    /// <summary>자격 증명 칸은 서버를 고른 뒤에만 보인다(WPF CredentialPanel).</summary>
    public bool ShowCredentials => SelectedServer is not null;

    /// <summary>인증 영역 목록(서버에서 받은 것, 못 받으면 pam/pve).</summary>
    public ObservableCollection<PveAuthDomain> Realms { get; } = [];

    /// <summary>서버가 준 영역들 — 못 받았으면 null.</summary>
    private IReadOnlyList<string>? _serverRealms;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsOpenIdRealm), nameof(IsUserEntryVisible), nameof(IsSecretEntryVisible), nameof(OpenIdHint))]
    public partial PveAuthDomain? SelectedRealm { get; set; }

    /// <summary>비밀번호 대신 API 토큰으로 로그인 — 처음 값은 이 서버에 마지막으로 쓴 방식.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsPasswordLogin), nameof(IsOpenIdRealm), nameof(IsUserEntryVisible), nameof(IsSecretEntryVisible),
        nameof(OpenIdHint), nameof(SecretLabel))]
    public partial bool IsTokenLogin { get; set; }

    public bool IsPasswordLogin
    {
        get => !IsTokenLogin;
        set => IsTokenLogin = !value;
    }

    public bool IsOpenIdRealm => !IsTokenLogin && SelectedRealm?.Type == "openid";

    /// <summary>OpenID 영역이면 아이디·비밀번호 칸을 숨긴다 — 누구인지는 브라우저 로그인이 정한다.</summary>
    public bool IsUserEntryVisible => IsPasswordLogin && !IsOpenIdRealm;

    public bool IsSecretEntryVisible => !IsOpenIdRealm;

    /// <summary>OpenID 영역일 때 리디렉션 주소 안내.</summary>
    public string OpenIdHint => IsOpenIdRealm ? L.T("OpenId_Hint", OpenIdFlow.RedirectUrl) : string.Empty;

    [ObservableProperty] public partial string UserText { get; set; } = string.Empty;

    [ObservableProperty] public partial string TokenIdText { get; set; } = string.Empty;

    /// <summary>비밀번호 또는 토큰 비밀값.</summary>
    [ObservableProperty] public partial string LoginPassword { get; set; } = string.Empty;

    /// <summary>저장된 것과 다르게 적어 둔 것이 있다 — 화면을 새로 만들면 사라진다.</summary>
    public bool HasTyped => SelectedServer is { Profile: var profile }
                            && (LoginPassword != (_savedSecret ?? string.Empty) || UserText != UserId.Split(profile.UserName).Name
                                                                               || TokenIdText != (profile.ApiTokenId ?? string.Empty));

    public string SecretLabel => IsTokenLogin ? L.T("Profile_TokenSecret") : L.T("LoginWindow_06");

    /// <summary>로그인에 성공하면 비밀값을 보안 저장소에 둔다 — 사용자가 켤 때만(기본 꺼짐).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SecretNote))]
    public partial bool RememberSecret { get; set; }

    public bool CanRememberSecret => AppServices.Profiles.CanRememberSecrets;

    /// <summary>입력한 값이 어디에 남는지.</summary>
    public string SecretNote => RememberSecret ? L.T("Access_SecretKept") : L.T("LoginWindow_09");

    /// <summary>로그인 진행 중 — 로그인·서버 고르기를 잠그고 [취소]를 보인다.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanSignIn))]
    public partial bool IsSigningIn { get; set; }

    public bool CanSignIn => ShowCredentials && !IsSigningIn;

    /// <summary>인증 영역 다시 가져오는 중 — 새로고침 단추를 잠근다.</summary>
    [ObservableProperty] public partial bool IsFetchingRealms { get; set; }

    partial void OnSelectedServerChanged(ProfileItem? value)
    {
        ShowStatus(string.Empty);
        if (value is null) return;

        _rememberedServerId = value.Profile.Id;
        UserText = UserId.Split(value.Profile.UserName).Name;
        TokenIdText = value.Profile.ApiTokenId ?? string.Empty;
        var token = value.Profile.AuthMode == AuthMode.ApiToken;
        if (IsTokenLogin == token) FillSecret(value.Profile);
        else IsTokenLogin = token; // 바뀌면서 채운다
        Realms.Clear(); // 앞 서버의 영역으로 로그인하지 않게
        _serverRealms = null;
        SelectedRealm = null;

        // 아직 신뢰하지 않은 서버면 여기서 지문 확인 창을 띄운다 — 신뢰해야 인증 영역을 가져올 수 있다
        _ = LoadRealmsAsync(value.Profile, false);
    }

    partial void OnIsTokenLoginChanged(bool value)
    {
        if (SelectedServer is { } item) FillSecret(item.Profile);
    }

    /// <summary>고른 방식으로 저장해 둔 비밀값을 채운다(없으면 빈칸).</summary>
    private void FillSecret(ConnectionProfile profile)
    {
        profile = profile.Clone();
        profile.AuthMode = IsTokenLogin ? AuthMode.ApiToken : AuthMode.Password;
        _savedSecret = AppServices.Profiles.GetSecret(profile);
        LoginPassword = _savedSecret ?? string.Empty;
        RememberSecret = _savedSecret is not null;
    }

    /// <summary>확인란을 끄면 저장해 둔 값을 바로 지운다.</summary>
    [RelayCommand]
    private async Task ToggleRemember()
    {
        if (RememberSecret || _savedSecret is null || SelectedServer is not { } item) return;

        _savedSecret = null;
        await StoreSecretAsync(item.Profile, null);
        ShowStatus(L.T("Access_SecretForgotten"), StatusLevel.Good);
    }

    private partial void OnLeaving(bool removed)
    {
        // 화면을 닫으면 진행 중인 로그인도 멈춘다(WPF: 창을 닫으면 CancelOpenIdWait)
        if (removed) _signIn?.Cancel();
    }

    /// <summary>목록을 다시 읽은 뒤 — 같은 서버를 다시 고르고, 처음이면 마지막 로그인 서버(없으면 첫 서버)를 고른다.</summary>
    private partial Task OnLoadedAsync() => LoadLoginStateAsync();

    private async Task LoadLoginStateAsync()
    {
        if (!PlatformInfo.IsDesktop) return;

        try
        {
            _lastLogin ??= await _lastLoginStore.LoadAsync();
        }
        catch (Exception)
        {
            // 마지막 로그인 정보를 못 읽어도 목록은 보여 준다
        }

        ProfileItem? pick = null;
        if (_rememberedServerId is { } id) pick = Profiles.FirstOrDefault(p => p.Profile.Id == id);
        pick ??= Profiles.FirstOrDefault(p => p.Profile.Id == _lastLogin?.ProfileId) ?? Profiles.FirstOrDefault();
        SelectedServer = pick;
        if (pick is not null) RequestEntry();
    }

    /// <summary>바로 입력할 수 있게 — 비었거나 틀린 칸으로. 저장된 비밀번호가 채워져 있으면 Enter 한 번에 로그인된다.</summary>
    public void RequestEntry()
    {
        EntryRequested?.Invoke(IsTokenLogin ? !TokenIdText.Contains('!') : UserText.Trim().Length == 0);
    }

    [RelayCommand]
    private async Task ReloadRealms()
    {
        if (SelectedServer is not { } item)
        {
            ShowStatus(L.T("LoginWindow_M02"), StatusLevel.Error);
            return;
        }

        IsFetchingRealms = true;
        ShowStatus(L.T("LoginWindow_M03"));
        try
        {
            if (await LoadRealmsAsync(item.Profile, true) is { } domains)
                ShowStatus(L.T("LoginWindow_M04", domains.Count), StatusLevel.Good);
        }
        finally
        {
            IsFetchingRealms = false;
        }
    }

    [RelayCommand]
    private Task OpenServerManager()
    {
        return AppServices.Navigator.PushViewAsync(L.T("ServerManagerWindow_01"),
            new ServerManagerView());
    }

    /// <summary>등록된 서버가 없을 때 — 등록하고 돌아오면 그 서버가 골라져 있다.</summary>
    [RelayCommand]
    private Task RegisterServer()
    {
        return AppServices.Navigator.PushViewAsync(L.T("ProfileRegisterWindow_01"),
            new ProfileRegisterView(saved => _rememberedServerId = saved.Id));
    }

    [RelayCommand]
    private void CancelSignIn()
    {
        _signIn?.Cancel();
    }

    [RelayCommand]
    private async Task SignIn()
    {
        if (IsSigningIn) return;

        if (SelectedServer is not { } item)
        {
            ShowStatus(L.T("LoginWindow_M05"), StatusLevel.Error);
            return;
        }

        if (!IsOpenIdRealm && FindMissing() is { } missing)
        {
            ShowStatus(missing, StatusLevel.Error);
            RequestEntry();
            return;
        }

        using var cancel = new CancellationTokenSource();
        _signIn = cancel;
        IsSigningIn = true;
        var done = false;
        try
        {
            done = IsOpenIdRealm
                ? await SignInOpenIdAsync(item, cancel.Token)
                : await SignInWithAsync(item, BuildRuntimeProfile(item), LoginPassword, cancel.Token);
        }
        catch (Exception) when (cancel.IsCancellationRequested)
        {
            ShowStatus(L.T("Access_SignInCancelled"));
        }
        catch (WriteCancelledException)
        {
            ShowStatus(string.Empty); // 2단계 인증 창을 닫음
        }
        catch (OpenVpnException ex)
        {
            ShowStatus(L.T("MainViewModel_M14", ex.Message), StatusLevel.Error);
        }
        catch (Exception ex)
        {
            ShowStatus(L.T("LoginWindow_M10", ErrorText.Describe(ex)), StatusLevel.Error);
        }
        finally
        {
            _signIn = null;
            IsSigningIn = false;
        }

        if (!done) RequestEntry();
    }

    /// <summary>빠진 값이 있으면 알릴 글, 없으면 null.</summary>
    private string? FindMissing()
    {
        if (IsTokenLogin)
            return !TokenIdText.Contains('!') ? L.T("Profile_TokenIdInvalid")
                : LoginPassword.Length == 0 ? L.T("Connect_TokenPrompt", TokenIdText.Trim())
                : null;

        return UserText.Trim().Length == 0 || LoginPassword.Length == 0 ? L.T("LoginWindow_M06") : null;
    }

    /// <summary>입력한 값으로 이번 연결용 프로필을 만든다.</summary>
    private ConnectionProfile BuildRuntimeProfile(ProfileItem item)
    {
        var runtime = item.Profile.Clone();
        if (IsTokenLogin)
        {
            runtime.AuthMode = AuthMode.ApiToken;
            runtime.ApiTokenId = TokenIdText.Trim();
            runtime.ApiTokenSecret = SecureStringHelper.FromString(LoginPassword.Trim());
            return runtime;
        }

        runtime.AuthMode = AuthMode.Password;
        runtime.OpenIdRealm = null;
        // 전체 아이디(user@realm)를 직접 넣어도 된다. 영역을 받기 전이면 저장된 영역으로
        runtime.UserName = UserId.Join(UserText.Trim(), SelectedRealm?.Realm ?? PreferredRealm(runtime.UserName) ?? "pam",
            _serverRealms, stored: runtime.UserName);
        runtime.Password = SecureStringHelper.FromString(LoginPassword);
        return runtime;
    }

    /// <summary>
    ///     서버에 로그인한다(기존 연결 로직 <c>LoginAsync</c> — 인증서 확인·쓰기 확인·권한 미리 읽기 포함). VPN 을 쓰는
    ///     서버는 터널을 먼저 연다. 성공하면 아이디(<paramref name="secret" /> 은 확인란을 켰을 때만)를 기억하고 메인 화면으로 간다.
    /// </summary>
    private async Task<bool> SignInWithAsync(ProfileItem item, ConnectionProfile runtime, string? secret,
        CancellationToken ct)
    {
        await VpnTunnel.EnsureAsync(runtime, text => ShowStatus(text), ct);
        ShowStatus(L.T("LoginWindow_M09"));
        var session = await LoginAsync(runtime, item, ct);
        if (ct.IsCancellationRequested) // 끝나는 순간 취소함
        {
            session.Dispose();
            ct.ThrowIfCancellationRequested();
        }

        await RememberIdentityAsync(item, runtime);
        if (RememberSecret && secret is not null && secret != _savedSecret) await StoreSecretAsync(item.Profile, secret);
        LoginPassword = string.Empty;
        ShowStatus(string.Empty);
        await AppServices.Navigator.PushAsync(new ClusterViewModel(session));
        await TerminalRestore.OfferAsync(session); // 태블릿에서 앱이 죽어 끊긴 터미널
        return true;
    }

    /// <summary>OpenID 영역 로그인(WPF ConnectOpenIdAsync).</summary>
    private async Task<bool> SignInOpenIdAsync(ProfileItem item, CancellationToken ct)
    {
        if (item.Profile.UseVpn)
        {
            ShowStatus(L.T("OpenId_NoVpn"), StatusLevel.Error);
            return false;
        }

        ShowStatus(L.T("OpenId_Waiting"));
        return await SignInWithAsync(item, await SignInWithBrowserAsync(item, SelectedRealm!.Realm, ct), null, ct);
    }

    /// <summary>사용자가 신뢰한 지문을 저장된 프로필에 기록(저장 실패해도 이번 로그인은 메모리의 지문으로 계속).</summary>
    private static async Task PersistTrustAsync(ConnectionProfile stored)
    {
        try
        {
            await AppServices.Profiles.SaveAsync(stored);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // 지문 저장 실패는 이번 연결에만 영향 — 다음 연결 때 다시 확인한다
        }
    }

    /// <summary>
    ///     서버의 인증 영역을 가져온다(캐시 없이 매번). 인증서 확인이 필요하면 지문 확인 창을 띄운다.
    ///     더 새 요청이 있거나 조회에 실패하면 null(실패 땐 까닭을 알리고 기본값 pam/pve 를 보여 준다).
    /// </summary>
    private async Task<IReadOnlyList<PveAuthDomain>?> LoadRealmsAsync(ConnectionProfile profile, bool asked)
    {
        var requestId = ++_realmRequestId;
        string problem;
        var level = StatusLevel.Error;
        try
        {
            using var client = new ProxmoxApiClient(profile);
            var domains = await LoginTrust.GetRealmsAsync(client,
                async rejection => requestId == _realmRequestId && await LoginTrust.ConfirmAsync(rejection, profile),
                () => PersistTrustAsync(profile));
            if (domains.Count > 0) return ApplyRealms(requestId, profile, domains, fromServer: true);

            problem = L.T("Realm_None");
        }
        catch (CertificateTrustException)
        {
            problem = L.T("LoginWindow_M01"); // 신뢰를 거절함
            level = StatusLevel.Warning;
        }
        catch (Exception ex) when (ex is ProxmoxApiException or IOException)
        {
            // VPN 을 쓰는 서버는 로그인할 때 터널을 연다 — 그 전에는 닿지 않는 것이 당연하다
            problem = profile.UseVpn && !asked ? string.Empty : ErrorText.Describe(ex);
        }

        // 저장된 아이디의 영역은 기본값에 없어도 고를 수 있어야 한다
        var preferred = PreferredRealm(profile.UserName);
        IReadOnlyList<PveAuthDomain> fallback = preferred is null || DefaultRealms.Any(d => d.Realm == preferred)
            ? DefaultRealms
            : [.. DefaultRealms, new PveAuthDomain { Realm = preferred, Type = preferred }];
        if (ApplyRealms(requestId, profile, fallback, fromServer: false) is not null && !IsSigningIn) ShowStatus(problem, level);
        return null;
    }

    /// <summary>더 새 요청이 없고 같은 서버가 계속 선택돼 있을 때만 목록에 반영.</summary>
    private IReadOnlyList<PveAuthDomain>? ApplyRealms(int requestId, ConnectionProfile profile,
        IReadOnlyList<PveAuthDomain> domains, bool fromServer)
    {
        if (requestId != _realmRequestId
            || SelectedServer is not { } current
            || current.Profile.Id != profile.Id)
            return null;

        FillRealms(domains, profile.UserName);
        _serverRealms = fromServer ? domains.Select(d => d.Realm).ToList() : null;
        return domains;
    }

    /// <summary>기본 영역 먼저, 그다음 이름순. 선택은 마지막 로그인 영역 → 저장된 아이디의 영역 → 기본 영역 순.</summary>
    private void FillRealms(IReadOnlyList<PveAuthDomain> domains, string fullUserName)
    {
        var ordered = domains
            .OrderByDescending(d => d.IsDefault)
            .ThenBy(d => d.Realm, StringComparer.OrdinalIgnoreCase)
            .ToList();
        Realms.Clear();
        foreach (var domain in ordered) Realms.Add(domain);

        var preferred = PreferredRealm(fullUserName);
        SelectedRealm = ordered.FirstOrDefault(d => string.Equals(d.Realm, preferred, StringComparison.OrdinalIgnoreCase))
                        ?? ordered.FirstOrDefault(d => d.IsDefault)
                        ?? ordered[0];
    }

    /// <summary>선택된 서버가 마지막 로그인 서버면 그때의 영역, 아니면 저장된 아이디(user@realm)의 영역.</summary>
    private string? PreferredRealm(string fullUserName)
    {
        if (SelectedServer is { } item && _lastLogin is { } last && last.ProfileId == item.Profile.Id)
            return last.Realm;
        if (SelectedServer?.Profile.OpenIdRealm is { } openId) return openId;

        return UserId.Split(fullUserName).Realm is { Length: > 0 } realm ? realm : null;
    }

    /// <summary>로그인 방식과 아이디(토큰 ID)·영역·연결 시각을 기억한다.</summary>
    private async Task RememberIdentityAsync(ProfileItem item, ConnectionProfile runtime)
    {
        var stored = item.Profile;
        stored.AuthMode = runtime.AuthMode;
        stored.UserName = runtime.UserName;
        stored.OpenIdRealm = runtime.OpenIdRealm;
        stored.ApiTokenId = runtime.ApiTokenId;
        await AppServices.Profiles.MarkConnectedAsync(stored);

        var realm = UserId.Split(runtime.UserName).Realm;
        var lastLogin = new LastLogin(stored.Id, realm.Length > 0 ? realm : SelectedRealm?.Realm ?? string.Empty);

        try
        {
            await _lastLoginStore.SaveAsync(lastLogin);
            _lastLogin = lastLogin;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // 기억하기 실패는 로그인 자체에 영향이 없다(WPF 는 로그에 남긴다)
        }
    }
}
