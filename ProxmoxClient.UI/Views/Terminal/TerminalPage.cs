using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Data;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Avalonia.VisualTree;
using ProxmoxClient.Core.Vnc;
using ProxmoxClient.UI.Localization;
using ProxmoxClient.UI.Platform;
using ProxmoxClient.UI.Services;
using ProxmoxClient.UI.ViewModels;
using ProxmoxClient.UI.Views.Console;
using ProxmoxClient.UI.Views.Controls;

namespace ProxmoxClient.UI.Views.Terminal;

/// <summary>
///     터미널 화면(WPF TerminalWindow) — 위 도구 막대(재연결/연결 끊기 · 전원 · 복사 · 붙여넣기 · 찾기 · 글자 크기 · 더 보기),
///     가운데 터미널, 아래 상태 줄. 터치 기기는 특수 키 막대(Esc·Tab·Ctrl/Alt 고정·방향키·기호·F1~F12)를 더한다.
///     찾기 막대는 TerminalPage.Find.cs, 명령 기록·Tab 후보는 TerminalPage.Assist.cs.
///     연결된 셸은 뒤로 가기·연결 끊기 전에 묻는다(다시 열면 새 셸이라 하던 작업을 이어 볼 수 없다).
/// </summary>
public sealed partial class TerminalPage : ContentPage, IOwnsTouchDrag
{
    private readonly TerminalView _terminal;
    private readonly Button _reconnect;
    private readonly Button _disconnect;
    private readonly Button _copy;
    private readonly Button _paste;
    private readonly MenuItem _send;
    private readonly MenuItem _files;
    private readonly ToggleButton _ctrl;
    private readonly ToggleButton _alt;
    private readonly ToggleButton _shift;
    private readonly Border _more;
    private readonly Button? _fullScreen;
    private readonly MenuItem? _another;
    private TerminalViewModel? _vm;
    private (int Columns, int Rows) _pendingSize;

    /// <summary>키보드가 떠서 이보다 낮아지면(눕힌 휴대폰·작은 태블릿) 위아래 막대를 감춘다.</summary>
    private const double LowHeight = 300;

    /// <summary>PTY 크기를 보내기 전 기다리는 시간 — 크기 변경이 이만큼 멈추면 보낸다.</summary>
    private const int PtyResizeDelayMs = 120;

    private int _ptyGeneration;
    private bool _ptyPending;
    private bool _ptySizedSinceConnect;

