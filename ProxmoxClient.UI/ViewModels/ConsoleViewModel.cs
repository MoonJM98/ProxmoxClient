using ProxmoxClient.Core.Api;
using ProxmoxClient.Core.Models;
using ProxmoxClient.Core.Vnc;
using ProxmoxClient.UI.Localization;
using ProxmoxClient.UI.Services;
using ProxmoxClient.UI.Views.Console;
using ProxmoxClient.UI.Views.Files;

namespace ProxmoxClient.UI.ViewModels;

/// <summary>VNC 콘솔에서 게스트 클립보드가 이어져 있나.</summary>
public enum ClipboardLink
{
    /// <summary>VM 설정을 볼 수 없다 — 보내 보는 수밖에 없다.</summary>
    Unknown,
    Linked,

    /// <summary>디스플레이의 클립보드가 VNC 가 아니다.</summary>
    Off,

    /// <summary>VNC 로 바꿨지만 VM 을 껐다 켜야 적용된다.</summary>
    NeedsRestart
}

/// <summary>
///     VM 화면 콘솔 — VNC(noVNC 와 같은 vncproxy + 웹소켓) 또는 RDP(IronRDP, 게스트에 RDP 가 켜진 Windows VM).
///     둘 다 Core 의 <see cref="IConsoleSession" /> 이라 그리기·입력은 같은 화면(<see cref="VncSurface" />)이 맡는다.
///     연결 수명과 상태 문구만 여기서 맡는다.
/// </summary>
public sealed class ConsoleViewModel : ConsoleViewModelBase
{
    private bool _started;

    /// <summary>지금 세션으로 이미 연결해 봤다 — 다시 연결하려면 새로 만든다(세션은 1회용).</summary>
    private bool _used;

    public ConsoleViewModel(ServerSession session, PveResource guest, ConsoleProtocol protocol = ConsoleProtocol.Vnc)
        : base(session)
    {
        Guest = guest;
        Protocol = protocol;
        // 다시 연결할 때도 같은 방법으로 새 세션을 만든다(세션은 1회용)
        _createSession = () => protocol == ConsoleProtocol.Rdp
            ? new Core.Rdp.ProxmoxRdpSession(session.Api) { ShareClipboard = false } // 설정을 읽은 뒤 정한다
            : new ProxmoxVncSession(session.Api)
            {
                // Tight JPEG 영역은 Skia 로 바로 프레임버퍼에 푼다(데스크톱·모바일 공용)
                ImageDecoder = SkiaImageDecoder.Decode,
                Settings = new ConsoleSettings()
            };
        Vnc = _createSession();
        HookSession(Vnc);
        Status = L.T("Console_Connecting");
    }

    private readonly Func<IConsoleSession> _createSession;

    /// <summary>세션 이벤트 — 다시 연결로 바뀐 옛 세션의 늦은 이벤트(끊김 등)는 무시한다.</summary>
    private void HookSession(IConsoleSession session)
    {
        session.StatusChanged += text => Avalonia.Threading.Dispatcher.UIThread.Post(() =>
        {
            if (session == Vnc && IsConnecting && !IsRetrying) Status = text;
        });
        session.Closed += ex => Avalonia.Threading.Dispatcher.UIThread.Post(() =>
        {
            if (session != Vnc) return;

            // RDP 를 서버가 정상으로 끝냈으면(로그오프·다른 곳에서 접속) 저절로 다시 붙지 않는다 — 서로 밀어내기를 되풀이한다
            OnClosed(Describe(ex, "Console_Closed", "Console_ClosedError"),
                Protocol == ConsoleProtocol.Vnc || ex is not null);
        });
        session.Connected += (_, _) => Avalonia.Threading.Dispatcher.UIThread.Post(() =>
        {
            if (session != Vnc || IsRemoved) return;

            if (Protocol == ConsoleProtocol.Vnc) Clipboard = CheckClipboardAsync();
            OnConnected();
        });
        session.LedState += leds => Avalonia.Threading.Dispatcher.UIThread.Post(() =>
        {
            if (session == Vnc) (GuestLeds, AwaitsLeds) = (leds, false);
        });
    }

    /// <summary>게스트의 CapsLock·NumLock — 서버가 알려 준 것(VNC). 모르면 null.</summary>
    public KeyboardLeds? GuestLeds { get; private set; }

