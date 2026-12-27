using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Input;
using Avalonia.Input.TextInput;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace ProxmoxClient.UI.Views.Terminal;

/// <summary>
///     터미널 화면 — <see cref="TerminalBuffer" /> 를 그리고 키·마우스·터치를 터미널 입력으로 바꾼다.
///     <list type="bullet">
///         <item>출력: 수신 스레드에서 <see cref="Write" /> → 버퍼 해석 → 화면 갱신은 한 프레임에 한 번으로 모은다.</item>
///         <item>입력: 보이지 않는 입력 칸(IME·소프트 키보드)을 커서 위치에 두고, 조합 중인 글자(한글)는 커서 자리에 그린다.</item>
///     </list>
///     마우스는 TerminalView.Mouse.cs, 손가락은 Touch.cs, 고르기는 Selection.cs, 스크롤은 Scroll.cs, 링크는 Links.cs, 그림·파일은 Files.cs.
/// </summary>
public sealed partial class TerminalView : Grid
{
    private const double MinFont = 8;
    private const double MaxFont = 32;

    /// <summary>글 둘레 — PC 는 오른쪽에 스크롤 막대 자리를 비운다. 손가락 화면의 막대는 올려 볼 때만 글 위에 나온다.</summary>
    private static readonly Thickness Pad = new(6, 4, Platform.PlatformInfo.IsTouch ? 6 : BarWidth, 4);

    private readonly Surface _surface;
    private readonly TextBox _input;

    /// <summary>화면 키보드로 치는 글(터치 기기만).</summary>
    private readonly Controls.SoftText? _soft;

    private readonly DispatcherTimer _longPress = new() { Interval = TimeSpan.FromMilliseconds(450) };
    private TerminalRenderer _renderer;
    private int _redrawQueued;
    private long _seenScrolled;
    private string? _preedit;

    // 포커스 보고(?1004) — 마지막으로 알린 상태
    private bool _focusReported;
    private bool _focusReportQueued;

    // 바탕(OSC 11·화면 반전을 따른다)
    private readonly SolidColorBrush _background = new(Color.FromUInt32(0xFF000000 | TerminalRenderer.DefaultBackground));

