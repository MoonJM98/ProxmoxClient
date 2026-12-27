using System.ComponentModel;
using ProxmoxClient.Core.Api;
using ProxmoxClient.Core.Models;
using ProxmoxClient.Core.Terminal;
using ProxmoxClient.UI.Localization;
using ProxmoxClient.UI.Services;
using ProxmoxClient.UI.Views.Files;

namespace ProxmoxClient.UI.ViewModels;

/// <summary>터미널 출력 받는 쪽(화면) — 수신 스레드에서 불린다.</summary>
public delegate void TerminalOutput(ReadOnlySpan<char> text);

/// <summary>
///     터미널 콘솔(WPF TerminalWindow 와 같은 역할) — 노드 셸·CT 콘솔·VM 시리얼을 termproxy 로 연다.
///     세션은 1회용이라 다시 연결하면 새로 만든다. 늦게 도착한 이전 세션 이벤트는 버린다.
///     끊기면 저절로 다시 연결하지 않고 [다시 연결]을 보인다 — 새 셸이 열려 하던 작업이 이어지는 것처럼 보이면 안 된다.
/// </summary>
public sealed class TerminalViewModel : ConsoleViewModelBase
{
    private const int MinColumns = 10;
    private const int MinRows = 2;

    private readonly string _title;
    private ProxmoxTerminalSession? _session;
    private readonly ConsoleTarget _target;
    private bool _started;
    private bool _opened;
    private int _columns = 80;
    private int _rows = 24;

    /// <param name="session">게스트 전원을 쓸 때만 — 꺼진 게스트를 켜거나 켜지기를 기다린다.</param>
    public TerminalViewModel(ProxmoxApiClient api, ConsoleTarget target, string title, PveResource? guest = null,
        ServerSession? session = null) : base(session)
    {
        Api = api;
        _target = target;
        Guest = guest;
        _title = title;
        Status = L.T("ConsoleWindow_06");
    }

    public ProxmoxApiClient Api { get; }

    /// <summary>여는 곳 — 게스트는 그사이 옮겨졌을 수 있어 지금 있는 노드로.</summary>
    public ConsoleTarget Target => Guest is null ? _target : ConsoleTarget.ForGuest(Guest.Node, Guest.Kind, Guest.VmId);

    public override PveResource? Guest { get; }

    public override string Title => _title;

    /// <summary>터미널 화면 — 화면이 붙으면 출력을 넘긴다.</summary>
    public TerminalOutput? Output { get; set; }

    /// <summary>다시 연결해 새 셸이 열렸다 — 첫 출력 앞에 부른다.</summary>
    public Action? ShellReplaced { get; set; }

    /// <summary>아래 상태 줄 문구 — 연결돼 있으면 복사·붙여넣기 하는 법.</summary>
    public string StateText => Status ?? L.T(Platform.PlatformInfo.IsTouch ? "Term_StateTouch"
        : PasteKeysToShell && !Platform.PlatformInfo.HasCommandKey ? "Term_StateShellKeys" : "Con_TerminalState");

    /// <summary>Ctrl+V 를 셸로 보내는 설정 — 붙여넣는 키가 달라진다.</summary>
    public bool PasteKeysToShell
    {
        private get;
        set
        {
            field = value;
            OnPropertyChanged(nameof(StateText));
        }
    }

    private bool _paused;

    protected override void OnPropertyChanged(PropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        if (e.PropertyName == nameof(Status)) OnPropertyChanged(nameof(StateText));
        if (e.PropertyName == nameof(IsConnected)) KeepAliveWhileConnected();
    }

    public override void OnAppearing()
    {
        if (_started) return;

        _started = true;
        AppLifecycle.ForegroundChanged += OnForegroundChanged;
        Platform.SessionKeepAlive.DisconnectAllRequested += OnDisconnectAllRequested;
        _ = ConnectAsync();
    }

    /// <summary>
    ///     휴대폰·태블릿에서 앱이 배경으로 갈 때. 배경에서 연결을 살려 둘 수 있으면(Android 포그라운드 서비스,
    ///     <see cref="Platform.SessionKeepAlive" />) 끊지 않는다 — 다시 연결하면 새 셸이 열려 하던 작업이 사라지므로(사용자 요청).
    ///     살려 둘 수 없으면 끊고, 돌아오면 다시 연결한다. 데스크톱은 창 포커스만 바뀌므로 그대로 둔다.
    /// </summary>
    private async void OnForegroundChanged(bool foreground)
    {
        if (!Platform.PlatformInfo.IsTouch || IsRemoved) return;
        if (!foreground && Platform.SessionKeepAlive.IsAvailable) return;

        if (!foreground)
        {
            if (!IsConnected) return;

            _paused = true;
            var closing = CloseSessionAsync();
            Status = L.T("Console_PausedBackground");
            await closing;
            return;
        }

        if (!_paused) return;

        _paused = false;
        // 배경에서 연결을 살려 둘 수 없는 플랫폼(iOS) — 새 셸로 다시 연결된다는 것을 한 번만 알린다
        if (!_backgroundNoticeShown)
        {
            _backgroundNoticeShown = true;
            AppServices.Dialogs.Toast(L.T("Terminal_ReconnectedAfterBackground"));
        }

        await ConnectAsync();
    }

