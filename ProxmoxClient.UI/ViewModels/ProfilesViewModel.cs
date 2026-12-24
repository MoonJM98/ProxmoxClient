using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ProxmoxClient.Core.Api;
using ProxmoxClient.Core.Profiles;
using ProxmoxClient.UI.Localization;
using ProxmoxClient.UI.Platform;
using ProxmoxClient.UI.Services;
using ProxmoxClient.UI.Views.Login;

namespace ProxmoxClient.UI.ViewModels;

/// <summary>첫 화면 — 저장한 서버 목록. 누르면 로그인해 클러스터 화면으로 간다.</summary>
public sealed partial class ProfilesViewModel : StatusViewModelBase
{
    /// <summary>한 번의 연결에서 인증서 확인을 묻는 최대 횟수(재시도 사이에 또 바뀌는 비정상 상황 대비).</summary>
    private const int MaxCertificatePrompts = 2;

    private bool _loaded;

    public ObservableCollection<ProfileItem> Profiles { get; } = [];

    [ObservableProperty] public partial bool IsEmpty { get; private set; }

    /// <summary>지난 실행에서 앱이 죽어 남은 터미널 — 서버별 안내(누르면 그 서버로 로그인 → 다시 열지 묻는다).</summary>
    public ObservableCollection<TerminalRestoreItem> PendingRestores { get; } = [];

    public override async void OnAppearing()
    {
        // 편집 화면에서 돌아올 때마다 다시 읽는다(저장·삭제 반영)
        await LoadAsync();
    }

    public async Task LoadAsync()
    {
        var profiles = await AppServices.Profiles.LoadAsync();
        Profiles.Clear();
        foreach (var profile in profiles)
            Profiles.Add(new ProfileItem(profile));

        IsEmpty = Profiles.Count == 0;
        RefreshPendingRestores();
        _loaded = true;
        await OnLoadedAsync();
    }

    public bool IsLoaded => _loaded;

    /// <summary>다시 열 터미널 안내를 다시 만든다 — 지운 서버의 기록은 버린다.</summary>
    private void RefreshPendingRestores()
    {
        Platform.SessionKeepAlive.DropPendingExcept(Profiles.Select(p => p.Profile.Id));
        PendingRestores.Clear();
        foreach (var item in Profiles)
            if (TerminalRestore.PendingFor(item.Profile.Id) is { Count: > 0 } entries)
                PendingRestores.Add(new TerminalRestoreItem(item, entries.Count));
    }

    /// <summary>안내를 닫는다 — 그 서버의 기록을 지운다.</summary>
    [RelayCommand]
    private void DismissRestore(TerminalRestoreItem restore)
    {
        Platform.SessionKeepAlive.TakePending(restore.Item.Profile.Id);
        PendingRestores.Remove(restore);
    }

    /// <summary>데스크톱 로그인 화면(Views/Login)이 목록을 읽은 뒤 마지막 로그인 서버를 고르는 자리. 모바일은 아무것도 하지 않는다.</summary>
    private partial Task OnLoadedAsync();

    /// <summary>화면을 떠날 때(데스크톱 로그인 화면의 진행 중 브라우저 로그인 취소 등).</summary>
    public override void OnDisappearing(bool removed)
    {
        base.OnDisappearing(removed);
        OnLeaving(removed);
    }

    private partial void OnLeaving(bool removed);

    [RelayCommand]
    private Task Add()
    {
        return AppServices.Navigator.PushAsync(new ProfileEditViewModel(null));
    }

    [RelayCommand]
    private Task Edit(ProfileItem item)
    {
        return AppServices.Navigator.PushAsync(new ProfileEditViewModel(item.Profile));
    }