    public TerminalView()
    {
        Buffer = new TerminalBuffer(80, 24);
        Buffer.ClipboardWrite += OnRemoteCopy;
        _renderer = new TerminalRenderer(DefaultFontSize);
        Background = _background;
        ClipToBounds = true;
        Focusable = false;

        _surface = new Surface(this) { Cursor = TextCursor };
        _toBottom = BuildToBottom();
        _input = new TextBox
        {
            Width = 2, Height = 2, Opacity = 0.01, MinWidth = 0, MinHeight = 0, Padding = new Thickness(0),
            BorderThickness = new Thickness(0), AcceptsTab = true,
            HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top,
            Text = string.Empty, ContextFlyout = null
        };
        Controls.SoftKeyboard.Configure(_input); // Enter 로 키보드가 닫히지 않게
        _input.TextChanged += OnInputText;
        _input.AddHandler(KeyDownEvent, OnInputKeyDown, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        _input.AddHandler(KeyUpEvent, OnLinkKey, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        if (Platform.PlatformInfo.IsTouch) // 위의 키 처리보다 나중에 — 터널은 나중에 단 것이 먼저 받는다
        {
            _soft = new Controls.SoftText(_input)
            {
                AsKeys = () => ((StickyModifiers?.Invoke() ?? 0) & (KeyModifiers.Control | KeyModifiers.Alt)) != 0
            };
            _soft.Typed += OnTyped;
            _soft.Erased += () => SendKey(Key.Back);
            _soft.ComposingChanged += () =>
            {
                _preedit = _soft.Composing;
                ScrollOffset = 0;
                _surface.InvalidateVisual();
            };
        }

        _input.GotFocus += (_, _) =>
        {
            Focusable = false; // 키보드를 닫아 둔 동안만 이 화면이 포커스를 맡는다
            OnInputFocusChanged();
        };
        _input.LostFocus += (_, _) => OnInputFocusChanged();
        _input.TemplateApplied += (_, _) => WatchPreedit();

        Children.Add(_surface);
        Children.Add(_input);
        Children.Add(_toBottom);
        Children.Add(_overlay);
        var drop = new Files.DropHint();
        drop.Attach(this, () => DropPlace?.Invoke(), SendFilesAsync, async text =>
        {
            await PasteAsync(text);
            FocusInput();
        });
        Children.Add(drop);

        _longPress.Tick += (_, _) => OnLongPress();
    }

    public TerminalBuffer Buffer { get; }

    /// <summary>서버로 보낼 입력(키·붙여넣기·상태 응답). 수신 스레드에서 불릴 수도 있다(DSR 응답).</summary>
    public Action<string>? Input { get; set; }

    /// <summary>칸 수가 바뀌었다(열, 행) — 서버 PTY 크기를 맞춘다.</summary>
    public event Action<int, int>? SizeChanged2;

    /// <summary>Enter 로 명령 한 줄을 실행했다(프롬프트 뒤 글자).</summary>
    public event Action<string>? LineSubmitted;

    /// <summary>스크롤백을 거슬러 본 줄 수(0 = 맨 아래, 새 출력이 보인다).</summary>
    public int ScrollOffset { get; private set; }

    public double TerminalFontSize => _renderer.FontSize;

    /// <summary>글자 크기를 고른 적이 없을 때(px) — 화면이 클수록 크게. 휴대폰은 한 줄이 들어가게 작게 잡는다.</summary>
    public static int DefaultFontSize => (int)Math.Round((Platform.PlatformInfo.IsDesktop ? 14 : 12) * Services.TextScale.Current);

    /// <summary>이 글자를 그리는 글꼴 이름(없으면 null — 검사용).</summary>
    public string? FontFor(int rune) => _renderer.FontFor(rune);

    /// <summary>
    ///     특수 키 막대에 고정해 둔 Ctrl·Alt·Shift(보기만 한다). 실제로 키나 글자를 보낼 때 붙이고
    ///     <see cref="ClearStickyModifiers" /> 로 푼다 — Shift 같은 수식키만 눌렀을 때는 풀리지 않는다.
    /// </summary>
    public Func<KeyModifiers>? StickyModifiers { get; set; }

    /// <summary>고정 키를 푼다(입력을 보냈다).</summary>
    public Action? ClearStickyModifiers { get; set; }

    // ------------------------------------------------------------ 출력

    /// <summary>서버 출력(아무 스레드). 상태 질의 응답은 바로 <see cref="Input" /> 으로 보낸다.</summary>
    public void Write(ReadOnlySpan<char> text)
    {
        string? reply = null;
        lock (Buffer.Gate)
        {
            // 한 화면을 다 그리기 전(동기화 출력)에는 멈추지 않는다
            if (_held is null || Buffer.SynchronizedOutput) reply = Buffer.Feed(text);
            else if (_held.Append(text).Length > MaxHeld) reply = LetGo();
        }

        if (reply is not null) Input?.Invoke(reply);
        QueueRedraw();
    }

    /// <summary><inheritdoc cref="TerminalBuffer.StartOver" /> (아무 스레드)</summary>
    public void StartOver()
    {
        lock (Buffer.Gate)
        {
            if (_held is not null) LetGo();
            Buffer.StartOver();
        }

        QueueRedraw();
    }

    private void QueueRedraw()
    {
        if (Interlocked.Exchange(ref _redrawQueued, 1) == 0)
            Dispatcher.UIThread.Post(Redraw, DispatcherPriority.Render);
    }

    /// <summary>동기화 출력을 끄는 신호가 이만큼 오지 않으면 그냥 그린다(xterm·kitty 와 비슷한 값).</summary>
    private const int SyncTimeoutMs = 200;

    private DispatcherTimer? _syncTimer;

    private void Redraw()
    {
        Interlocked.Exchange(ref _redrawQueued, 0);
        lock (Buffer.Gate)
        {
            // 동기화 출력 중 — 프로그램이 화면을 다 쓸 때까지 기다린다(그리는 중간 상태가 깜박이며 보이지 않게)
            var waited = Environment.TickCount64 - Buffer.SynchronizedSince;
            if (Buffer.SynchronizedOutput && waited < SyncTimeoutMs)
            {
                _syncTimer ??= new DispatcherTimer(TimeSpan.FromMilliseconds(SyncTimeoutMs), DispatcherPriority.Render,
                    (_, _) =>
                    {
                        _syncTimer!.Stop();
                        Redraw();
                    });
                _syncTimer.Interval = TimeSpan.FromMilliseconds(Math.Max(1, SyncTimeoutMs - waited));
                _syncTimer.Stop();
                _syncTimer.Start();
                return;
            }

            _syncTimer?.Stop();
            FollowOutput();
        }

        UpdateBackground();
        PlaceInput();
        Refresh();
    }

    /// <summary>보이는 곳이나 고른 것이 바뀌었다 — 떠 있는 단추를 맞추고 다시 그린다.</summary>
    private void Refresh()
    {
        HoldWhilePicking();
        UpdateToBottom();
        PlaceBar();
        PlaceLinkBar();
        if (_pointer is not null) UpdatePointer();
        _surface.InvalidateVisual();
    }

    /// <summary>바탕 붓을 지금 기본 바탕색(OSC 11·화면 반전)에 맞춘다 — 칸 격자 밖 여백도 같은 색으로.</summary>
    private void UpdateBackground()
    {
        uint rgb;
        lock (Buffer.Gate)
            rgb = Buffer.ReverseVideo ? Buffer.DefaultForeground : Buffer.DefaultBackground;
        var color = Color.FromUInt32(0xFF000000 | rgb);
        if (_background.Color != color) _background.Color = color;
    }

    // ------------------------------------------------------------ 크기

    protected override Size ArrangeOverride(Size finalSize)
    {
        var size = base.ArrangeOverride(finalSize);
        FitToSize(finalSize);
        return size;
    }

    private void FitToSize(Size size)
    {
        if (size.Width <= 0 || size.Height <= 0) return;

        var columns = Math.Max(10, (int)((size.Width - Pad.Left - Pad.Right) / _renderer.CellWidth));
        var rows = Math.Max(2, (int)((size.Height - Pad.Top - Pad.Bottom) / _renderer.CellHeight));
        if (columns == Buffer.Columns && rows == Buffer.Rows) return;

        // 선택·찾은 곳은 절대 줄 번호라 다시 접으면 어긋난다. 높이만 바뀐 것(키보드가 올라옴)은 그대로다
        var refolds = columns != Buffer.Columns || Buffer.IsAlternateScreen;
        lock (Buffer.Gate)
        {
            // 위로 올려 보던 중이면 같은 내용이 맨 위에 오게 — 아직 반영 못 한 새 줄을 먼저 더하고, 다시 접은 뒤 기준을 새로 잡는다
            if (ScrollOffset > 0)
                ScrollOffset = (int)Math.Clamp(ScrollOffset + Buffer.ScrolledLines - _seenScrolled, 0, Buffer.ScrollbackCount);
            var offset = Buffer.Resize(columns, rows, ScrollOffset);
            ScrollOffset = Buffer.IsAlternateScreen ? 0 : offset;
            _seenScrolled = Buffer.ScrolledLines;
            _cursorRow = Buffer.AbsoluteRow(Buffer.CursorY, 0);
        }

        if (refolds)
        {
            ClearSelection();
            _found = null;
        }

        SizeChanged2?.Invoke(columns, rows);
        PlaceInput();
        Refresh();
    }

    private string? _fontFamily;

    /// <summary>설정의 터미널 글꼴(없거나 기본값이면 JetBrains Mono).</summary>
    public void SetFontFamily(string? family)
    {
        _fontFamily = family;
        _renderer = new TerminalRenderer(_renderer.FontSize, family);
        FitToSize(Bounds.Size);
        PlaceInput();
        _surface.InvalidateVisual();
    }

    public void SetFontSize(double size)
    {
        size = Math.Clamp(Math.Round(size * 2) / 2, MinFont, MaxFont);
        if (Math.Abs(size - _renderer.FontSize) < 0.01) return;

        _renderer = new TerminalRenderer(size, _fontFamily);
        FitToSize(Bounds.Size);
        PlaceInput();
        _surface.InvalidateVisual();
    }

    /// <summary>사용자가 글자 크기를 바꿨다(단추·Ctrl+휠·Ctrl+=/-/0·손가락).</summary>
    public event Action? Zoomed;

    public void Zoom(double size)
    {
        SetFontSize(size);
        Zoomed?.Invoke();
    }

    /// <summary>Ctrl(⌘)+=/-/0 이 바꿀 글자 크기 — 다른 키면 null. Ctrl+Shift+- 는 셸의 Ctrl+_(되돌리기)라 그대로 보낸다.</summary>
    private double? SizeForKey(Key key, KeyModifiers mods)
    {
        if (key is Key.OemPlus or Key.Add) mods &= ~KeyModifiers.Shift; // Ctrl++ 도
        if (mods is not (KeyModifiers.Control or KeyModifiers.Meta)) return null;

        return key switch
        {
            Key.OemPlus or Key.Add => TerminalFontSize + 1,
            Key.OemMinus or Key.Subtract => TerminalFontSize - 1,
            Key.D0 or Key.NumPad0 => DefaultFontSize,
            _ => null
        };
    }

    // ------------------------------------------------------------ 키 입력

    /// <summary>입력 칸에 포커스(모바일은 키보드가 올라온다).</summary>
    public void FocusInput()
    {
        Controls.SoftKeyboard.Show(_input, this); // 키보드가 닫혀 있어도 다시 연다
    }

    /// <summary>막대의 키보드 단추 — 열거나 닫는다.</summary>
    public void ToggleKeyboard()
    {
        Controls.SoftKeyboard.Toggle(_input, this);
    }

    /// <summary>화면 키보드를 닫아 둔 동안에는 이 화면이 포커스를 갖는다 — 물리 키보드로 치면 입력 칸으로 돌려준다.</summary>
    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (IsFocused)
        {
            _input.Focus();
            OnInputKeyDown(_input, e);
        }

        base.OnKeyDown(e);
    }

    public bool IsInputFocused => _input.IsFocused;

    /// <summary>
    ///     터미널로 보낸다 — 아래로 되돌림, 선택 해제. 고정 키는 무엇을 보내든 풀리고, <paramref name="applySticky" /> 이면
    ///     글자 하나에만 붙는다(여러 글자 — 붙여넣기 등 — 에는 붙이지 않는다).
    /// </summary>
    public void Send(string text, bool applySticky = true)
    {
        if (text.Length == 0) return;

        var sticky = StickyModifiers?.Invoke() ?? KeyModifiers.None;
        if (sticky != KeyModifiers.None)
        {
            ClearStickyModifiers?.Invoke();
            if (applySticky && IsSingleRune(text))
                text = TerminalKeys.WithModifiers(text, sticky.HasFlag(KeyModifiers.Control),
                    sticky.HasFlag(KeyModifiers.Alt), sticky.HasFlag(KeyModifiers.Shift));
        }

        text = _soft?.Take() + text; // 조합하던 글자가 먼저
        if (_typed is not null)
        {
            _typed.Append(text);
            return;
        }

        _fling = null;
        ScrollOffset = 0;
        ClearSelection();
        HideLinkBar();
        // Enter — 지금 화면의 입력 줄을 명령으로 알린다(최근 명령 기록). 편집기 등 대체 화면·여러 줄 붙여넣기·Shift+Enter 는 제외
        if (text.EndsWith('\r') && text.IndexOf('\r') == text.Length - 1 && !text.Contains('\x1b') &&
            !Buffer.IsAlternateScreen &&
            TerminalAssist.CommandFrom(TerminalAssist.TypedLine(Buffer) + text[..^1]) is { Length: > 0 } command)
        {
            Buffer.MarkCommand();
            LineSubmitted?.Invoke(command);
        }

        Input?.Invoke(text);
        RestartBlink();
    }

    private static bool IsSingleRune(string text)
    {
        return System.Text.Rune.TryGetRuneAt(text, 0, out var rune) && rune.Utf16SequenceLength == text.Length;
    }

    /// <summary>특수 키 하나(특수 키 막대) — 고정한 Ctrl·Alt·Shift 는 수식키로 붙는다.</summary>
    public void SendKey(Key key)
    {
        var modifiers = StickyModifiers?.Invoke() ?? KeyModifiers.None;
        if (EncodeKey(key, modifiers) is { } text) Send(text, false);
    }

    private string? EncodeKey(Key key, KeyModifiers modifiers, string? keySymbol = null)
    {
        return TerminalKeys.Encode(key, modifiers, Buffer.ApplicationCursorKeys, Buffer.NewLineMode, keySymbol);
    }

    /// <summary>
    ///     붙여넣기 — 줄바꿈은 CR 로(셸이 빈 줄을 더 실행하지 않게), 숨은 제어 문자는 뺀다. 괄호 붙여넣기 모드가 아니면
    ///     줄마다 바로 실행되므로 여러 줄은 먼저 묻는다.
    /// </summary>
    /// <param name="typed">붙여넣기를 기다리는 동안 친 것. 묻게 되면 버린다.</param>
    public async Task PasteAsync(string text, string typed = "")
    {
        text = CleanPaste(text.Replace("\r\n", "\r").Replace('\n', '\r'));
        if (text.Length == 0) return;

        var line = text.TrimEnd('\r');
        if (Buffer.BracketedPaste) text = "\x1b[200~" + text + "\x1b[201~";
        else if (!line.Contains('\r')) text = line; // 끝의 줄바꿈은 떼고 묻지 않는다(엑셀 칸에서 복사한 비밀번호 등) — 실행은 Enter 로
        else if (await ConfirmPasteAsync(text)) typed = "";
        else return;

        Send(text, false);
        Send(typed, false);
    }

    /// <summary>TAB·CR 말고 제어 문자(C0·DEL·C1)를 뺀다 — 셸이 명령으로 알아듣지 않게.</summary>
    public static string CleanPaste(string text)
    {
        var sb = new System.Text.StringBuilder(text.Length);
        foreach (var c in text)
            if (c is '\t' or '\r' || !char.IsControl(c))
                sb.Append(c);
        return sb.ToString();
    }

    private async Task<bool> ConfirmPasteAsync(string text)
    {
        var lines = text.TrimEnd('\r').Split('\r').Length;
        var preview = text.Length > 200 ? text[..200] + "…" : text;
        var paste = await Services.AppServices.Dialogs.ConfirmAsync(Localization.L.T("Terminal_PasteConfirmTitle"),
            Localization.L.T("Terminal_PasteConfirm", lines, preview.TrimEnd('\r').Replace('\r', '\n')),
            Localization.L.T("Terminal_PasteConfirmRun"));
        FocusInput();
        return paste;
    }

    /// <summary>Ctrl+V·Alt+V 를 붙여넣기로 쓰지 않고 그대로 보낸다(vim·emacs). Ctrl+Shift+V 와 단추로는 붙여넣는다.</summary>
    public bool PasteKeysToShell { get; set; }

    private void OnInputKeyDown(object? sender, KeyEventArgs e)
    {
        OnLinkKey(sender, e);
        var mods = e.KeyModifiers;
        // 한글 등 IME 가 조합 중이면 IME 에 맡긴다 — 글자가 확정된 뒤 입력 칸으로 들어온다
        if (e.Key == Key.ImeProcessed || _soft is null &&
            !string.IsNullOrEmpty(_preedit) && (mods & (KeyModifiers.Control | KeyModifiers.Alt)) == 0)
            return;

        if (e.Key == Key.F4 && mods == KeyModifiers.Alt) return; // 창 닫기 — 앱이 처리하면 Windows 가 창을 닫지 않는다

        if (e.Key == Key.Apps)
        {
            Menu?.Invoke(_link).ShowAt(_input);
            e.Handled = true;
            return;
        }

        // 고른 글이 있으면 Ctrl+C 는 복사 — 없으면 늘 하던 대로 중단(^C)
        var command = Platform.PlatformInfo.HasCommandKey;
        if (e.Key == Key.C && mods == KeyModifiers.Control && !command && GetSelectedText().Length > 0)
        {
            _ = CopyAsync();
            e.Handled = true;
            return;
        }

        // Ctrl+V 붙여넣기, Alt+V(맥은 Ctrl+V 도) 그림 붙여넣기 — Claude Code 의 키. 붙여넣을 것이 없으면 그 키를 그대로 보낸다
        if (e.Key == Key.V && mods is KeyModifiers.Control or KeyModifiers.Alt && !PasteKeysToShell &&
            StickyModifiers?.Invoke() is null or KeyModifiers.None)
        {
            _ = PasteFromClipboardAsync(mods == KeyModifiers.Control && !command, EncodeKey(e.Key, mods, e.KeySymbol));
            e.Handled = true;
            return;
        }

        // 복사·붙여넣기 단축키(Ctrl+Shift+C/V, ⌘C/V, Ctrl+Insert, Shift+Insert)
        if (mods is (KeyModifiers.Control | KeyModifiers.Shift) or KeyModifiers.Meta && e.Key is Key.C or Key.V ||
            mods is KeyModifiers.Control or KeyModifiers.Shift && e.Key == Key.Insert)
        {
            _ = e.Key == Key.C || e.Key == Key.Insert && mods == KeyModifiers.Control ? CopyAsync() : PasteOrTellAsync();
            e.Handled = true;
            return;
        }

        // 모두 선택(Ctrl+Shift+A, ⌘A) — Ctrl+A 는 셸에서 줄 처음으로
        if (e.Key == Key.A && mods is (KeyModifiers.Control | KeyModifiers.Shift) or KeyModifiers.Meta)
        {
            SelectAll();
            e.Handled = true;
            return;
        }

        if (SizeForKey(e.Key, mods) is { } size)
        {
            Zoom(size);
            e.Handled = true;
            return;
        }

        // Shift+PgUp/PgDn — 스크롤백. 대체 화면은 스크롤백이 없으니 프로그램에 그대로 보낸다
        if (mods == KeyModifiers.Shift && e.Key is Key.PageUp or Key.PageDown && !Buffer.IsAlternateScreen)
        {
            ScrollBy(e.Key == Key.PageUp ? Buffer.Rows - 1 : -(Buffer.Rows - 1));
            e.Handled = true;
            return;
        }

        // 고정 키는 보기만 — 실제로 보낼 때(Send) 풀린다. Shift·Ctrl 만 누른 것은 아무것도 보내지 않으니 그대로 남는다
        mods |= StickyModifiers?.Invoke() ?? KeyModifiers.None;
        if (EncodeKey(e.Key, mods, e.KeySymbol) is not { } text) return;

        Send(text, false);
        e.Handled = true;
    }

    /// <summary>입력 칸에 들어온 글자(PC 의 자판·IME 확정, 키보드 앱의 붙여넣기 단추).</summary>
    private void OnInputText(object? sender, TextChangedEventArgs e)
    {
        var text = _input.Text;
        if (string.IsNullOrEmpty(text) || char.IsHighSurrogate(text[^1])) return; // Windows 는 이모지를 반쪽씩 보낸다 — 나머지를 기다린다

        _input.Text = string.Empty;
        OnTyped(text);
    }

    /// <summary>
    ///     친 글 — 줄바꿈이 섞였거나 긴 글은 붙여넣기로(Gboard 클립보드·길게 눌러 붙여넣기·Cmd+V) 보내 괄호 붙여넣기가 적용된다.
    ///     끝의 줄바꿈 하나는 Enter 로 본다.
    /// </summary>
    private void OnTyped(string text)
    {
        var body = text.EndsWith("\r\n", StringComparison.Ordinal) ? text[..^2]
            : text.EndsWith('\n') || text.EndsWith('\r') ? text[..^1] : text;
        var enter = body.Length < text.Length;
        if (body.Contains('\n') || body.Contains('\r') || body.Length > Controls.SoftText.PasteThreshold)
        {
            _ = PasteAsync(text);
            return;
        }

        Send(enter ? body + (Buffer.NewLineMode ? "\r\n" : "\r") : body);
    }

    /// <summary>화면 키보드로 조합하던 글자를 보낸다.</summary>
    public void FinishComposing() => _soft?.Finish();

    private void OnInputFocusChanged()
    {
        _surface.InvalidateVisual();
        if (_focusReportQueued) return;

        // 키보드를 다시 열 때(SoftKeyboard.Show) 포커스가 잠깐 나갔다 돌아온다 — 정리된 뒤의 상태만 알린다
        _focusReportQueued = true;
        Dispatcher.UIThread.Post(() =>
        {
            _focusReportQueued = false;
            var focused = _input.IsFocused;
            if (focused == _focusReported) return;

            _focusReported = focused;
            if (Buffer.FocusReporting) Input?.Invoke(focused ? "\x1b[I" : "\x1b[O");
        }, DispatcherPriority.Background);
    }

    /// <summary>입력 칸의 조합 중 글자(한글 IME)를 지켜보고 커서 자리에 그린다.</summary>
    private void WatchPreedit()
    {
        if (_input.GetVisualDescendants().OfType<TextPresenter>().FirstOrDefault() is not { } presenter) return;

        presenter.PropertyChanged += (_, e) =>
        {
            if (e.Property != TextPresenter.PreeditTextProperty) return;

            _preedit = e.NewValue as string;
            _surface.InvalidateVisual();
        };
    }

    /// <summary>입력 칸을 커서 자리로 — IME 후보 창이 커서 옆에 뜬다.</summary>
    private void PlaceInput()
    {
        _input.Margin = new Thickness(Pad.Left + Buffer.CursorX * _renderer.CellWidth,
            Pad.Top + Buffer.CursorY * _renderer.CellHeight, 0, 0);
    }

    /// <summary>칸 크기(검사·도우미 배치용).</summary>
    public Size CellSize => new(_renderer.CellWidth, _renderer.CellHeight);

    // ------------------------------------------------------------ 그리기

    /// <summary>화면을 그린 횟수(검사용 — 동기화 출력 중에 그리지 않는지 본다).</summary>
    public long FramesDrawn { get; private set; }

    private void RenderTerminal(DrawingContext context)
    {
        FramesDrawn++;
        var r = _renderer;
        var bounds = _surface.Bounds;

        lock (Buffer.Gate)
        {
            r.BeginFrame(Buffer);
            r.BlinkOff = !_blinkOn;
            context.FillRectangle(r.Brush(r.ScreenBackground), new Rect(bounds.Size));
            var rows = Buffer.Rows;
            var columns = Buffer.Columns;
            var offset = Math.Min(ScrollOffset, Buffer.ScrollbackCount);
            for (var row = 0; row < rows; row++)
            {
                var line = Buffer.GetVisibleLine(row, offset);
                r.DrawLine(context, line, columns, new Point(Pad.Left, Pad.Top + row * r.CellHeight));
            }

            DrawFound(context, offset);
            DrawLink(context, offset);
            DrawSelection(context, offset);
            if (offset == 0) DrawCursor(context);
            DrawHandles(context);
            DrawLoupe(context, offset);
            UpdateBlinkTimer(r.DrewBlink || offset == 0 && CursorBlinks);
        }

        DrawScrollBar(context);
    }

    // ------------------------------------------------------------ 깜박임

    /// <summary>깜박임 주기 — xterm·VTE 와 같은 값.</summary>
    private const int BlinkMs = 530;

    private DispatcherTimer? _blinkTimer;
    private bool _blinkOn = true;

    /// <summary>DECSCUSR 홀수(1 블록·3 밑줄·5 막대)는 깜박이는 커서 — 기본(0)은 깜박이지 않는다.</summary>
    private bool CursorBlinks => Buffer.CursorStyle is 1 or 3 or 5 && Buffer.CursorVisible && _input.IsFocused;

    /// <summary>깜박일 것(깜박이는 글자·커서)이 화면에 있을 때만 시계를 돌린다.</summary>
    private void UpdateBlinkTimer(bool needed)
    {
        if (needed)
        {
            if (_blinkTimer is null)
            {
                _blinkTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(BlinkMs) };
                _blinkTimer.Tick += (_, _) =>
                {
                    _blinkOn = !_blinkOn;
                    _surface.InvalidateVisual();
                };
            }

            if (!_blinkTimer.IsEnabled) _blinkTimer.Start();
            return;
        }

        if (_blinkTimer is not { IsEnabled: true }) return;

        _blinkTimer.Stop();
        _blinkOn = true;
    }