    /// <param name="inWindow">PC 콘솔 창에 놓인다 — 제목은 창에 있으므로 페이지 막대를 숨기고 [전체 화면]을 더한다.</param>
    public TerminalPage(bool inWindow = false)
    {
        NavigationPage.SetHasNavigationBar(this, !inWindow);
        _terminal = new TerminalView { Input = text => _vm?.Send(text) };
        _terminal.SizeChanged2 += (columns, rows) =>
        {
            // 화면은 바로 바뀐다. 서버 PTY 크기는 창을 끄는 동안(창 끌기·키보드 애니메이션) 멈춘 뒤 한 번만 보낸다 — 크기마다
            // 보내면 셸·편집기가 그때마다 다시 그려 화면이 어지럽다. 연결 직후 첫 크기는 바로(같은 크기는 세션이 거른다)
            _pendingSize = (columns, rows);
            if (_vm is not { IsConnected: true } || !_ptySizedSinceConnect)
            {
                _ptySizedSinceConnect = _vm?.IsConnected == true;
                FlushPtySize();
                return;
            }

            // 마지막 변경만 보낸다(DispatcherTimer 는 헤드리스 검사에서 돌지 않아 지연 후 Post 로)
            var generation = ++_ptyGeneration;
            _ptyPending = true;
            _ = Task.Delay(PtyResizeDelayMs).ContinueWith(_ => Dispatcher.UIThread.Post(() =>
            {
                if (generation == _ptyGeneration && _ptyPending) FlushPtySize();
            }), TaskScheduler.Default);
        };
        _terminal.Upload = files => _vm!.Uploads.SendAsync(files, Navigator.For(this));
        _terminal.DropPlace = () => _vm is { IsConnected: true } vm ? vm.Uploads.Place : null;
        _terminal.SelectionChanged += has => _copy!.IsEnabled = has;
        _terminal.Zoomed += SaveFontSizeSoon;
        _terminal.Menu = BuildMenu;
        _terminal.DragTaken += TellShiftDrag;
        // 원격 복사(OSC 52 — tmux·vim·neovim 에서 복사) → 이 기기 클립보드
        _terminal.Buffer.ClipboardWrite += text => Dispatcher.UIThread.Post(() =>
            _ = ClipboardHelper.SetTextAsync(text, L.T("Terminal_RemoteCopied", text.Length)));
        _terminal.StickyModifiers = PeekSticky;
        _terminal.ClearStickyModifiers = ClearSticky;
        _terminal.LineSubmitted += command =>
        {
            _history?.Add(command);
            HideAssist();
        };

        var power = ConsoleToolbar.Button(L.T("Con_Power"), "IconPower")
            .WithMenu(ConsoleToolbar.PowerMenu(() => _vm), FocusUnlessFinding);
        power.Bind(IsVisibleProperty, new Binding(nameof(TerminalViewModel.CanPower)));
        _reconnect = ConsoleToolbar.Button(L.T("Console_Reconnect"), "IconRefresh", async () =>
        {
            if (_vm is not null) await _vm.ConnectAsync();
        });
        _disconnect = ConsoleToolbar.Button(L.T("MainWindow_02"), "IconLogOut", async () =>
        {
            if (_vm is { } vm && await vm.ConfirmLeaveAsync()) await vm.DisconnectAsync();
        });
        _copy = ConsoleToolbar.Button(L.T("TerminalWindow_02"), "IconCopy", async () =>
        {
            if (await _terminal.CopyAsync()) AppServices.Dialogs.Toast(L.T("TerminalWindow_M03"));
            _terminal.FocusInput();
        }, Tip(L.T("TerminalWindow_02"), "Ctrl+Shift+C"));
        _copy.IsEnabled = false;
        _paste = ConsoleToolbar.Button(L.T("TerminalWindow_04"), "IconClipboard", _terminal.PasteOrTellAsync, Tip(L.T("TerminalWindow_04"), "Ctrl+Shift+V"));
        var find = ConsoleToolbar.Button(L.T("Con_Find"), "IconSearch", () => Run(OpenFind), Tip(L.T("Con_FindHint"), "Ctrl+Shift+F"));
        _send = ConsoleToolbar.Item(L.T("Transfer_Pick"), PickFilesAsync, "IconUpload");
        _files = ConsoleToolbar.Item(L.T("Term_Files"), OpenFilesAsync, "IconFolder");
        var more = new MenuFlyout
        {
            Items =
            {
                _send, _files,
                new Separator(),
                ConsoleToolbar.Item(L.T("Term_SelectAll"), () => Run(_terminal.SelectAll)),
                ConsoleToolbar.Item(L.T("Term_CopyLast"), CopyLastAsync, "IconCopy"),
                ConsoleToolbar.Item(L.T("Con_CopyAll"), CopyAllAsync),
                ConsoleToolbar.Item(L.T("Term_Links"), ShowLinksAsync, "IconLink"),
                ConsoleToolbar.Item(L.T("Con_SaveOutput"), SaveOutputAsync, "IconDownload")
            }
        };
        var moreButton = ConsoleToolbar.Button(L.T("Common_More"), "IconMore").WithMenu(more, FocusUnlessFinding);
        List<Control> buttons = [_reconnect, _disconnect, power, _copy, _paste, find];
        if (PlatformInfo.IsDesktop)
        {
            buttons.Insert(3, ConsoleToolbar.Separator());
            buttons.Add(ConsoleToolbar.Separator());
            buttons.Add(ConsoleToolbar.Button("A−", null, () => Run(() => Zoom(-1)), Tip(L.T("Terminal_FontSmaller"), "Ctrl+-")));
            buttons.Add(ConsoleToolbar.Button("A+", null, () => Run(() => Zoom(1)), Tip(L.T("Terminal_FontLarger"), "Ctrl+=")));
            more.Items.Add(new Separator());
            more.Items.Add(ConsoleToolbar.Item(L.T("ConsoleSettingsWindow_01"), OpenSettingsAsync, "IconSettings")); // 휴대폰에는 터미널 설정이 없다
        }
        else
        {
            // 휴대폰은 접은 폴더블(344dp)에서도 한 줄에 들어가게 구분선을 빼고, 글자 크기는 메뉴로 — 두 손가락을 벌려도 바뀐다
            IconAssist.SetDropdown(moreButton, false);
            more.Items.Insert(3, ConsoleToolbar.Item(L.T("Terminal_FontLarger"), () => Run(() => Zoom(1))));
            more.Items.Insert(4, ConsoleToolbar.Item(L.T("Terminal_FontSmaller"), () => Run(() => Zoom(-1))));
            more.Items.Insert(5, new Separator());
            more.Items.Add(new Separator());
        }

        more.Items.Add(ConsoleToolbar.Item(GuideTitle, ShowGuideAsync, "IconCircleHelp"));
        buttons.Add(moreButton);
        if (inWindow)
        {
            _another = ConsoleToolbar.Item(L.T("Term_OpenAnother"), OpenAnotherAsync, "IconTerminal");
            more.Items.Insert(0, _another);
            _fullScreen = ConsoleToolbar.Button(L.T("Con_FullScreen"), "IconMaximize",
                () => Run(() => (TopLevel.GetTopLevel(this) as ConsoleWindow)?.ToggleFullScreen()),
                L.T("Con_FullScreenTip", ConsoleWindow.TerminalShortcut));
        }

        var toolbar = ConsoleToolbar.Bar(buttons, _fullScreen);
        DockPanel.SetDock(toolbar, Dock.Top);

        var stateText = new TextBlock { Classes = { "subtle" }, TextTrimming = TextTrimming.CharacterEllipsis };
        stateText.Bind(TextBlock.TextProperty, new Binding(nameof(TerminalViewModel.StateText)));
        var statusBar = new Border
        {
            BorderThickness = new Thickness(0, 1, 0, 0), Padding = new Thickness(10, 6), Child = stateText
        };
        statusBar.Bind(Border.BackgroundProperty, statusBar.GetResourceObservable("BrushPanel"));
        statusBar.Bind(Border.BorderBrushProperty, statusBar.GetResourceObservable("BrushBorder"));
        DockPanel.SetDock(statusBar, Dock.Bottom);

        // 특수 키 막대(터치)
        _ctrl = Toggle("Ctrl");
        _alt = Toggle("Alt");
        _shift = Toggle("Shift"); // Shift+Tab(모드 바꾸기·메뉴 뒤로)·Shift+방향키
        var main = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Children =
            {
                WithContent(KeyButton(L.T("Console_Keyboard"), _terminal.ToggleKeyboard, L.T("Console_Keyboard")), KeyboardIcon()),
                Key("Esc", Avalonia.Input.Key.Escape),
                // 후보가 여럿이면 목록으로. Shift 를 고정했으면 Shift+Tab(ESC [ Z)
                KeyButton("Tab", () =>
                {
                    if (_shift.IsChecked == true) _terminal.SendKey(Avalonia.Input.Key.Tab);
                    else _ = CompleteAsync();
                }, L.T("Terminal_Completions", "…")),
                _ctrl, // 여기부터 방향키까지는 밀지 않아도 보이게 — 화면 키보드에 없고 메뉴를 고를 때(Claude Code) 쓴다
                Key("↑", Avalonia.Input.Key.Up), Key("↓", Avalonia.Input.Key.Down),
                Key("←", Avalonia.Input.Key.Left), Key("→", Avalonia.Input.Key.Right),
                KeyButton(L.T("Terminal_HistoryButton"), ShowHistory, L.T("Terminal_History")),
                _shift, _alt,
                Text("|"), Text("-"), Text("/"), Text("~"),
                KeyButton("⋯", () => _more!.IsVisible = !_more.IsVisible, L.T("Console_MoreKeys"))
            }
        };
        var extra = new StackPanel { Orientation = Orientation.Horizontal };
        foreach (var (label, letter) in new[] { ("^C", 'c'), ("^D", 'd'), ("^Z", 'z'), ("^L", 'l'), ("^R", 'r') })
            extra.Children.Add(KeyButton(label, () => _terminal.Send(((char)(letter - 'a' + 1)).ToString(), false)));
        foreach (var (label, key) in new[]
                 {
                     ("Home", Avalonia.Input.Key.Home), ("End", Avalonia.Input.Key.End),
                     ("PgUp", Avalonia.Input.Key.PageUp), ("PgDn", Avalonia.Input.Key.PageDown),
                     ("Ins", Avalonia.Input.Key.Insert), ("Del", Avalonia.Input.Key.Delete)
                 })
            extra.Children.Add(Key(label, key));
        foreach (var symbol in new[] { "`", "\\", "*", "&", "$", ">", "<", "\"", "'", ";", ":" })
            extra.Children.Add(Text(symbol));
        for (var i = 0; i < 12; i++) extra.Children.Add(Key($"F{i + 1}", Avalonia.Input.Key.F1 + i));
        _more = new Border { IsVisible = false, Child = Row(extra) };

