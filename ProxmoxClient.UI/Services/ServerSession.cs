using ProxmoxClient.Core.Api;
using ProxmoxClient.Core.Models;
using ProxmoxClient.Core.Profiles;
using ProxmoxClient.Core.Settings;

namespace ProxmoxClient.UI.Services;

/// <summary>로그인한 서버 하나와의 연결 — 클러스터 화면이 닫히면 함께 정리된다.</summary>
public sealed class ServerSession(ProxmoxApiClient api, ConnectionProfile profile, string version) : IDisposable
{
    private const int RecentMs = 5000;

    private Task<ClusterOverview>? _prefetchedOverview;
    private long _overviewAt;

    /// <summary>로그인 직후 미리 요청해 둔 클러스터 현황 — 첫 화면이 왕복을 한 번 덜 기다린다(한 번만 쓴다).</summary>
    internal void Prefetch(Task<ClusterOverview> overview)
    {
        _prefetchedOverview = overview;
    }

    /// <summary>마지막으로 읽은 클러스터 현황 — 찾기와 대상 고르기가 기다리지 않고 쓴다.</summary>
    public ClusterOverview? Overview { get; private set; }

    /// <summary><see cref="Overview" /> 를 읽은 때.</summary>
    public DateTime OverviewAtUtc { get; private set; }

    public async Task<ClusterOverview> ReadOverviewAsync()
    {
        Overview = await (Interlocked.Exchange(ref _prefetchedOverview, null) ?? Api.GetClusterOverviewAsync());
        _overviewAt = Environment.TickCount64;
        OverviewAtUtc = DateTime.UtcNow;
        return Overview;
    }

    /// <summary>방금 읽은 것이 있으면 그것 — 화살표로 잇달아 옮길 때마다 기다리지 않게.</summary>
    public Task<ClusterOverview> RecentOverviewAsync()
    {
        return Overview is { } overview && Environment.TickCount64 - _overviewAt < RecentMs ? Task.FromResult(overview) : ReadOverviewAsync();
    }

    /// <summary>관리 창이나 휴대폰의 상세에서 보던 것(<see cref="FindItem.Key" />) — 메인 화면으로 돌아오면 그것이 골라져 있다.</summary>
    internal string? LastViewed { get; set; }

    public ProxmoxApiClient Api { get; } = api;

    /// <summary>이 앱에서 시작한 서버 작업 — 끝나면 알린다.</summary>
    public TaskTracker Tasks { get; } = new(api);

    /// <summary>서버 전체의 최근 작업 — 다른 곳에서 시작한 것도.</summary>
    public RecentTasks RecentTasks => field ??= new RecentTasks(Api, Tasks, Profile.Id);

    public ConnectionProfile Profile { get; } = profile;

    /// <summary>PVE 버전 문자열(예: 9.0.3).</summary>
    public string Version { get; } = version;

    /// <summary>로그인 사용자의 권한 요약(화면이 버튼·탭을 권한에 맞게 보인다). 읽지 못하면 빈 권한.</summary>
    public PermissionsInfo Permissions { get; internal set; } = new();

    /// <summary>앱 설정(새로 고침 간격 등) — 휴대폰 메인 화면이 보일 때마다 다시 읽는다.</summary>
    public AppSettings Settings { get; internal set; } = new();

    /// <inheritdoc cref="GuestListMemory.UncountedStorages" />
    public IReadOnlyList<string> UncountedStorages
    {
        get => field ??= GuestListStore.Load(Profile.Id).UncountedStorages;
        set
        {
            field = value;
            GuestListStore.Update(Profile.Id, memory => memory with { UncountedStorages = value });
        }
    }

    public string DisplayName => string.IsNullOrWhiteSpace(Profile.Name) ? Profile.Host : Profile.Name;

    /// <summary>로그인 사용자(user@realm) — API 토큰이면 토큰 ID.</summary>
    public string UserDisplay => Api.AuthenticatedUser ?? Profile.ApiTokenId ?? Profile.UserName;

    /// <summary>
    ///     세션 만료(갱신 거부)를 지켜보다가 한 번 알리고 로그인 화면으로 돌아간다 — 그대로 두면 화면마다 같은 오류가 쌓인다.
    ///     API 토큰 로그인은 갱신할 티켓이 없다 — 서버가 토큰을 거부하면(삭제·만료·권한 변경) 그 내용으로 알린다.
    /// </summary>
    internal void WatchExpiry()
    {
        Api.SessionExpiredDetected += () => Avalonia.Threading.Dispatcher.UIThread.Post(async () =>
        {
            if (IsClosed || _expiryShown) return;

            _expiryShown = true; // 여러 요청이 한꺼번에 거부돼도 한 번만
            await AppServices.Dialogs.AlertAsync(Localization.L.T("Session_ExpiredTitle"), ExpiryText());
            if (IsClosed) return;

            AppServices.Dialogs.CloseSheets(); // 로그인 화면 위에 남지 않게
            await AppServices.Navigator.PopToRootAsync();
        });
    }

    /// <summary>만료 알림 문구 — 로그인 방식에 맞게.</summary>
    public string ExpiryText()
    {
        return Profile.AuthMode == AuthMode.ApiToken
            ? Localization.L.T("Session_TokenRejectedText", DisplayName)
            : Localization.L.T("Session_ExpiredText", DisplayName);
    }

    private bool _expiryShown;

    /// <summary>서버를 떠났다 — 기다리던 요청은 끊긴다.</summary>
    public bool IsClosed { get; private set; }

    public void Dispose()
    {
        IsClosed = true;
        Views.Console.ConsoleWindows.CloseAll(Api);
        Tasks.Dispose();
        Api.Dispose();
    }
}
