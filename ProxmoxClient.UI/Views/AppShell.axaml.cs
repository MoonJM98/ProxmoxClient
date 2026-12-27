using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Platform;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Input.TextInput;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using ProxmoxClient.UI.Localization;
using ProxmoxClient.UI.Platform;
using ProxmoxClient.UI.Services;
using ProxmoxClient.UI.ViewModels;
using ProxmoxClient.UI.Views.Shared;

namespace ProxmoxClient.UI.Views;

public partial class AppShell : UserControl
{
    /// <summary>열린 메뉴와 펼친 목록 — 맨 뒤가 마지막에 연 것. 닫힌 것을 두면 지나간 화면이 버려지지 않는다.</summary>
    private static readonly List<Popup> Menus = [];

    private readonly NavigationPage _navigation = new();
    private TopLevel? _topLevel;
    private Page? _untitled; // 제목 줄을 잠깐 감춘 화면
    private List<Visual> _hidden = []; // 잠깐 감춘 줄

    static AppShell()
    {
        Popup.IsOpenProperty.Changed.AddClassHandler<Popup>((popup, _) =>
        {
            Menus.Remove(popup);
            if (popup is { IsOpen: true, IsLightDismissEnabled: true }) Menus.Add(popup);
        });
    }

    public AppShell()
    {
        InitializeComponent();
        // 안전 영역(상태 표시줄·탐색 막대)은 페이지(PageNavigationHost)와 아래 가림막이 각자 피한다 —
        // 최상위가 셸 전체에 또 여백을 주면 두 번 띄워진다
        TopLevel.SetAutoSafeAreaPadding(this, false);
        AddHandler(GotFocusEvent, OnFocusChanged, RoutingStrategies.Bubble);
        Overlay.NoticeSpaceChanged += space => Host.Margin = new Thickness(0, 0, 0, space);
        AppServices.Navigator.Attach(_navigation);
        _navigation.PropertyChanged += OnNavigationChanged;
        Host.Page = _navigation;
    }

    /// <summary>
    ///     셸은 앱에 하나 — Android 는 액티비티가 다시 만들어져도(화면 회전 외 설정 변경, 시스템이 액티비티만 정리 등)
    ///     같은 셸을 새 화면에 다시 붙인다. 그래야 연결된 터미널·콘솔 페이지 스택이 그대로 남는다.
    ///     이전 화면에 아직 붙어 있으면 떼어 낸다.
    /// </summary>
    public static AppShell Shared
    {
        get
        {
            var shell = _shared ??= new AppShell();
            switch (shell.Parent)
            {
                case ContentControl owner when ReferenceEquals(owner.Content, shell):
                    owner.Content = null;
                    break;
                case Decorator decorator when ReferenceEquals(decorator.Child, shell):
                    decorator.Child = null;
                    break;
            }

            return shell;
        }
    }

    private static AppShell? _shared;

    protected override async void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        // 다른 화면에서 옮겨 왔으면 페이지 스택을 다시 넣는다(떼어 낼 때 뺐다 — OnDetachedFromVisualTree)
        if (Host.Content is null) Host.SetCurrentValue(ContentProperty, _navigation);
        base.OnAttachedToVisualTree(e);
        _topLevel = TopLevel.GetTopLevel(this);
        if (_topLevel is not null) _topLevel.BackRequested += OnBackRequested;
        _topLevel?.AddHandler(KeyDownEvent, OnKeyDown);
        _topLevel?.AddHandler(KeyDownEvent, OnTextSizeKey);
        _topLevel?.AddHandler(KeyDownEvent, OnPreviewKeyDown, RoutingStrategies.Tunnel);
        if (_topLevel?.InputPane is { } pane) pane.StateChanged += OnInputPaneChanged;
        AppLifecycle.ForegroundChanged += OnForegroundChanged;
        if (_topLevel?.InsetsManager is { } insets)
        {
            insets.SafeAreaChanged += OnSafeAreaChanged;
            ApplySafeArea(insets.SafeAreaPadding);
        }

        ClipboardHelper.TopLevel = _topLevel;
        if (_topLevel is not null) FollowSize(_topLevel);

        if (_navigation.CurrentPage is null) await AppServices.Navigator.PushAsync(new ProfilesViewModel());
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        if (_topLevel is not null)
        {
            _topLevel.BackRequested -= OnBackRequested;
            UnfollowSize(_topLevel);
        }