        var keysBar = new Border
        {
            Background = new SolidColorBrush(Color.Parse("#E0181818")),
            // 한 줄 — 넘치면 옆으로 밀어 본다(콘솔과 같은 규칙, 두 줄로 꺾이지 않게)
            Child = new StackPanel { Spacing = 2, Children = { _more, Row(main) } }, IsVisible = PlatformInfo.IsTouch
        };
        DockPanel.SetDock(keysBar, Dock.Bottom);
        void Lay(bool low)
        {
            // 여섯 줄은 남아야 Claude Code 에 치는 글이 보인다
            toolbar.IsVisible = !low;
            statusBar.IsVisible = PlatformInfo.IsDesktop && !low;
            keysBar.Padding = low ? new Thickness(4, 0) : new Thickness(4, 4, 4, 6);
            foreach (var key in main.Children) key.MinHeight = TextScale.Of(low ? 36 : 40);
        }

        Lay(false);
        if (PlatformInfo.IsTouch)
            SizeChanged += (_, e) => Lay(e.NewSize.Height < LowHeight && this.FindAncestorOfType<AppShell>()?.KeyboardInset > 0);

        _terminalHost = new Grid { Children = { _terminal, new StatusCard() } };
        Content = new DockPanel
        {
            Children = { toolbar, statusBar, keysBar, _terminalHost }
        };
        Background = Brushes.Black;
        DataContextChanged += (_, _) => Attach(DataContext as TerminalViewModel);
        Loaded += (_, _) => _terminal.FocusInput();
        AddHandler(KeyDownEvent, OnFindShortcut, RoutingStrategies.Tunnel);
        // 조합하던 글자가 막대의 키보다 먼저 가게 — 고정 키도 그 뒤의 글자부터 붙는다
        AddHandler(PointerPressedEvent, (_, _) => _terminal.FinishComposing(), RoutingStrategies.Tunnel);
        Navigating += async e =>
        {
            // 위 막대 뒤로·기기의 뒤로 가기 — 앱이 스스로 닫는 것은 묻지 않는다
            if (e.NavigationType != NavigationType.Pop || Navigator.For(this).IsClosing || _vm is not { } vm) return;

            e.Cancel = CloseOnTop() || !await vm.ConfirmLeaveAsync();
        };
    }

    /// <summary>뒤로 가기에 먼저 닫을 것 — 찾기 막대, 기록·후보 목록, 손가락으로 고른 글. 닫을 것이 없으면 false.</summary>
    private bool CloseOnTop()
    {
        if (IsFinding) CloseFind();
        else if (_assist?.IsVisible == true) HideAssist();
        else if (PlatformInfo.IsTouch && _terminal.HasBar) _terminal.ClearSelection();
        else return false;

        return true;
    }

    /// <summary>PC 는 툴팁에 단축키도 적는다.</summary>
    private static string Tip(string label, string shortcut)
    {
        return PlatformInfo.IsTouch ? label : $"{label} ({PlatformInfo.Shortcut(shortcut)})";
    }

    private static Task Run(Action action)
    {
        action();
        return Task.CompletedTask;
    }

    private void Zoom(int step)
    {
        _terminal.Zoom(_terminal.TerminalFontSize + step);
    }

    public void SetFullScreen(bool on)
    {
        _fullScreen!.Content = L.T(on ? "Con_LeaveFullScreen" : "Con_FullScreen");
    }

    public TerminalView Terminal => _terminal;

    /// <summary>터미널과 그 위 겹침(상태 안내·도우미 목록).</summary>
    private readonly Grid _terminalHost;

    private void Attach(TerminalViewModel? vm)
    {
        if (_vm is not null) _vm.PropertyChanged -= OnVmChanged;
        _vm = vm;
        if (vm is null) return;

        Header = vm.Title;
        _files.IsVisible = vm.Guest is not null;
        _another?.IsVisible = vm.Target is { Kind: null, Command: null }; // 게스트의 콘솔은 하나라 같은 화면이 나온다
        vm.Output = _terminal.Write;
        vm.ShellReplaced = _terminal.StartOver;
        // 최근 명령 기록 — 서버·대상마다 따로(이 기기에만). [기록] 단추가 없는 PC 에는 남기지 않는다
        _history = PlatformInfo.IsTouch ? new TerminalHistory($"{vm.Api.Profile.Host}:{vm.Api.Profile.Port}|{vm.Target.BasePath}") : null;
        vm.PropertyChanged += OnVmChanged;
        _ptyPending = false;
        _ptySizedSinceConnect = false;
        _pendingSize = (_terminal.Buffer.Columns, _terminal.Buffer.Rows);
        vm.Resize(_terminal.Buffer.Columns, _terminal.Buffer.Rows);
        UpdateButtons();
        _ = ApplySettingsAsync();
    }

    /// <summary>콘솔 설정의 터미널 글꼴·크기 — 휴대폰은 크기를 따로 둔다.</summary>
    private async Task ApplySettingsAsync()
    {
        var settings = await new ConsoleSettingsStore().LoadAsync();
        _terminal.SetFontFamily(settings.TerminalFontFamily);
        _terminal.SetFontSize(FontSizeOf(settings));
        _terminal.RightClickOpensMenu = settings.TerminalRightClickMenu;
        _terminal.PasteKeysToShell = settings.TerminalPasteKeysToShell;
        if (_vm is not null) _vm.PasteKeysToShell = settings.TerminalPasteKeysToShell;
    }

    /// <summary>설정의 글자 크기(px). 고른 적이 없으면 화면에 맞춘 크기.</summary>
    internal static int FontSizeOf(ConsoleSettings s)
    {
        if (!PlatformInfo.IsDesktop) return s.PhoneTerminalFontSize ?? TerminalView.DefaultFontSize;

        return s.TerminalFontChosen || s.TerminalFontSize != ConsoleSettings.DefaultTerminalFontSize
            ? s.TerminalFontSize + 1 // 설정은 pt, 화면은 px
            : TerminalView.DefaultFontSize;
    }

    /// <summary>글자 크기(px)를 설정에 적는다. 화면에 맞춘 크기로 되돌렸으면 고르지 않은 것이다.</summary>
    internal static ConsoleSettings WithFontSize(ConsoleSettings s, int size)
    {
        var chosen = size != TerminalView.DefaultFontSize;
        if (!PlatformInfo.IsDesktop) return s with { PhoneTerminalFontSize = chosen ? size : null };

        return s with { TerminalFontSize = chosen ? size - 1 : ConsoleSettings.DefaultTerminalFontSize, TerminalFontChosen = chosen };
    }

    private const int FontSaveDelayMs = 500;
    private int _fontGeneration;

    /// <summary>바꾼 글자 크기를 이 기기에 저장한다 — 이어서 바꾸는 동안은 기다렸다가 마지막 것만.</summary>
    private async void SaveFontSizeSoon()
    {
        var generation = ++_fontGeneration;
        await Task.Delay(FontSaveDelayMs);
        if (generation != _fontGeneration) return;

        var size = (int)Math.Round(_terminal.TerminalFontSize);
        await ConsoleMemory.SaveAsync(s => WithFontSize(s, size));
    }

    private Task OpenAnotherAsync()
    {
        ConsoleWindows.TryShow(new TerminalViewModel(_vm!.Api, _vm.Target, _vm.Title), another: true);
        return Task.CompletedTask;
    }

    private async Task OpenSettingsAsync()
    {
        await Navigator.For(this).PushViewAsync(L.T("ConsoleSettingsWindow_01"), new Settings.ConsoleSettingsPage(
            await new ConsoleSettingsStore().LoadAsync(), Settings.ConsoleSettingsTab.Terminal, saved => _ = ApplySettingsAsync()));
    }

    /// <summary>지난 출력까지 모두 복사한다. 전체 화면 프로그램은 지난 글을 스스로 갖고 있어 보이는 데까지만이다.</summary>
    private Task CopyAllAsync()
    {
        return ClipboardHelper.SetTextAsync(_terminal.GetAllText(), _terminal.Buffer.IsAlternateScreen ? L.T("Term_CopiedScreen") : null);
    }

    /// <summary>마지막으로 실행한 명령의 결과만 복사한다.</summary>
    private async Task CopyLastAsync()
    {
        if (_terminal.Buffer.LastOutput() is not var (command, output))
        {
            AppServices.Dialogs.Toast(L.T("Term_NoLast"));
            return;
        }

        if (command.Length > 30) command = command[..30] + "…";
        await ClipboardHelper.SetTextAsync(output, L.T("Term_CopiedLast", command, output.Count(c => c == '\n') + 1));
    }

    /// <summary>지난 출력까지 모두 글로 저장한다.</summary>
    private Task SaveOutputAsync()
    {
        return FileSaver.SaveAsync(this, _vm!.Guest?.Name ?? _vm.Target.Node, FilePickerFileTypes.TextPlain, "txt",
            stream => stream.Write(System.Text.Encoding.UTF8.GetBytes(_terminal.GetAllText() + "\n")));
    }

    /// <summary>기다리던 PTY 크기를 지금 보낸다.</summary>
    private void FlushPtySize()
    {
        _ptyPending = false;
        _vm?.Resize(_pendingSize.Columns, _pendingSize.Rows);
    }

    private void OnVmChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(TerminalViewModel.IsConnected))
        {
            // 새로 연결됨 — 기다리던 크기는 바로 보내고, 다음 첫 크기 변경도 바로
            _ptySizedSinceConnect = false;
            if (_ptyPending) FlushPtySize();
            _terminal.IsLive = _vm?.IsConnected == true;
        }

        if (e.PropertyName is nameof(TerminalViewModel.IsConnected) or nameof(TerminalViewModel.IsConnecting))
            UpdateButtons();
        if (e.PropertyName == nameof(TerminalViewModel.IsConnected) && _vm?.IsConnected == true) _terminal.FocusInput();
    }

    /// <summary>연결 중이면 '연결 끊기', 끊겼으면 '재연결' — 같은 자리에서 바뀐다(WPF 와 같다).</summary>
    private void UpdateButtons()
    {
        var connected = _vm?.IsConnected == true;
        _disconnect.IsVisible = connected;
        _reconnect.IsVisible = !connected;
        _reconnect.IsEnabled = _vm?.IsConnecting != true;
        _paste.IsEnabled = _send.IsEnabled = connected;
    }

    /// <summary>고정해 둔 수식키 — 터미널이 실제로 무언가를 보낼 때 붙이고 <see cref="ClearSticky" /> 로 푼다.</summary>
    private KeyModifiers PeekSticky()
    {
        return (_ctrl.IsChecked == true ? KeyModifiers.Control : 0) | (_alt.IsChecked == true ? KeyModifiers.Alt : 0) |
               (_shift.IsChecked == true ? KeyModifiers.Shift : 0);
    }

    private void ClearSticky()
    {
        _ctrl.IsChecked = _alt.IsChecked = _shift.IsChecked = false;
    }

    /// <summary>한 줄 가로 스크롤(스크롤 막대는 숨기고 손가락으로 민다).</summary>
    private static ScrollViewer Row(Control content)
    {
        return new ScrollViewer
        {
            Content = content, HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Hidden,
            VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled
        };
    }

    private Button Key(string label, Key key)
    {
        return KeyButton(label, () => _terminal.SendKey(key));
    }

    private Button Text(string text)
    {
        return KeyButton(text, () => _terminal.Send(text));
    }

    /// <summary>키보드 단추 내용 — 글꼴에 없을 수 있는 ⌨ 기호 대신 앱 아이콘.</summary>
    private static Avalonia.Controls.Shapes.Path KeyboardIcon()
    {
        var icon = new Avalonia.Controls.Shapes.Path { Classes = { "icon" }, Stroke = Brushes.White };
        if (Application.Current?.TryGetResource("IconKeyboard", Application.Current.ActualThemeVariant, out var data) == true)
            icon.Data = data as Geometry;
        return icon;
    }

    private static Button WithContent(Button button, Control content)
    {
        button.Content = content;
        return button;
    }

    private static Button KeyButton(string label, Action click, string? tip = null)
    {
        var button = new Button
        {
            Content = label, MinWidth = TextScale.Of(40), MinHeight = TextScale.Of(40), Margin = new Thickness(2), Padding = new Thickness(8, 4),
            Foreground = Brushes.White, Background = new SolidColorBrush(Color.Parse("#3A3A3A")),
            HorizontalContentAlignment = HorizontalAlignment.Center, VerticalContentAlignment = VerticalAlignment.Center, Focusable = false
        };
        if (tip is not null) ToolTip.SetTip(button, tip);
        button.Click += (_, _) => click();
        return button;
    }

    private static ToggleButton Toggle(string label)
    {
        return new ToggleButton
        {
            Content = label, MinWidth = TextScale.Of(46), MinHeight = TextScale.Of(40), Margin = new Thickness(2), Padding = new Thickness(8, 4),
            Foreground = Brushes.White, Background = new SolidColorBrush(Color.Parse("#3A3A3A")),
            HorizontalContentAlignment = HorizontalAlignment.Center, VerticalContentAlignment = VerticalAlignment.Center, Focusable = false
        };
    }
}