    [RelayCommand]
    private async Task Connect(ProfileItem item)
    {
        if (IsBusy) return;

        if (item.Profile is { AuthMode: AuthMode.Password, OpenIdRealm: { } realm })
        {
            await ConnectOpenIdAsync(item, realm);
            return;
        }

        var saved = AppServices.Profiles.GetSecret(item.Profile);
        PromptResult? typed = null;
        ServerSession? session = null;
        var rejected = string.Empty; // 앞에서 거절된 까닭 — 비밀번호를 바로 다시 묻는다
        while (session is null)
        {
            if (saved is null || rejected.Length > 0)
            {
                typed = await AskSecretAsync(item, rejected);
                if (typed is null || typed.Text.Length == 0) return;
            }

            var profile = item.Profile.Clone();
            var secret = SecureStringHelper.FromString(typed?.Text ?? saved);
            if (profile.AuthMode == AuthMode.ApiToken) profile.ApiTokenSecret = secret;
            else profile.Password = secret;

            rejected = string.Empty;
            using var connecting = new CancellationTokenSource(); // 진행 표시의 취소·뒤로 가기
            var ok = await TryAsync(async () =>
                {
                    await VpnTunnel.EnsureAsync(profile, ct: connecting.Token); // VPN 을 쓰는 서버는 터널부터(지원 안 하는 기기면 안내 오류)
                    try
                    {
                        session = await LoginAsync(profile, item, connecting.Token);
                    }
                    catch (ProxmoxApiException ex) when (ex.StatusCode == 401)
                    {
                        rejected = typed is null && profile.AuthMode == AuthMode.Password
                            ? L.T("Access_SavedPasswordRejected")
                            : ex.Message;
                    }
                },
                L.T("Connect_Busy", item.DisplayName), connecting);
            if (connecting.IsCancellationRequested) session?.Dispose(); // 끝나는 순간 취소함 — 미리 받던 요청도 취소됐다
            if (!ok || connecting.IsCancellationRequested) return;
        }

        if (typed is { IsChecked: true }) await StoreSecretAsync(item.Profile, typed.Text);
        else if (typed is not null && saved is not null) await StoreSecretAsync(item.Profile, null); // 틀린 값을 남기지 않는다
        await EnterAsync(item, session);
    }

    private async Task ConnectOpenIdAsync(ProfileItem item, string realm)
    {
        ServerSession? session = null;
        using var connecting = new CancellationTokenSource();
        var ok = await TryAsync(async () =>
        {
            var runtime = await SignInWithBrowserAsync(item, realm, connecting.Token);
            session = await LoginAsync(runtime, item, connecting.Token);
            item.Profile.UserName = runtime.UserName; // 서버가 정한 아이디 — 목록에 보인다
        }, L.T("OpenId_Waiting"), connecting);
        if (connecting.IsCancellationRequested) session?.Dispose();
        if (ok && !connecting.IsCancellationRequested) await EnterAsync(item, session!);
    }

    /// <summary>브라우저로 로그인하고, 받은 티켓을 "비밀번호"로 넣은 이번 연결용 프로필을 돌려준다.</summary>
    private static async Task<ConnectionProfile> SignInWithBrowserAsync(ProfileItem item, string realm, CancellationToken ct)
    {
        if (!BrowserSignIn.IsSupported) throw new InvalidOperationException(L.T("OpenId_NotOnDevice"));

        var runtime = item.Profile.Clone();
        runtime.AuthMode = AuthMode.Password;
        runtime.OpenIdRealm = realm;
        using var client = new ProxmoxApiClient(runtime);
        await LoginTrust.RunAsync(
            () => OpenIdFlow.RunAsync(client, realm, ct, BrowserSignIn.Open),
            rejection => LoginTrust.ConfirmAsync(rejection, runtime),
            () =>
            {
                item.Profile.CertificateThumbprint = runtime.CertificateThumbprint;
                return PersistTrustAsync(item.Profile);
            });
        runtime.Password = SecureStringHelper.FromString(client.AuthTicket ?? string.Empty);
        return runtime;
    }

    private async Task EnterAsync(ProfileItem item, ServerSession session)
    {
        await AppServices.Profiles.MarkConnectedAsync(item.Profile);
        await AppServices.Navigator.PushAsync(new ClusterViewModel(session));
        await TerminalRestore.OfferAsync(session); // 앱이 죽어 끊긴 터미널이 이 서버에 있으면 다시 열지 묻는다
        RefreshPendingRestores();
    }

    private static Task<PromptResult?> AskSecretAsync(ProfileItem item, string rejected)
    {
        var isToken = item.Profile.AuthMode == AuthMode.ApiToken;
        var prompt = isToken
            ? L.T("Connect_TokenPrompt", item.Profile.ApiTokenId)
            : L.T("Connect_PasswordPrompt", item.Profile.UserName);
        return AppServices.Dialogs.PromptAsync(
            item.DisplayName,
            rejected.Length > 0 ? $"{rejected}\n{prompt}" : prompt,
            isPassword: true,
            watermark: isToken ? L.T("Profile_TokenSecret") : L.T("Profile_Password"),
            checkLabel: AppServices.Profiles.CanRememberSecrets ? L.T("Profile_RememberSecret") : null,
            isChecked: true);
    }

    /// <summary>비밀값을 보안 저장소에 두거나 지운다(null) — 못 해도 연결은 그대로 진행한다.</summary>
    private static async Task StoreSecretAsync(ConnectionProfile profile, string? secret)
    {
        try
        {
            if (secret is null) AppServices.Profiles.ForgetSecret(profile);
            else AppServices.Profiles.RememberSecret(profile, secret);
        }
        catch (Exception ex)
        {
            await AppServices.Dialogs.AlertAsync(L.T("Error_Title"), L.T("Access_StoreFailed", ex.Message));
        }
    }

