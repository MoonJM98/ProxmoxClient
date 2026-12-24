using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Styling;
using ProxmoxClient.Core.Vnc;
using ProxmoxClient.UI.Localization;
using ProxmoxClient.UI.Platform;
using ProxmoxClient.UI.Services;
using ProxmoxClient.UI.Views.Controls;
using ProxmoxClient.UI.Views.Shared;

namespace ProxmoxClient.UI.Views.Console;

/// <summary>콘솔의 단추와 메뉴 — 휴대폰·태블릿은 버블로 여는 위·아래 막대, PC 창은 위 도구 막대.</summary>
public sealed partial class ConsolePage
{
    private static readonly (int Xt, int Keysym)
        CtrlKey = (SoftKeys.XtControlL, KeySyms.ControlL), AltKey = (SoftKeys.XtAltL, KeySyms.AltL),
        ShiftKey = (SoftKeys.XtShiftL, KeySyms.ShiftL), WinKey = (SoftKeys.XtSuperL, KeySyms.SuperL);

    /// <summary>[키 보내기 ▾] — PC 운영체제가 가로채거나 화면 키보드로 누르기 어려운 조합.</summary>
    private static readonly (string Label, (int Xt, int Keysym)[] Keys)[] Combinations =
    [
        ("Ctrl+Shift+Esc", [CtrlKey, ShiftKey, Special(KeySyms.Escape)]),
        ("Ctrl+Esc", [CtrlKey, Special(KeySyms.Escape)]),
        ("Alt+Tab", [AltKey, Special(KeySyms.Tab)]),
        ("Alt+F4", [AltKey, Special(KeySyms.F1 + 3)]),
        ("Win", [WinKey]),
        ("Win+R", [WinKey, (0x13, 'r')]),
        ("Win+L", [WinKey, (0x26, 'l')]),
        ("PrintScreen", [(0xE037, KeySyms.Print)])
    ];

    private Button? _fullScreen;

    private static (int Xt, int Keysym) Special(int keysym) => (SoftKeys.XtForKeysym(keysym), keysym);

    // ------------------------------------------------------------- 막대

    /// <summary>PC 창의 도구 막대 — 물리 키보드가 있으므로 키 하나짜리 단추는 두지 않는다.</summary>
    private Border BuildWindowBar()
    {
        var power = ConsoleToolbar.Button(L.T("Con_Power"), "IconPower").WithMenu(ConsoleToolbar.PowerMenu(() => _vm), FocusScreen);
        var powerLine = ConsoleToolbar.Separator();
        power.Bind(IsVisibleProperty, new Avalonia.Data.Binding(nameof(ViewModels.ConsoleViewModel.CanPower)));
        powerLine.Bind(IsVisibleProperty, new Avalonia.Data.Binding(nameof(ViewModels.ConsoleViewModel.CanPower)));
        _fullScreen = ConsoleToolbar.Button(L.T("Con_FullScreen"), "IconMaximize", () =>
        {
            (TopLevel.GetTopLevel(this) as ConsoleWindow)?.ToggleFullScreen();
            return Task.CompletedTask;
        }, L.T("Con_FullScreenTip", ConsoleWindow.ScreenShortcut));
        var image = new MenuFlyout
        {
            Items =
            {
                ConsoleToolbar.Item(L.T("Con_SaveToFile"), SaveScreenAsync, "IconDownload"),
                ConsoleToolbar.Item(L.T("Con_CopyImage"), CopyScreenAsync, "IconCopy")
            }
        };
        var settings = ConsoleToolbar.Button(L.T("MainWindow_04"), "IconSettings", OpenSettingsAsync, L.T("ConsoleSettingsWindow_01"));
        return ConsoleToolbar.Bar(
        [
            power, powerLine,
            ConsoleToolbar.Button("Ctrl+Alt+Del", null, SendCtrlAltDelAsync),
            ConsoleToolbar.Button(L.T("Con_SendKeys"), "IconKeyboard").WithMenu(KeysMenu(), FocusScreen),
            ConsoleToolbar.Button(L.T("Con_Clipboard"), "IconClipboard").WithMenu(ClipboardMenu(), FocusScreen),
            ConsoleToolbar.Separator(), _viewMode, _fullScreen,
            ConsoleToolbar.Button(L.T("Con_SaveScreen"), "IconCamera").WithMenu(image, FocusScreen)
        ], settings);
    }

