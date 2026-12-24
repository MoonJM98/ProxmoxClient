using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using ProxmoxClient.Core.Vnc;
using ProxmoxClient.UI.Localization;
using ProxmoxClient.UI.Platform;
using ProxmoxClient.UI.Services;
using ProxmoxClient.UI.ViewModels;

namespace ProxmoxClient.UI.Views.Console;

/// <summary>
///     VM 콘솔 화면 — 원격 화면을 가득 채우고, 페이지 위쪽 막대·특수키 막대는 숨긴 채 떠 있는 버블만 보인다(사용자 요청).
///     버블을 누르면 위쪽 막대(뒤로 · 제목 · 화면 · 더 보기)와 아래쪽 막대(Ctrl+Alt+Del · 메뉴들, 특수키)가 열리고, 다시 누르면
///     닫힌다. 버블은 끌어서 옮길 수 있다. PC 콘솔 창은 버블 대신 늘 보이는 도구 막대를 두고 물리 키보드·마우스를 그대로 쓴다.
///     단추와 메뉴는 ConsolePage.Menus.cs, 화면 저장·조작 안내는 Tools.cs, 클립보드는 Clipboard.cs, 키 입력으로 넣기는 Typing.cs,
///     파일 올리기는 Files.cs.
/// </summary>
public sealed partial class ConsolePage : ContentPage, Services.IOwnsTouchDrag
{
    private readonly bool _inWindow;
    private readonly VncSurface _surface = new();
    private readonly TextBox _input;

    /// <summary>화면 키보드로 치는 글(터치 기기만).</summary>
    private readonly Controls.SoftText? _soft;

    private readonly ToggleButton _ctrl;
    private readonly ToggleButton _alt;
    private readonly ToggleButton _shift;
    private readonly ToggleButton _super;
    private readonly Button _mode;
    private readonly Button _viewMode;
    private readonly Border _top;
    private readonly Border? _bar;
    private readonly TextBlock _title;
    private readonly Controls.FloatingBubble _bubble;
    private readonly ConsoleNote _note = new();

    /// <summary>게스트 벨 — 화면 가장자리를 잠깐 밝게 테두리(진동 API 가 플랫폼 공통이 아니다).</summary>
    private readonly Border _bellFlash;

    private ConsoleViewModel? _vm;