    /// <summary>잠금 키를 눌렀고, 어떻게 됐는지 게스트가 아직 알리지 않았다.</summary>
    public bool AwaitsLeds { get; set; }

    /// <summary>게스트 CapsLock 이 켜져 있다 — 글로 넣는 글자의 Shift 를 맞춘다.</summary>
    public bool GuestCapsLock => GuestLeds is { CapsLock: true };

    /// <summary>다시 연결로 세션이 바뀌었다(UI 스레드) — 화면이 새 세션의 이벤트를 받도록 다시 잇는다.</summary>
    public event Action<IConsoleSession>? SessionChanged;

    /// <summary>연결 직전(UI 스레드) — 화면이 RDP 처음 해상도 등을 정한다.</summary>
    public Action<IConsoleSession, ConsoleSettings>? BeforeConnect { get; set; }

    public override PveResource Guest { get; }

    public ConsoleProtocol Protocol { get; }

    /// <summary>원격 화면 세션(VNC 또는 RDP) — 다시 연결하면 새 세션으로 바뀐다(<see cref="SessionChanged" />).</summary>
    public IConsoleSession Vnc { get; private set; }

    public override string Title => $"{Guest.VmId} · {Guest.Name}";

    /// <summary>
    ///     다시 연결할 새 세션(티켓도 새로 받는다)을 이 화면에서 그대로 잇는다 — 화면을 새로 만들지 않으므로
    ///     확대·이동·화면 모드·메뉴가 그대로 남는다.
    /// </summary>
    private void RenewSession()
    {
        GuestLeds = null;
        var old = Vnc;
        Vnc = _createSession();
        HookSession(Vnc);
        old.Dispose();
        SessionChanged?.Invoke(Vnc);
    }

    /// <summary>콘솔 설정을 저장하고 돌아왔다 — 화질·압축 등은 새 연결에서 적용되므로 돌아오면 다시 연결한다.</summary>
    public bool ReconnectWhenBack { get; set; }

    private bool _visible;
    private bool _paused;

    /// <summary>
    ///     휴대폰·태블릿에서 앱이 배경으로 가면 원격 화면 연결을 끊고(배경에서는 OS 가 어차피 소켓을 끊고 배터리·데이터만 쓴다),
    ///     돌아오면 새로 연결한다(사용자 요청). 데스크톱은 창 포커스가 바뀔 뿐이라 그대로 둔다.
    /// </summary>
    private void OnForegroundChanged(bool foreground)
    {
        if (!Platform.PlatformInfo.IsTouch || IsRemoved) return;

        if (!foreground)
        {
            if (!IsConnected && !IsWorking) return;

            _paused = true;
            StopConnecting();
            Status = L.T("Console_PausedBackground");
            Vnc.Dispose();
            return;
        }

        if (!_paused) return;

        _paused = false;
        if (_visible) Avalonia.Threading.Dispatcher.UIThread.Post(() => _ = ReconnectAsync());
        else ReconnectWhenBack = true; // 다른 화면(설정 등)을 보고 있다 — 콘솔로 돌아오면
    }

    public override void OnAppearing()
    {
        _visible = true;
        if (_started)
        {
            if (!ReconnectWhenBack)
            {
                (Vnc as ProxmoxVncSession)?.SetUpdatesPaused(false); // 가려진 동안 멈춘 화면 갱신을 다시
                return;
            }

            ReconnectWhenBack = false;
            Avalonia.Threading.Dispatcher.UIThread.Post(() => _ = ReconnectAsync()); // 돌아오는 화면 전환이 끝난 뒤
            return;
        }

        _started = true;
        AppLifecycle.ForegroundChanged += OnForegroundChanged;
        _ = ReconnectAsync();
    }