    /// <summary>버블 메뉴의 위쪽 막대 — 뒤로 · 제목 · 누르기 방식 · 화면 모드 · 더 보기(화면 저장 · 조작 안내 · 콘솔 설정).</summary>
    private Border BuildTouchTop()
    {
        var back = KeyButton(L.T("Console_Back"), async (_, _) => await AppServices.Navigator.PopAsync());
        var more = IconKey("IconMore", L.T("Common_More"));
        more.Flyout = new MenuFlyout
        {
            Placement = PlacementMode.BottomEdgeAlignedRight,
            Items =
            {
                ConsoleToolbar.Item(L.T("Con_SaveScreen"), SaveScreenAsync, "IconCamera"),
                ConsoleToolbar.Item(L.T("Con_Guide"), ShowGuideAsync, "IconCircleHelp"),
                new Separator(),
                ConsoleToolbar.Item(L.T("ConsoleSettingsWindow_01"), OpenSettingsAsync, "IconSettings")
            }
        };
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto,Auto,Auto") };
        foreach (var control in new Control[] { back, _title, _mode, _viewMode, more })
        {
            Grid.SetColumn(control, grid.Children.Count);
            grid.Children.Add(control);
        }

        return new Border
        {
            Background = new SolidColorBrush(Color.Parse("#99000000")), Padding = new Thickness(4),
            VerticalAlignment = VerticalAlignment.Top, IsVisible = false, Child = grid
        };
    }