        _topLevel?.RemoveHandler(KeyDownEvent, OnKeyDown);
        _topLevel?.RemoveHandler(KeyDownEvent, OnTextSizeKey);
        _topLevel?.RemoveHandler(KeyDownEvent, OnPreviewKeyDown);
        if (_topLevel?.InputPane is { } pane) pane.StateChanged -= OnInputPaneChanged;
        AppLifecycle.ForegroundChanged -= OnForegroundChanged;
        if (_topLevel?.InsetsManager is { } insets) insets.SafeAreaChanged -= OnSafeAreaChanged;
        if (ReferenceEquals(ClipboardHelper.TopLevel, _topLevel)) ClipboardHelper.TopLevel = null;
        _topLevel = null;
        ApplyKeyboardInset(0); // 새 화면에 붙을 때 이전 키보드 여백이 남지 않게
        base.OnDetachedFromVisualTree(e);
        // 페이지 스택을 잠깐 뺀다 — 그대로 두면 새 화면에 붙을 때 PageNavigationHost 의 내용 틀(DefaultPageDataTemplate)이
        // 페이지가 이미 같은 presenter 에 붙어 있다고 보고 내용을 비워, 빈 화면이 된다(Avalonia 12.1)
        Host.SetCurrentValue(ContentProperty, null);
    }

    private void OnSafeAreaChanged(object? sender, SafeAreaChangedArgs e)
    {
        ApplySafeArea(e.SafeAreaPadding);
        // Android 는 움직임 없이 사라지거나 높이만 바뀐 키보드(다른 키보드 앱으로 바꿀 때)를 이것으로만 알린다
        Avalonia.Threading.Dispatcher.UIThread.Post(() =>
        {
            if (_topLevel?.InputPane is { } pane) FollowKeyboard(pane.State, pane.OccludedRect);
        });
    }

    /// <summary>안전 영역(상태 표시줄·탐색 막대·노치) — 겹침 층과 키보드 여백이 함께 쓴다.</summary>
    public void ApplySafeArea(Thickness safe)
    {
        _safeArea = safe;
        Overlay.ApplySafeArea(safe);
        if (KeyboardInset > 0) ApplyKeyboardInset(KeyboardInset);
    }

    private Thickness _safeArea;

    /// <summary>
    ///     화면 키보드가 올라오거나 내려갔다. 앱은 화면 끝까지 그리므로(edge-to-edge) Android 가 창을 줄여 주지 않는다 —
    ///     키보드가 가린 높이만큼 아래를 비워 화면을 줄이고, 입력 중인 칸을 보이는 곳으로 끌어온다.
    /// </summary>
    private void OnInputPaneChanged(object? sender, InputPaneStateEventArgs e)
    {
        FollowKeyboard(e.NewState, e.EndRect);
    }

    private void FollowKeyboard(InputPaneState state, Rect covered)
    {
        if (IsHidden(covered)) return; // 지금 배치하면 돌아온 뒤에도 그 크기로 남는다 — 돌아올 때 다시 본다

        var inset = state == InputPaneState.Open ? Math.Max(0, Bounds.Height - covered.Top) : 0;
        if (Math.Abs(inset - KeyboardInset) > 0.5) ApplyKeyboardInset(inset);
    }

    /// <summary>다른 앱으로 가 있는 동안 Android 는 화면을 1×1 픽셀로 줄이고 가린 자리도 그 크기로 알린다.</summary>
    private static bool IsHidden(Rect covered)
    {
        return covered.Width is > 0 and <= 1;
    }

    private void OnForegroundChanged(bool foreground)
    {
        if (foreground) RefollowKeyboard();
    }

    /// <summary>키보드를 띄운 채 나갔다 돌아왔다 — 화면이 제 크기를 찾으면 가린 자리를 다시 본다.</summary>
    private void RefollowKeyboard()
    {
        if (_topLevel?.InputPane is not { } pane) return;

        if (IsHidden(pane.OccludedRect)) _topLevel.RequestAnimationFrame(_ => RefollowKeyboard());
        else FollowKeyboard(pane.State, pane.OccludedRect);
    }

    /// <summary>
    ///     키보드가 가린 높이(화면 아래 끝부터, 0 이면 키보드 없음) — 그만큼 아래를 비우고 포커스 칸을 보이게 한다.
    ///     페이지와 가림막은 이미 탐색 막대(안전 영역 아래)만큼 띄우므로 그 몫은 빼고 비운다(두 번 띄우지 않게).
    /// </summary>
    public void ApplyKeyboardInset(double inset)
    {
        KeyboardInset = inset;
        Padding = new Thickness(0, 0, 0, inset > 0 ? Math.Max(0, inset - _safeArea.Bottom) : 0);
        Overlay.OnKeyboardChanged(inset > 0);
        HideBars(inset > 0 && Bounds.Height - inset < (PlatformInfo.IsDesktop ? 380 : 240)); // 태블릿은 위아래 줄이 더 높다
        if (inset > 0) RevealFocused();
    }

    /// <summary>눕힌 휴대폰·작은 태블릿에 키보드가 뜨면 한두 줄만 남는다 — 적는 동안 제목 줄과 하단 탭(Phone.axaml), 태블릿의 도구 모음과 상태 줄(.chrome)을 감춘다.</summary>
    private void HideBars(bool hide)
    {
        Classes.Set("typing", hide);
        if (_untitled is not null) NavigationPage.SetHasNavigationBar(_untitled, true);
        _untitled = hide && _navigation.CurrentPage is { } page && NavigationPage.GetHasNavigationBar(page) ? page : null;
        if (_untitled is not null) NavigationPage.SetHasNavigationBar(_untitled, false);
        // 제목 줄이 피하던 상태 막대를 대신 피한다 — NavigationPage 는 이미 연 화면의 안전 영역을 다시 재지 않는다
        _navigation.Margin = _untitled is null ? default : new Thickness(0, _safeArea.Top, 0, 0);

        // 스타일 선택자로 하면 모든 컨트롤이 셸의 클래스를 지켜보아 지나간 화면이 버려지지 않는다
        foreach (var bar in _hidden) bar.IsVisible = true;
        _hidden = hide ? this.GetVisualDescendants().Where(x => x.Classes.Contains("chrome")).ToList() : [];
        foreach (var bar in _hidden) bar.IsVisible = false;
    }

    public double KeyboardInset { get; private set; }

    /// <summary>키보드를 연 채 기기를 돌렸다 — 남은 높이로 다시 정한다.</summary>
    protected override void OnSizeChanged(SizeChangedEventArgs e)
    {
        base.OnSizeChanged(e);
        if (KeyboardInset > 0) ApplyKeyboardInset(KeyboardInset);
    }

    /// <summary>키보드가 떠 있는 동안 다른 칸으로 옮겨도 그 칸을 보이게.</summary>
    private void OnFocusChanged(object? sender, FocusChangedEventArgs e)
    {
        if (KeyboardInset > 0) RevealFocused();
    }

    /// <summary>줄어든 화면이 다시 배치된 뒤 포커스 칸을 스크롤 영역 안으로(여백을 조금 둔다). 몇 줄만 남으면 찾기 칸은 맨 위로 — 바로 아래에 결과가 보이게.</summary>
    private void RevealFocused()
    {
        Avalonia.Threading.Dispatcher.UIThread.Post(() =>
        {
            if (TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() is not Control focused) return;

            var finding = Classes.Contains("typing") && TextInputOptions.GetContentType(focused) == TextInputContentType.Search;
            focused.BringIntoView(new Rect(-8, -8, focused.Bounds.Width + 16, finding ? Bounds.Height : focused.Bounds.Height + 24));
        }, Avalonia.Threading.DispatcherPriority.Loaded);
    }

    /// <summary>바로 찾기 — 콘솔·터미널에서는 그 키를 서버가 받아야 하므로 열지 않는다(PC 의 콘솔 창은 이 셸 밖에 있다).</summary>
    private void OnKeyDown(object? sender, KeyEventArgs e)
    {
        if (!AppKeys.IsQuickFind(e) || _navigation.CurrentPage is IOwnsTouchDrag) return;

        e.Handled = true;
        _ = QuickFind.ShowAsync();
    }

    /// <summary>길게 눌러 연 메뉴는 손을 떼면 초점을 잃어 Esc 를 받지 못한다 — 뒤의 화면이 받기 전에 메뉴를 닫는다.</summary>
    private void OnPreviewKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape && Menus.LastOrDefault()?.Child?.IsKeyboardFocusWithin == false && CloseMenu()) e.Handled = true;
    }

    /// <summary>뒤로 가기 — 메뉴나 대화상자가 열려 있으면 닫기만 한다. 진행 중이면 취소할 수 있을 때 취소(화면은 그대로).</summary>
    private void OnBackRequested(object? sender, RoutedEventArgs e)
    {
        if (CloseMenu() || Overlay.GoBack() || _navigation.CurrentPage is ContentPage { Content: NavWindow window } && window.CloseMenu()) e.Handled = true;
    }

    private static bool CloseMenu()
    {
        if (Menus.LastOrDefault() is not { } menu) return false;

        menu.Close();
        return true;
    }
}