    /// <summary>닫혔다 — 도는 시계는 닫은 터미널과 지난 출력을 붙잡아 둔다. 다시 붙으면 그릴 때 켜진다.</summary>
    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        UpdateBlinkTimer(false);
    }

    /// <summary>입력하면 깜박임을 켜진 때부터 다시 — 치는 동안 커서가 사라져 보이지 않게.</summary>
    private void RestartBlink()
    {
        _blinkOn = true;
        if (_blinkTimer is not { IsEnabled: true }) return;

        _blinkTimer.Stop();
        _blinkTimer.Start();
    }

    private void DrawCursor(DrawingContext context)
    {
        var r = _renderer;
        var x = Buffer.CursorX;
        var y = Buffer.CursorY;
        var origin = new Point(Math.Round(Pad.Left + x * r.CellWidth), Pad.Top + y * r.CellHeight);
        var line = Buffer.GetVisibleLine(y, 0);
        var cell = line.Cells[Math.Min(x, line.Cells.Length - 1)];
        var width = Math.Max((int)cell.Width, 1);
        var span = Math.Round(r.CellWidth * width);
        var (fg, bg, _) = r.Colors(cell);
        var cursorColor = Buffer.CursorColor ?? (fg == bg ? r.ScreenForeground : fg);

        // 조합 중 글자(한글 IME)를 커서 자리에 밑줄과 함께
        if (!string.IsNullOrEmpty(_preedit))
        {
            var px = origin.X;
            foreach (var rune in _preedit.EnumerateRunes())
            {
                var w = Math.Max(1, CharWidth.Of(rune.Value));
                var rect = new Rect(px, origin.Y, Math.Round(r.CellWidth * w), r.CellHeight);
                context.FillRectangle(r.Brush(0x264F78), rect);
                r.DrawSingle(context, rune.Value, w, false, r.Brush(0xFFFFFF), new Point(px, origin.Y));
                context.FillRectangle(r.Brush(0xFFFFFF), new Rect(px, rect.Bottom - 2, rect.Width, 2));
                px += rect.Width;
            }

            return;
        }

        if (!Buffer.CursorVisible) return;
        if (CursorBlinks && !_blinkOn) return;

        var brush = r.Brush(cursorColor);
        if (!_input.IsFocused)
        {
            var pen = new Pen(brush);
            context.DrawRectangle(null, pen, new Rect(origin.X + 0.5, origin.Y + 0.5, span - 1, r.CellHeight - 1));
            return;
        }

        switch (Buffer.CursorStyle)
        {
            case 3 or 4:
                context.FillRectangle(brush, new Rect(origin.X, origin.Y + r.CellHeight - 2, span, 2));
                return;
            case 5 or 6:
                context.FillRectangle(brush, new Rect(origin.X, origin.Y, 2, r.CellHeight));
                return;
        }

        context.FillRectangle(brush, new Rect(origin.X, origin.Y, span, r.CellHeight));
        if (cell.Rune is not (0 or ' ') && cell.Width > 0)
            r.DrawSingle(context, cell.Rune, width, cell.Flags.HasFlag(CellFlags.Bold), r.Brush(bg), origin,
                cell.Flags.HasFlag(CellFlags.Italic));
    }

    /// <summary>그리기 전용 — 입력 칸 아래에 깔린다.</summary>
    private sealed class Surface(TerminalView owner) : Control
    {
        public override void Render(DrawingContext context)
        {
            owner.RenderTerminal(context);
        }
    }
}