    /// <summary>
    ///     버블 메뉴의 아래쪽 막대 — 화면 위에 반투명하게 겹친다. 첫 줄은 메뉴와 마우스 단추(좁으면 두 줄), 둘째 줄은
    ///     특수키(넘치면 옆으로 민다). ⋯ 를 누르면 F1~F12 등이 그 사이에 펼쳐진다.
    /// </summary>
    private Border BuildTouchKeys()
    {
        var power = KeyButton(L.T("Con_Power")).WithMenu(ConsoleToolbar.PowerMenu(() => _vm), Nothing);
        power.Bind(IsVisibleProperty, new Avalonia.Data.Binding(nameof(ViewModels.ConsoleViewModel.CanPower)));
        var commands = new WrapPanel
        {
            Children =
            {
                KeyButton("Ctrl+Alt+Del", async (_, _) => await SendCtrlAltDelAsync()),
                KeyButton(L.T("Con_SendKeys")).WithMenu(KeysMenu(), Nothing),
                KeyButton(L.T("Con_Clipboard")).WithMenu(ClipboardMenu(), Nothing),
                power,
                MouseButton("Rem_Hold", GestureInterpreter.Left),
                MouseButton("Rem_MiddleClick", GestureInterpreter.Middle),
                MouseButton("Rem_RightClick", GestureInterpreter.Right)
            }
        };

        // 태블릿은 폭이 넉넉해 꺾어서 모두 보인다
        Panel extra = PlatformInfo.IsDesktop ? new WrapPanel() : new StackPanel { Orientation = Orientation.Horizontal };
        foreach (var (label, sym) in new[]
                 {
                     ("Home", KeySyms.Home), ("End", KeySyms.End), ("PgUp", KeySyms.PageUp), ("PgDn", KeySyms.PageDown),
                     ("Ins", KeySyms.Insert), ("Del", KeySyms.Delete), ("⌫", KeySyms.BackSpace), ("↵", KeySyms.Return)
                 })
            extra.Children.Add(Key(label, sym));
        for (var i = 0; i < 12; i++) extra.Children.Add(Key($"F{i + 1}", KeySyms.F1 + i));
        // 오른쪽 Alt — 한국어 Windows 는 이것을 한/영으로 쓰는 경우가 많다
        extra.Children.Add(KeyButton("R-Alt", (_, _) => TapKey(SoftKeys.XtAltR, KeySyms.AltR), L.T("Console_RightAltTip")));
        var more = new Border { IsVisible = false, Child = PlatformInfo.IsDesktop ? extra : Row(extra) };

        var keyboard = IconKey("IconKeyboard", L.T("Console_Keyboard"), (_, _) => ShowKeyboard());
        var main = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Children =
            {
                keyboard,
                KeyButton("⋯", (_, _) => more.IsVisible = !more.IsVisible, L.T("Console_MoreKeys")),
                Key("Esc", KeySyms.Escape), Key("Tab", KeySyms.Tab), _ctrl, _alt, _shift, _super,
                // 한/영 — 게스트 입력기를 한글로 바꾼 뒤 화면 키보드 한글이 두벌식 키로 들어가 조합된다
                KeyButton(L.T("Console_HangulKey"), (_, _) => TapKey(SoftKeys.XtHangul, KeySyms.Hangul), L.T("Console_HangulTip")),
                Key("←", KeySyms.Left), Key("↑", KeySyms.Up), Key("↓", KeySyms.Down), Key("→", KeySyms.Right)
            }
        };
        return new Border
        {
            Background = new SolidColorBrush(Color.Parse("#66000000")), Padding = new Thickness(4, 4, 4, 6),
            VerticalAlignment = VerticalAlignment.Bottom, IsVisible = false,
            Child = new StackPanel { Spacing = 2, Children = { commands, more, Row(main) } }
        };
    }

    /// <summary>전체 화면에서는 도구 막대를 감추고 버블로 연다 — 화면 위에 겹쳐 원격 화면 크기가 바뀌지 않는다.</summary>
    public void SetFullScreen(bool on)
    {
        _fullScreen!.Content = L.T(on ? "Con_LeaveFullScreen" : "Con_FullScreen");
        ((WrapPanel)_fullScreen.Parent!).InvalidateArrange(); // 막대가 숨은 동안 바뀐 단추 폭은 저절로 반영되지 않는다
        Grid.SetRow(_top, on ? 1 : 0);
        _top.VerticalAlignment = on ? VerticalAlignment.Top : VerticalAlignment.Stretch;
        _bubble.IsVisible = on;
        SetMenuOpen(!on);
    }

    public void FocusScreen()
    {
        _surface.Focus();
    }

    private static void Nothing()
    {
    }

    // ------------------------------------------------------------- 메뉴

    private MenuFlyout KeysMenu()
    {
        var menu = new MenuFlyout();
        menu.Items.Add(ConsoleToolbar.Item("Ctrl+Alt+Del", SendCtrlAltDelAsync));
        foreach (var (label, keys) in Combinations) menu.Items.Add(KeyItem(label, keys));

        menu.Items.Add(new Separator());
        // PC 키보드에 없거나 운영체제가 먼저 쓰는 키
        menu.Items.Add(KeyItem(L.T("Console_HangulKey"), [(SoftKeys.XtHangul, KeySyms.Hangul)]));
        menu.Items.Add(KeyItem(L.T("Con_RightAlt"), [(SoftKeys.XtAltR, KeySyms.AltR)]));
        menu.Items.Add(FunctionKeys("F1~F12", 12, []));
        menu.Items.Add(FunctionKeys("Ctrl+Alt+F1~F6", 6, [CtrlKey, AltKey]));
        return menu;
    }

    private MenuItem FunctionKeys(string label, int count, (int Xt, int Keysym)[] with)
    {
        var item = new MenuItem { Header = label };
        var prefix = label[..label.IndexOf("F1", StringComparison.Ordinal)];
        for (var i = 0; i < count; i++) item.Items.Add(KeyItem($"{prefix}F{i + 1}", [.. with, Special(KeySyms.F1 + i)]));
        return item;
    }

    private MenuItem KeyItem(string label, (int Xt, int Keysym)[] keys)
    {
        return ConsoleToolbar.Item(label, () =>
        {
            PressTogether(keys);
            return Task.CompletedTask;
        });
    }

    /// <summary>차례로 누르고 거꾸로 뗀다.</summary>
    private void PressTogether((int Xt, int Keysym)[] keys)
    {
        foreach (var (xt, keysym) in keys) SendKey(xt, keysym, true);
        foreach (var (xt, keysym) in keys.Reverse()) SendKey(xt, keysym, false);
    }

    private async Task SendCtrlAltDelAsync()
    {
        _typing?.Cancel(); // 넣던 글과 섞이지 않게
        if (_vm is { } vm && await AppServices.Dialogs.ConfirmAsync(L.T("Console_CadTitle"), L.T("Console_CadText"),
                L.T("Console_CadSend")))
            await vm.Vnc.SendCtrlAltDelAsync();
        FocusScreen();
    }

    /// <summary>
    ///     클립보드와 파일 — 맨 위에 게스트와 이어져 있는지 보인다. RDP 는 클립보드를 저절로 나눠 쓰므로 붙여넣기·복사가 없다.
    /// </summary>
    private MenuFlyout ClipboardMenu()
    {
        var state = ConsoleToolbar.Item(string.Empty, async () =>
        {
            if (await ClipboardProblemAsync() is { } problem) await AppServices.Dialogs.AlertAsync(L.T("Con_Clipboard"), problem);
        }, "IconInfo");
        var paste = ConsoleToolbar.Item(L.T("Console_PasteToGuest"), () => UseClipboardAsync(PasteToGuestAsync), "IconClipboard", L.T("Console_PasteToGuestTip"));
        var type = ConsoleToolbar.Item(L.T("Console_TypeClipboard"), () => UseClipboardAsync(TypeClipboardAsync), "IconKeyboard", L.T("Console_TypeClipboardTip"));
        var copy = ConsoleToolbar.Item(L.T("Console_CopyFromGuest"), () => UseClipboardAsync(CopyFromGuestAsync), "IconCopy", L.T("Console_CopyFromGuestTip"));
        var pick = ConsoleToolbar.Item(L.T("Transfer_Pick"), PickFilesAsync, "IconUpload");
        var copied = ConsoleToolbar.Item(L.T("Rem_UploadCopied"), () => UseClipboardAsync(UploadCopiedAsync), "IconUpload");
        var menu = new MenuFlyout { Items = { state, paste, type, copy, new Separator(), pick, copied } };
        menu.Opening += async (_, _) =>
        {
            paste.IsVisible = copy.IsVisible = _vm?.Protocol == ConsoleProtocol.Vnc;
            foreach (var item in new[] { paste, type, copy, pick, copied })
                item.IsEnabled = _vm?.IsConnected == true && !IsTyping;

            state.IsVisible = false; // 아직 확인하는 중일 수 있다
            var problem = await ClipboardProblemAsync();
            var shared = problem is null && (_vm?.Protocol == ConsoleProtocol.Rdp || await SyncsClipboardAsync());
            state.Header = L.T(shared ? "Rem_ClipShared" : "Rem_ClipNotLinked");
            state.IsEnabled = !shared;
            state.IsVisible = _vm?.IsConnected == true && (shared || problem is not null);
        };
        return menu;
    }

    // ------------------------------------------------------------- 단추

    /// <summary>한 줄 가로 스크롤(스크롤 막대는 숨기고 손가락으로 민다).</summary>
    private static ScrollViewer Row(Control content)
    {
        return new ScrollViewer
        {
            Content = content, HorizontalScrollBarVisibility = ScrollBarVisibility.Hidden,
            VerticalScrollBarVisibility = ScrollBarVisibility.Disabled
        };
    }

    private Button Key(string label, int keysym)
    {
        return KeyButton(label, (_, _) => Tap(keysym));
    }

    /// <summary>글자 대신 앱 아이콘 — ⌨·⋮ 같은 기호는 글꼴에 없을 수 있다.</summary>
    private static Button IconKey(string iconKey, string tip, EventHandler<RoutedEventArgs>? click = null)
    {
        var button = KeyButton(null, click, tip);
        IconAssist.SetIcon(button, RowDetailSheet.Icon(iconKey));
        return button;
    }

    private static Button KeyButton(string? label, EventHandler<RoutedEventArgs>? click = null, string? tip = null)
    {
        var button = new Button
        {
            Content = label, Margin = new Thickness(2), Padding = new Thickness(10, 6),
            Foreground = Brushes.White, Background = new SolidColorBrush(Color.Parse("#B03A3A3A")),
            HorizontalContentAlignment = HorizontalAlignment.Center, VerticalContentAlignment = VerticalAlignment.Center, Focusable = false
        };
        button.Scaled(b => (b.MinWidth, b.MinHeight) = (TextScale.Of(44), TextScale.Of(40)));
        if (tip is not null) ToolTip.SetTip(button, tip);
        if (click is not null) button.Click += click;
        return button;
    }

    /// <summary>
    ///     고정 키 — 한 번 누르면 다음 키 하나에만 붙고, 이어서 또 누르면 게스트에 계속 눌러 둔다(Alt 를 누른 채 Tab 여러 번).
    ///     다시 누르면 뗀다.
    /// </summary>
    private ToggleButton Toggle(string label, int xt, int keysym)
    {
        var toggle = StickyButton(label, L.T("Con_StickyTip"));
        toggle.IsThreeState = true;
        toggle.Tag = (xt, keysym);
        toggle.PropertyChanged += (_, e) =>
        {
            if (e.Property != ToggleButton.IsCheckedProperty) return;

            if (e.NewValue is null) SendModifier(toggle, true);
            else if (e.OldValue is null) SendModifier(toggle, false);
        };
        return toggle;
    }

    /// <summary>마우스 단추 — 손짓 없이 쓴다. 터치 모드는 다음에 누르는 자리에서, 마우스 모드는 커서 자리에서.</summary>
    private ToggleButton MouseButton(string labelKey, int button)
    {
        var gestures = _surface.Gestures;
        var toggle = StickyButton(L.T(labelKey), L.T(labelKey + "Tip"));
        toggle.Click += (_, _) =>
        {
            gestures.UseButton(button);
            Update(); // 누르면 저절로 바뀐 표시를 실제 상태로
            if (gestures.IsHolding) HintOnce("Rem_HoldStarted");
            else if (gestures.NextButton != 0) HintOnce(button == GestureInterpreter.Left ? "Rem_HoldNext" : "Rem_ClickNext");
        };
        gestures.ButtonsChanged += Update;
        return toggle;

        void Update() => toggle.IsChecked = button == GestureInterpreter.Left && gestures.IsHolding ? null : gestures.NextButton == button;
    }

    /// <summary>띠를 보이는 시간 — 누를 단추가 있는 것과 알리기만 하는 것.</summary>
    private const int NoteSeconds = 10, HintSeconds = 4;

    private readonly HashSet<string> _hinted = [];

    /// <summary>이 콘솔에서 처음 한 번만 알린다 — 띠에 다른 것이 떠 있으면 다음 기회에.</summary>
    private void HintOnce(string key, params (string Label, Func<Task> Run)[] actions)
    {
        if (!_note.IsVisible && _hinted.Add(key)) _note.Show(L.T(key), actions.Length > 0 ? NoteSeconds : HintSeconds, actions);
    }

    /// <summary>눌러 두는 단추 — 다음 한 번에 쓸 것은 강조색, 계속 누르고 있는 것(<c>IsChecked</c> 가 null)은 주황.</summary>
    private static ToggleButton StickyButton(string label, string tip)
    {
        var toggle = new ToggleButton
        {
            Content = label, Margin = new Thickness(2), Padding = new Thickness(10, 6), Foreground = Brushes.White,
            Background = new SolidColorBrush(Color.Parse("#B03A3A3A")), Focusable = false,
            HorizontalContentAlignment = HorizontalAlignment.Center, VerticalContentAlignment = VerticalAlignment.Center
        };
        toggle.Scaled(t => (t.MinWidth, t.MinHeight) = (TextScale.Of(48), TextScale.Of(40)));
        ToolTip.SetTip(toggle, tip);
        toggle.Styles.Add(new Style(x => x.OfType<ToggleButton>().Class(":indeterminate").Template().OfType<ContentPresenter>())
        {
            Setters =
            {
                new Setter(ContentPresenter.BackgroundProperty, new SolidColorBrush(Color.Parse("#C87A1E"))),
                new Setter(ContentPresenter.ForegroundProperty, Brushes.White)
            }
        });
        return toggle;
    }
}