    /// <summary>
    ///     로그인하고 버전을 읽어 연결을 확인한다. 서버 인증서를 아직 신뢰하지 않았으면 지문을 보여 주고,
    ///     사용자가 신뢰하면 프로필에 지문을 저장한 뒤 다시 시도한다.
    /// </summary>
    private static async Task<ServerSession> LoginAsync(ConnectionProfile profile, ProfileItem item,
        CancellationToken ct = default)
    {
        for (var prompt = 0;; prompt++)
        {
            // 서버 상태를 바꾸는 요청은 모두 사용자 확인을 거친다(통신 계층에서 강제)
            var api = new ProxmoxApiClient(profile) { WriteGuard = WriteConfirmation.GuardAsync };
            try
            {
                try
                {
                    await api.LoginAsync(ct);
                }
                catch (TfaRequiredException tfa)
                {
                    // 2단계 인증 계정 — 코드를 받아 마저 로그인한다. 취소하면 조용히 끝낸다(사용자 취소와 같게)
                    if (!await TfaDialog.RunAsync(api, tfa.Challenge))
                        throw new WriteCancelledException("POST", "/access/ticket");
                }
                // 버전 확인과 첫 화면 데이터를 동시에 요청한다(화면 전환을 기다리지 않고 미리 받기 시작)
                var overview = api.GetClusterOverviewAsync(ct);
                _ = overview.ContinueWith(t => _ = t.Exception, TaskContinuationOptions.OnlyOnFaulted);
                var permissionsTask = api.GetPermissionsSummaryAsync(ct);
                var tagsTask = GuestTags.LoadAsync(api, ct); // 첫 목록부터 데이터센터의 태그 색으로
                var version = await api.GetVersionAsync(ct);
                var session = new ServerSession(api, profile, version.Version);
                session.WatchExpiry();
                try
                {
                    session.Permissions = await permissionsTask;
                }
                catch (Exception) when (!ct.IsCancellationRequested)
                {
                    // 권한 요약을 못 읽어도 로그인은 진행 — 서버가 요청마다 권한을 다시 확인한다
                }
                await tagsTask;
                session.Prefetch(overview);
                return session;
            }
            catch (CertificateTrustException ex) when (prompt < MaxCertificatePrompts)
            {
                api.Dispose();
                if (!await LoginTrust.ConfirmAsync(ex.Rejection, profile)) throw;

                item.Profile.CertificateThumbprint = profile.CertificateThumbprint;
                await AppServices.Profiles.SaveAsync(item.Profile);
            }
            catch (ProxmoxApiException ex) when (ex.StatusCode == 401 && profile.AuthMode == AuthMode.ApiToken)
            {
                api.Dispose();
                throw new ProxmoxApiException(ex.StatusCode, ex.ResponseExcerpt, L.T("Access_TokenRejected"));
            }
            catch
            {
                api.Dispose();
                throw;
            }
        }
    }
}

/// <summary>서버 목록 위 안내 한 줄 — "다시 열 터미널 N개 — 서버 이름".</summary>
public sealed class TerminalRestoreItem(ProfileItem item, int count)
{
    public ProfileItem Item { get; } = item;

    public string Text => L.T("Restore_Banner", count, Item.DisplayName);
}

/// <summary>목록의 프로필 한 줄.</summary>
public sealed class ProfileItem(ConnectionProfile profile)
{
    public ConnectionProfile Profile { get; } = profile;

    public string DisplayName => string.IsNullOrWhiteSpace(Profile.Name) ? Profile.Host : Profile.Name;

    public string Address => Profile.Port == 8006 ? Profile.Host : $"{Profile.Host}:{Profile.Port}";

    public string Account => Profile.AuthMode == AuthMode.ApiToken ? Profile.ApiTokenId ?? string.Empty
        : Profile is { OpenIdRealm: { } realm, UserName.Length: 0 } ? L.T("OpenId_Account", realm)
        : Profile.UserName;

    public string LastConnected => Profile.LastConnectedUtc is { } at ? L.T("Access_LastConnected", Format.LocalTime(at)) : string.Empty;

    public string Initial => DisplayName.Length > 0 ? char.ToUpperInvariant(DisplayName[0]).ToString() : "?";

    /// <summary>화면 낭독기가 읽는 글자.</summary>
    public override string ToString() => $"{DisplayName}, {Address}";
}