    private static bool _backgroundNoticeShown;

    private protected override RemoteUploads CreateUploads() => new(Api, Target.Node, Guest);

    public override void OnDisappearing(bool removed)
    {
        base.OnDisappearing(removed);
        if (!removed) return;

        AppLifecycle.ForegroundChanged -= OnForegroundChanged;
        Platform.SessionKeepAlive.DisconnectAllRequested -= OnDisconnectAllRequested;

        _ = CloseSessionAsync(); // 화면 닫기를 막지 않게
    }

    /// <summary>연결된 동안 배경에서도 살려 두도록 등록한다(알림에 제목이 보인다).</summary>
    private void KeepAliveWhileConnected()
    {
        // 대상까지 남겨 앱이 죽은 뒤 다음 실행에서 다시 열 수 있게 한다(TerminalRestore)
        if (IsConnected)
            Platform.SessionKeepAlive.Acquire(this, Platform.OpenTerminalEntry.From(Api.Profile, Target, Title, Guest));
        else Platform.SessionKeepAlive.Release(this);
    }

    /// <summary>알림의 [모두 끊기].</summary>
    private async void OnDisconnectAllRequested()
    {
        if (IsConnected) await DisconnectAsync();
    }

    /// <summary>키·붙여넣기 입력.</summary>
    public void Send(string text)
    {
        if (_session is { IsConnected: true } session) session.SendInput(text);
    }

    /// <summary>화면 칸 수 — 연결 전이면 기억해 두었다가 인증 직후 보낸다.</summary>
    public void Resize(int columns, int rows)
    {
        if (columns < MinColumns || rows < MinRows) return;

        _columns = columns;
        _rows = rows;
        _session?.Resize(columns, rows);
    }

    public Task ConnectAsync()
    {
        return IsConnecting ? Task.CompletedTask : ReconnectAsync();
    }

    protected override async Task<string?> ConnectOnceAsync()
    {
        AbandonSession();
        if (!IsRetrying) Status = L.T("ConsoleWindow_06");

        var session = new ProxmoxTerminalSession(Api);
        _session = session;
        bool IsCurrent() => ReferenceEquals(_session, session);
        var opened = new TaskCompletionSource<string?>(); // 인증되면 null, 그 전에 끊기면 까닭

        session.Output += text =>
        {
            if (IsCurrent()) Output?.Invoke(text);
        };
        session.StatusChanged += text => Post(() =>
        {
            if (IsCurrent() && IsConnecting && !IsRetrying) Status = text;
        });
        session.Connected += () =>
        {
            // 게스트의 콘솔은 껐다 켜지 않았으면 하던 프로그램으로 이어진다
            if (IsCurrent() && _opened && (Guest is null || GuestRestarted)) ShellReplaced?.Invoke();
            _opened = true;
            GuestRestarted = false;
            Post(() =>
            {
                if (IsCurrent()) OnConnected();
                opened.TrySetResult(null);
            });
        };
        session.Closed += ex => Post(() =>
        {
            var problem = Describe(ex, "ConsoleWindow_M05", "ConsoleWindow_M06");
            if (!opened.TrySetResult(problem) && IsCurrent())
                OnClosed(Target is { Kind: null, Command: null } ? problem + "\n" + L.T("Term_NewShell") : problem, false);
        });
        session.Resize(_columns, _rows);

        try
        {
            await session.ConnectAsync(Target);
            return await opened.Task;
        }
        catch (Exception ex)
        {
            return L.T("ConsoleWindow_M07", ErrorText.Describe(ex));
        }
    }

    /// <summary>연결된 셸을 끊어도 되는지 묻는다(뒤로 가기·창 닫기·연결 끊기). 연결돼 있지 않으면 묻지 않는다.</summary>
    /// <param name="alsoLost">함께 잃는 것 — 묻는 글 앞에 적는다.</param>
    public async Task<bool> ConfirmLeaveAsync(string? alsoLost = null)
    {
        var text = L.T(Guest is null ? "Con_LeaveShell" : "Con_LeaveGuest", Title);
        return !IsConnected || await AppServices.Dialogs.ConfirmAsync(L.T("Con_LeaveTitle"),
            alsoLost is null ? text : $"{alsoLost}\n\n{text}", L.T("MainWindow_02"), true);
    }

    public Task DisconnectAsync()
    {
        var closing = CloseSessionAsync();
        Status = L.T("MainViewModel_M05");
        CanReconnect = true;
        return closing;
    }

    private Task CloseSessionAsync()
    {
        var session = _session;
        _session = null; // 늦게 오는 닫힘 이벤트는 버린다
        StopConnecting();
        return session?.DisconnectAsync() ?? Task.CompletedTask;
    }

    protected override void AbandonSession()
    {
        var session = _session;
        _session = null;
        session?.Dispose();
    }

    private static void Post(Action action)
    {
        Avalonia.Threading.Dispatcher.UIThread.Post(action);
    }
}