    /// <param name="inWindow">PC 콘솔 창에 놓인다 — 위에 도구 막대가 늘 보이고 버블은 전체 화면에서만 쓴다.</param>
    public ConsolePage(bool inWindow = false)
    {
        _inWindow = inWindow;
        // 원격 화면을 가리지 않게 페이지 위쪽 막대는 숨긴다 — 뒤로 가기는 버블 메뉴의 [뒤로]와 기기의 뒤로 가기 키로
        NavigationPage.SetHasNavigationBar(this, false);

        // 소프트 키보드 입력 받기 — 보이지 않는 입력 칸(포커스를 주면 모바일 키보드가 올라온다)
        _input = new TextBox
        {
            Width = 1, Height = 1, Opacity = 0.01, HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Bottom, Text = string.Empty
        };
        Controls.SoftKeyboard.Configure(_input); // Enter 로 키보드가 닫히지 않게
        _input.TextChanged += OnInputText;
        _input.AddHandler(KeyDownEvent, OnInputKeyDown, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        if (PlatformInfo.IsTouch) // 위의 키 처리보다 나중에 — 터널은 나중에 단 것이 먼저 받는다
        {
            _soft = new Controls.SoftText(_input) { AsKeys = HasFixedKey };
            _soft.Typed += TypeText;
            _soft.Erased += () => Tap(KeySyms.BackSpace);
            // 조합하던 글자가 막대의 키·화면 누르기보다 먼저 가게
            AddHandler(PointerPressedEvent, (_, _) => _soft.Finish(), Avalonia.Interactivity.RoutingStrategies.Tunnel);
        }

        _ctrl = Toggle("Ctrl", SoftKeys.XtControlL, KeySyms.ControlL);
        _alt = Toggle("Alt", SoftKeys.XtAltL, KeySyms.AltL);
        _shift = Toggle("Shift", SoftKeys.XtShiftL, KeySyms.ShiftL);
        _super = Toggle("Win", SoftKeys.XtSuperL, KeySyms.SuperL);
        _mode = KeyButton(ModeLabel(), (_, _) => ToggleMode(), L.T("Con_InputModeTip"));
        _viewMode = inWindow
            ? ConsoleToolbar.Button(string.Empty, "IconMonitor", tip: L.T("Rem_ViewModeTip"))
            : KeyButton(string.Empty, tip: L.T("Console_ViewModeTip"));
        if (inWindow) _viewMode.Scaled(b => b.MinWidth = TextScale.Of(118)); // 배율이 바뀔 때마다 옆 단추가 움직이지 않게
        _viewMode.Click += (_, _) => NextViewMode();
        UpdateViewModeLabel();
        _surface.Viewport.Changed += OnViewportChanged;
        _title = new TextBlock
        {
            Foreground = Brushes.White, FontWeight = FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(8, 0)
        };
        _top = inWindow ? BuildWindowBar() : BuildTouchTop();
        _bar = inWindow ? null : BuildTouchKeys();

        _bubble = new Controls.FloatingBubble(L.T("Console_Menu")) { IsVisible = !inWindow };
        _bubble.SetIcon("IconMore");
        _bubble.Clicked += () => SetMenuOpen(!_top.IsVisible);

        _surface.PointerSink = (b, x, y) => _vm?.SendPointer(b, x, y);
        // 키보드를 연 동안 화면을 만져도 키보드 유지 — 화면이 포커스를 가져가면(누르면 저절로) 키보드가 내려간다(사용자 요청)
        _input.GotFocus += (_, _) => UpdateSurfaceFocusable();
        _input.LostFocus += (_, _) => UpdateSurfaceFocusable();
        Avalonia.Controls.Platform.IInputPane? pane = null; // 떨어질 때는 창을 찾을 수 없어 붙을 때 기억한다
        AttachedToVisualTree += (_, _) =>
        {
            pane = TopLevel.GetTopLevel(this)?.InputPane;
            if (pane is not null) pane.StateChanged += OnInputPaneChanged;
        };
        DetachedFromVisualTree += (_, _) =>
        {
            if (pane is not null) pane.StateChanged -= OnInputPaneChanged;
        };
        _surface.KeySink = SendKey;
        _surface.KeyPressing = MatchLocks;
        _bellFlash = new Border
        {
            BorderBrush = new SolidColorBrush(Color.Parse("#D0FFD24A")), BorderThickness = new Thickness(6),
            IsHitTestVisible = false, IsVisible = false
        };
        // 첫 줄은 창의 도구 막대(화면을 밀어 내린다), 나머지는 모두 화면 위에 겹친다. 띠는 아래쪽 막대 위에 놓인다
        var drop = new Files.DropHint();
        var screen = new Grid { Children = { _surface, _bellFlash, new StatusCard(), _input, drop } };
        drop.Attach(screen, () => _vm is { IsConnected: true } vm && !IsTyping ? vm.Uploads.Place : null, UploadAsync, async text =>
        {
            await PasteTextAsync(text);
            FocusScreen();
        });
        _note.VerticalAlignment = VerticalAlignment.Bottom;
        if (inWindow) _note.HorizontalAlignment = HorizontalAlignment.Right; // 원격 화면의 아래쪽 글(셸의 입력 줄)을 덜 가린다
        foreach (var control in new Control[] { screen, _bubble, _note }) Grid.SetRow(control, 1);
        foreach (var control in new Control[] { screen, _bubble }) Grid.SetRowSpan(control, 2);
        Grid.SetRow(_top, inWindow ? 0 : 1);
        var layers = new Grid { RowDefinitions = new RowDefinitions("Auto,*,Auto"), Children = { screen, _top } };
        if (_soft is not null) layers.Children.Add(ComposingBox(_soft));
        if (_bar is not null)
        {
            Grid.SetRow(_bar, 2);
            layers.Children.Add(_bar);
            foreach (var control in new Control[] { _surface, _top, _bar }) control.SizeChanged += (_, _) => UpdateCovered();
        }

        layers.Children.AddRange([_bubble, _note]); // 띠의 [그만]이 버블에 덮이지 않게 맨 위에
        Content = layers;
        Background = Brushes.Black;
        DataContextChanged += (_, _) => AttachViewModel(DataContext as ConsoleViewModel);
        // 앱이 배경으로 가거나 화면을 떠나면 눌린 키를 모두 뗀다(게스트에 Alt 등이 눌린 채 남지 않게)
        AttachedToVisualTree += (_, _) => Services.AppLifecycle.ForegroundChanged += OnForegroundChanged;
        DetachedFromVisualTree += (_, _) => Services.AppLifecycle.ForegroundChanged -= OnForegroundChanged;
        NavigatedFrom += (_, _) => ReleaseInput();
        if (inWindow)
        {
            Loaded += (_, _) => _surface.Focus(); // 창을 열면 바로 칠 수 있게
            AddHandler(KeyDownEvent, (_, e) =>
            {
                if (e is { Key: Avalonia.Input.Key.V, KeyModifiers: KeyModifiers.Control or KeyModifiers.Meta }) _ = HintPasteAsync();
            }, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        }

        // RDP: 화면 크기가 바뀌면(회전·창 크기) 잠시 뒤 게스트 해상도를 맞춘다
        _surface.SizeChanged += (_, _) => ScheduleRdpResize();
    }

    private void OnForegroundChanged(bool foreground)
    {
        if (!foreground) ReleaseInput();
    }

    private void ReleaseInput()
    {
        _typing?.Cancel();
        _surface.Gestures.Cancel();
        _surface.ReleaseMouse();
        _surface.ReleaseAllKeys();
        ReleaseModifiers();
        CancelRdpResize();
    }

    /// <summary>화면 모드 돌리기: 맞춤 → 채우기 → 원본(1:1) → 맞춤. 손으로 확대했으면 맞춤으로 돌아간다.</summary>
    private void NextViewMode()
    {
        var vp = _surface.Viewport;
        var next = vp.Mode switch
        {
            ViewMode.Fit => ViewMode.Fill,
            ViewMode.Fill => ViewMode.Actual,
            _ => ViewMode.Fit
        };
        vp.SetMode(next);
        // 확대한 화면에서 커서가 가장자리·화면 밖에 남지 않게(실제 마우스는 사용자가 직접 움직이므로 두지 않는다)
        if (_surface.DrawsSoftwareCursor) _surface.Gestures.KeepCursorInView();
        UpdateViewModeLabel();
        _surface.InvalidateVisual();
    }

    private ViewMode _lastMode;

    private void OnViewportChanged()
    {
        UpdateViewModeLabel(); // 손가락으로 확대하면 배율 표시
        var mode = _surface.Viewport.Mode;
        if (mode == ViewMode.Fit && _lastMode != ViewMode.Fit) ScheduleRdpResize(); // 채우기·1:1 인 동안 바뀐 화면 크기를 이제 맞춘다
        _lastMode = mode;
    }

    private void UpdateViewModeLabel()
    {
        var mode = _surface.Viewport.Mode switch
        {
            ViewMode.Fill => L.T("Console_ViewFill"),
            ViewMode.Actual => L.T("Console_ViewActual"),
            ViewMode.Custom => $"{_surface.Viewport.Zoom:0.#}×",
            _ => L.T("Console_ViewFit")
        };
        _viewMode.Content = _inWindow ? L.T("Con_View", mode) : mode;
    }

    /// <summary>버블 메뉴(위쪽 막대 + 특수키 막대)를 열거나 닫는다.</summary>
    public void SetMenuOpen(bool open)
    {
        _top.IsVisible = open;
        if (_bar is not null)
        {
            _bar.IsVisible = open;
            UpdateCovered();
        }

        _bubble.SetIcon(open ? "IconX" : "IconMore");
    }

    /// <summary>위·아래 막대가 가린 높이를 화면 배치에 알린다. 화면 키보드로 글을 넣는 동안은 누른 자리가 가려지지 않게 한다.</summary>
    private void UpdateCovered()
    {
        _surface.Viewport.Covered = IsMenuOpen ? new Thickness(0, _top.Bounds.Height, 0, _bar!.Bounds.Height) : default;
        if (IsSoftKeyboardActive()) _surface.Viewport.EnsureVisible(_surface.Gestures.Cursor);
    }

    /// <summary>버블 메뉴가 열려 있다.</summary>
    public bool IsMenuOpen => _top.IsVisible;

    private async Task OpenSettingsAsync()
    {
        if (_vm is not { } vm) return;

        var current = await new ProxmoxClient.Core.Vnc.ConsoleSettingsStore().LoadAsync();
        var tab = vm.Protocol == ProxmoxClient.Core.Vnc.ConsoleProtocol.Rdp
            ? Settings.ConsoleSettingsTab.Rdp
            : Settings.ConsoleSettingsTab.Vnc;
        await Services.Navigator.For(this).PushViewAsync(L.T("ConsoleSettingsWindow_01"),
            new Settings.ConsoleSettingsPage(current, tab, _ => vm.ReconnectWhenBack = true));
    }

    private void AttachViewModel(ConsoleViewModel? vm)
    {
        if (_vm is not null)
        {
            _vm.SessionChanged -= HookSession;
            _vm.BeforeConnect = null;
        }

        _vm = vm;
        if (vm is null) return;

        Header = vm.Title;
        _title.Text = vm.Title;
        // 다시 연결하면 세션만 바뀐다 — 화면(확대·이동·모드·메뉴)은 그대로 두고 새 세션에 다시 잇는다
        vm.SessionChanged += HookSession;
        vm.BeforeConnect = PrepareSession;
        HookSession(vm.Vnc);
        _ = LoadSettingsAsync();
        // 데스크톱은 마우스로 바로 다루므로 터치 모드(누른 곳 클릭)가 기본
        if (PlatformInfo.IsDesktop) _surface.Gestures.Mode = TouchInputMode.Touch;
        _mode.Content = ModeLabel();
    }

    /// <summary>원격 해상도가 바뀌어 화면을 다시 만들도록 이미 부탁했다 — 그 사이 오는 프레임마다 또 부탁하지 않게.</summary>
    private int _resizePending;

    private void HookSession(IConsoleSession session)
    {
        bool Current() => _vm?.Vnc == session;

        _guestClipboard = _missed = _seen = _sent = null;
        Interlocked.Exchange(ref _resizePending, 0);
        // 새 연결에는 아무 키도, 마우스 단추도 눌려 있지 않다
        ReleaseModifiers();
        _surface.Gestures.Cancel();
        session.Connected += (w, h) => Dispatcher.UIThread.Post(() =>
        {
            if (!Current()) return;

            AttachSurface(session, w, h);
            _ = OnConnectedAsync();
        });
        session.FrameReceived += (x, y, w, h) =>
        {
            if (!Current()) return;

            // 해상도가 바뀌었으면(게스트 화면 크기 변경) 비트맵을 다시 만든다 — 한 번만 부탁하고, 다시 만들 때 전체를 올린다
            if (session.Width != (int)_surface.Viewport.Remote.Width || session.Height != (int)_surface.Viewport.Remote.Height)
            {
                if (Interlocked.Exchange(ref _resizePending, 1) == 0)
                    Dispatcher.UIThread.Post(() =>
                    {
                        if (Current()) AttachSurface(session, session.Width, session.Height);
                        else Interlocked.Exchange(ref _resizePending, 0);
                    });
            }
            else
            {
                _surface.MarkDirty(x, y, w, h);
            }
        };
        // 게스트 커서 모양 — 이후 커서는 이 모양으로 손가락·마우스 자리에 바로 그린다(서버 응답을 기다리지 않음)
        session.CursorShape += shape => Dispatcher.UIThread.Post(() =>
        {
            if (Current()) _surface.SetCursorShape(shape);
        });
        // RDP: 게스트가 기본 커서로 돌아갔다 — 받은 모양을 지운다
        session.CursorDefault += () => Dispatcher.UIThread.Post(() =>
        {
            if (Current()) _surface.ClearCursorShape();
        });
        session.ClipboardReceived += text => Dispatcher.UIThread.Post(() =>
        {
            if (Current()) _ = OnGuestClipboardAsync(text);
        });
        if (session is ProxmoxVncSession vnc)
            vnc.Bell += () => Dispatcher.UIThread.Post(() =>
            {
                if (Current()) FlashBell();
            });
    }

    /// <summary>원격 화면 크기에 맞춰 화면을 (다시) 만든다 — 해상도 변경 부탁 표시도 여기서 지운다.</summary>
    private void AttachSurface(IConsoleSession session, int width, int height)
    {
        Interlocked.Exchange(ref _resizePending, 0);
        _surface.Attach(width, height, () => session.Framebuffer);
    }

    private async Task OnConnectedAsync()
    {
        await LoadSettingsAsync(); // 설정 화면에서 바꿨을 수 있다
        ScheduleRdpResize();
        _ = SyncToGuestAsync();
        if (PlatformInfo.IsTouch && !_settings.TouchGuideShown) await ShowGuideAsync();
    }

    // ------------------------------------------------------------- 벨

    private int _bellGeneration;

    /// <summary>받은 벨 수(검사용).</summary>
    public int BellCount { get; private set; }

    private void FlashBell()
    {
        BellCount++;
        _bellFlash.IsVisible = true;
        var generation = ++_bellGeneration;
        // 헤드리스 검사에서도 돌도록 타이머 대신 Task.Delay + Post
        _ = Task.Delay(200).ContinueWith(_ => Dispatcher.UIThread.Post(() =>
        {
            if (generation == _bellGeneration) _bellFlash.IsVisible = false;
        }), TaskScheduler.Default);
    }

    // ------------------------------------------------------------- RDP 해상도 맞춤

    public const int RdpResizeDelayMs = 400;

    private ConsoleSettings _settings = new();
    private int _rdpResizeGeneration;

    /// <summary>마지막으로 게스트에 부탁한 해상도(검사용).</summary>
    public (int Width, int Height)? LastRdpResize { get; private set; }

    private async Task LoadSettingsAsync()
    {
        _settings = await new ConsoleSettingsStore().LoadAsync(); // 읽기 실패는 기본값
    }

    /// <summary>
    ///     보기 크기(논리 단위) × 화면 배율 → RDP 해상도(물리 픽셀). 가로·세로 짝수, 200~8192.
    ///     너무 작은(아직 배치 전) 크기는 null.
    /// </summary>
    public static (int Width, int Height)? RdpSizeFor(Size view, double renderScaling)
    {
        if (view.Width < 100 || view.Height < 100 || renderScaling <= 0) return null;

        var width = Math.Clamp((int)Math.Round(view.Width * renderScaling), 200, 8192) & ~1;
        var height = Math.Clamp((int)Math.Round(view.Height * renderScaling), 200, 8192) & ~1;
        return (width, height);
    }

    /// <summary>연결 직전 — RDP 는 지금 화면 크기를 처음 해상도로(연결 뒤 바꾸면 게스트가 화면을 다시 그린다).</summary>
    private void PrepareSession(IConsoleSession session, ConsoleSettings settings)
    {
        if (session is not Core.Rdp.ProxmoxRdpSession rdp || !settings.RdpDynamicResolution) return;

        if (!_surface.IsArrangeValid) UpdateLayout(); // 창은 열리자마자 연결한다 — 아직 배치 전일 수 있다
        if (RdpSizeFor(_surface.Bounds.Size, _surface.RenderScaling) is { } size) rdp.InitialSize = size;
    }

    /// <summary>
    ///     화면 크기가 바뀌었다 — 크기가 자리 잡도록 잠시(<see cref="RdpResizeDelayMs" />) 기다렸다 게스트 해상도를 맞춘다.
    ///     DispatcherTimer 는 헤드리스 검사에서 돌지 않아 Task.Delay + Post 와 세대 번호로 마지막 것만 적용한다.
    /// </summary>
    private void ScheduleRdpResize()
    {
        if (_vm?.Protocol != ConsoleProtocol.Rdp) return;

        var generation = ++_rdpResizeGeneration;
        _ = Task.Delay(RdpResizeDelayMs).ContinueWith(_ => Dispatcher.UIThread.Post(() =>
        {
            if (generation == _rdpResizeGeneration) ApplyRdpResize();
        }), TaskScheduler.Default);
    }

    private void CancelRdpResize()
    {
        _rdpResizeGeneration++;
    }

    private void ApplyRdpResize()
    {
        if (_vm is not { Protocol: ConsoleProtocol.Rdp, IsConnected: true } vm || !_settings.RdpDynamicResolution) return;
        // 직접 확대·채우기·1:1 은 사용자가 고른 배율 — 맞춤일 때만. 화면 키보드로 줄어든 크기는 맞추지 않는다
        if (_surface.Viewport.Mode != ViewMode.Fit || IsInputPaneOpen() || !Services.AppLifecycle.IsForeground) return;
        if (TopLevel.GetTopLevel(this) is null) return; // 다른 화면이 위에 있다
        if (RdpSizeFor(_surface.Bounds.Size, _surface.RenderScaling) is not { } size) return;
        if (size.Width == vm.Vnc.Width && size.Height == vm.Vnc.Height) return;

        LastRdpResize = size;
        vm.Vnc.RequestDesktopSize(size.Width, size.Height);
    }

    private bool IsInputPaneOpen()
    {
        return TopLevel.GetTopLevel(this)?.InputPane?.State == Avalonia.Controls.Platform.InputPaneState.Open;
    }

    private string ModeLabel()
    {
        return _surface.Gestures.Mode == TouchInputMode.Mouse ? L.T("Console_ModeMouse") : L.T("Console_ModeTouch");
    }

    private void ToggleMode()
    {
        _surface.Gestures.Cancel(); // 막대에서 고른 마우스 단추는 방식마다 뜻이 다르다
        _surface.Gestures.Mode = _surface.Gestures.Mode == TouchInputMode.Mouse
            ? TouchInputMode.Touch
            : TouchInputMode.Mouse;
        _mode.Content = ModeLabel();
        _surface.InvalidateVisual();
    }

    /// <summary>
    ///     사용자가 화면 키보드를 열어 둔 상태 — 입력 칸에 포커스가 있고 키보드가 떠 있다. 키보드를 직접 닫았으면 아니다
    ///     (그때는 화면을 누르면 화면이 포커스를 가져와 물리 키보드가 키 위치(스캔코드)로 바로 간다).
    ///     키보드 상태를 알 수 없는 플랫폼은 포커스만 본다.
    /// </summary>
    private bool IsSoftKeyboardActive()
    {
        if (!_input.IsFocused) return false;

        var pane = TopLevel.GetTopLevel(this)?.InputPane;
        return pane is null || pane.State == Avalonia.Controls.Platform.InputPaneState.Open;
    }

    /// <summary>키보드를 연 동안은 원격 화면이 포커스를 받지 않게 한다(눌러도 키보드가 닫히지 않음).</summary>
    private void UpdateSurfaceFocusable()
    {
        _surface.Focusable = !IsSoftKeyboardActive();
    }

    private void OnInputPaneChanged(object? sender, Avalonia.Controls.Platform.InputPaneStateEventArgs e)
    {
        UpdateSurfaceFocusable(); // 키보드를 직접 닫으면 다시 화면이 포커스를 받는다(물리 키보드 → 스캔코드)
    }

    private void ShowKeyboard()
    {
        Controls.SoftKeyboard.Toggle(_input, _surface);
    }

    /// <summary>화면 키보드가 조합하는 글자 — 게스트에는 다 된 글자만 가므로 화면 아래에 보인다.</summary>
    private static Border ComposingBox(Controls.SoftText soft)
    {
        var text = new TextBlock { Foreground = Brushes.White, [!TextBlock.FontSizeProperty] = TextScale.Font(20) };
        var box = new Border
        {
            Background = new SolidColorBrush(Color.Parse("#E6202020")), CornerRadius = new CornerRadius(8), Padding = new Thickness(14, 6),
            Margin = new Thickness(12), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Bottom,
            IsHitTestVisible = false, IsVisible = false, Child = text
        };
        Grid.SetRow(box, 1);
        soft.ComposingChanged += () => (text.Text, box.IsVisible) = (soft.Composing, soft.Composing.Length > 0);
        return box;
    }

    /// <summary>
    ///     키 하나를 눌렀다 뗀다(특수키 막대·소프트 키보드) — 고정해 둔 Ctrl·Alt·Shift·Win 을 함께 누르고, 보낸 뒤 고정을 푼다
    ///     (한 번만 적용, 모바일 원격 앱들과 같은 방식).
    /// </summary>
    public void Tap(int keysym)
    {
        TapKey(SoftKeys.XtForKeysym(keysym), keysym);
    }

    /// <summary>키 하나(스캔코드 + keysym)를 눌렀다 뗀다 — 서버가 확장 키를 알면 키 위치로, 모르면 keysym 으로.</summary>
    public void TapKey(int xt, int keysym)
    {
        _soft?.Finish();
        SendWithModifiers([(xt, keysym, true), (xt, keysym, false)]);
    }

    /// <summary>한 번 고정해 둔 Ctrl·Alt·Shift·Win 으로 감싸 보내고 고정을 푼다(계속 누른 키는 이미 게스트에 눌려 있다).</summary>
    private void SendWithModifiers(List<(int Xt, int Keysym, bool Down)> events)
    {
        if (_vm is null) return;

        var once = new[] { _ctrl, _alt, _shift, _super }.Where(t => t.IsChecked == true).ToList();
        foreach (var toggle in once) SendModifier(toggle, true);
        foreach (var (xt, keysym, down) in events) SendKey(xt, keysym, down);
        for (var i = once.Count - 1; i >= 0; i--)
        {
            SendModifier(once[i], false);
            once[i].IsChecked = false;
        }
    }

    /// <summary>고정한 Ctrl·Alt·Win 이 있다 — 다음에 치는 것은 글이 아니라 단축키다.</summary>
    private bool HasFixedKey()
    {
        return new[] { _ctrl, _alt, _super }.Any(t => t.IsChecked != false);
    }

    private void SendModifier(ToggleButton toggle, bool down)
    {
        var (xt, keysym) = ((int, int))toggle.Tag!;
        SendKey(xt, keysym, down);
    }

    /// <summary>고정한 키를 모두 푼다 — 게스트에 눌러 둔 키도 뗀다.</summary>
    private void ReleaseModifiers()
    {
        _ctrl.IsChecked = _alt.IsChecked = _shift.IsChecked = _super.IsChecked = false;
    }

    /// <summary>
    ///     화면 키보드로 친 글을 보낸다 — 글자마다 미국 배열 키 + Shift, 한글은 두벌식 키(<see cref="SoftKeys" />).
    ///     고정 키는 첫 글자에만. 키로 바꿀 수 없는 글자는 알림으로 알려 클립보드 붙여넣기를 권한다.
    /// </summary>
    private void TypeText(string text)
    {
        if (_vm is not { } vm) return;

        var unsent = new List<int>();
        var asGlyphs = vm.Protocol == ConsoleProtocol.Rdp && !HasFixedKey(); // 한글 자판인 채로 눌러도 Ctrl+ㅊ 은 Ctrl+C
        var letters = text.EnumerateRunes().Select(rune =>
        {
            var events = new List<(int Xt, int Keysym, bool Down)>();
            SoftKeys.CharEvents(rune.Value, vm.GuestCapsLock, events, unsent, asGlyphs);
            return events;
        }).ToList();
        if (letters.Sum(l => l.Count) > BurstKeys)
        {
            _ = SendPacedAsync(letters); // 키보드 앱의 붙여넣기·받아쓰기처럼 길게 들어온 글
        }
        else
        {
            SendWithModifiers(letters[0]);
            foreach (var (xt, keysym, down) in letters.Skip(1).SelectMany(l => l)) SendKey(xt, keysym, down);
        }

        if (unsent.Count > 0) AppServices.Dialogs.Toast(L.T("Console_CharNotSent", Names(unsent)));
    }

    private void OnInputText(object? sender, TextChangedEventArgs e)
    {
        var text = _input.Text;
        if (string.IsNullOrEmpty(text)) return;

        // 화면 키보드의 Enter 가 글자('\n')로 들어올 수도 있다(여러 줄 칸) — Return 키로(SoftKeys)
        _input.Text = string.Empty;
        TypeText(text);
    }

    private void OnInputKeyDown(object? sender, KeyEventArgs e)
    {
        // 글자가 아닌 키(지우기·엔터 등)는 입력 칸에 남지 않으므로 여기서 바로 보낸다
        var keysym = KeySyms.FromKey(e.Key);
        if (keysym == 0) return;

        Tap(keysym);
        e.Handled = true;
    }
}