    protected override async Task<string?> ConnectOnceAsync()
    {
        if (_used) RenewSession();
        _used = true;
        if (!IsRetrying) Status = L.T("Console_Connecting");
        var session = Vnc;
        try
        {
            // 설정 화면에서 저장한 콘솔 설정(화질·압축·키보드 등)을 연결 전에 읽는다 — 읽기 실패는 기본값
            var settings = await new ConsoleSettingsStore().LoadAsync();
            BeforeConnect?.Invoke(session, settings);
            if (session is ProxmoxVncSession vnc)
            {
                vnc.Settings = settings;
                vnc.SetUpdatesPaused(!_visible); // 가려진 동안 저절로 다시 연결할 수도 있다
            }

            // RDP 클립보드 공유는 Windows 에서만 된다(IronRDP 백엔드) — 다른 OS 는 클립보드 없이 연결
            if (session is Core.Rdp.ProxmoxRdpSession rdp)
                rdp.ShareClipboard = settings.RdpClipboard && Core.Rdp.ProxmoxRdpSession.ClipboardSupported;
            await session.ConnectAsync(Guest.Node, Guest.VmId);
            return null;
        }
        catch (Exception ex)
        {
            return L.T("Console_ConnectFailed", ErrorText.Describe(ex));
        }
    }

    protected override void AbandonSession()
    {
        Vnc.Dispose();
    }

    private protected override RemoteUploads CreateUploads() => new(Session!.Api, Guest.Node, Guest) { Hint = L.T("Rem_UploadHint") };

    /// <summary>게스트 클립보드가 이어져 있나(VNC) — 연결할 때마다 한 번 확인한다.</summary>
    public Task<ClipboardLink> Clipboard { get; private set; } = Task.FromResult(ClipboardLink.Unknown);

    private bool _isWindows;

    /// <summary>디스플레이의 클립보드를 VNC 로 바꾼다 — VM 을 껐다 켜야 적용된다.</summary>
    public async Task ShareClipboardAsync()
    {
        var config = await Session!.Api.GetGuestPendingAsync(Guest.Node, Guest.Kind, Guest.VmId);
        var vga = PropertyString.Parse(config.Effective.GetValueOrDefault("vga"), "type").With("clipboard", "vnc");
        await Session.Api.UpdateGuestConfigAsync(Guest.Node, Guest.Kind, Guest.VmId,
            config.AddDigest(new Dictionary<string, string> { ["vga"] = vga.Format("type") }));
        Clipboard = CheckClipboardAsync();
    }

    private async Task<ClipboardLink> CheckClipboardAsync()
    {
        try
        {
            var config = await Session!.Api.GetGuestPendingAsync(Guest.Node, Guest.Kind, Guest.VmId);
            _isWindows = config.Current.GetValueOrDefault("ostype", string.Empty).StartsWith('w');
            return Shares(config.Current) ? ClipboardLink.Linked
                : Shares(config.Effective) ? ClipboardLink.NeedsRestart
                : ClipboardLink.Off;
        }
        catch (Exception ex) when (GuestFilesPanel.IsExpected(ex) || ex is OperationCanceledException or CertificateTrustException)
        {
            PresentationLog.Warn($"[콘솔 {Guest.VmId}] 디스플레이 설정 읽기 실패: {ex.Message}");
            return ClipboardLink.Unknown;
        }

        static bool Shares(IReadOnlyDictionary<string, string> config) =>
            config.GetValueOrDefault("vga", string.Empty).Split(',').Contains("clipboard=vnc");
    }

    /// <summary>글을 게스트 클립보드로 — 줄바꿈은 게스트에 맞춘다(Linux 셸에 CR 이 섞이면 줄마다 ^M 이 붙는다).</summary>
    public Task SendClipboardAsync(string text)
    {
        return Vnc.SendClipboardAsync(text.ReplaceLineEndings(_isWindows ? "\r\n" : "\n"));
    }

    public override void OnDisappearing(bool removed)
    {
        base.OnDisappearing(removed);
        _visible = false;
        if (!removed)
        {
            // 다른 화면(설정 등)이 위를 덮었다 — 보이지 않는 화면의 갱신은 받지 않는다(데이터·배터리)
            (Vnc as ProxmoxVncSession)?.SetUpdatesPaused(true);
            return;
        }

        AppLifecycle.ForegroundChanged -= OnForegroundChanged;
        StopConnecting();
        Vnc.Dispose();
    }

    /// <summary>키 — 서버가 QEMU 확장 키를 알면 스캔코드로, 아니거나 스캔코드가 0 이면 keysym 으로(Core 가 고른다).</summary>
    public void SendScanKey(int xtScanCode, int keysym, bool down)
    {
        _ = Vnc.SendKeyAsync(xtScanCode, down, keysym);
    }

    public void SendPointer(int buttons, int x, int y)
    {
        _ = Vnc.SendPointerAsync(buttons, x, y);
    }
}
