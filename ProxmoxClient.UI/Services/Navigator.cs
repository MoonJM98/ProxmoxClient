using Avalonia.Controls;
using Avalonia.LogicalTree;
using ProxmoxClient.Core.Models;
using ProxmoxClient.UI.Platform;
using ProxmoxClient.UI.ViewModels;
using ProxmoxClient.UI.Views.Console;
using ProxmoxClient.UI.Views.Create;
using ProxmoxClient.UI.Views.Shared;

namespace ProxmoxClient.UI.Services;

/// <summary>
///     화면 이동 — 뷰모델을 넘기면 맞는 화면을 보여 준다. 뷰모델은 화면 형식을 몰라도 된다.
///     페이지는 스택에 쌓고, 콘솔·터미널은 PC 에서 새 창으로 연다(<see cref="ConsoleWindows" />).
/// </summary>
public sealed class Navigator
{
    private NavigationPage? _navigation;

    internal void Attach(NavigationPage navigation)
    {
        _navigation = navigation;
        navigation.Pushed += (_, _) => UpdateSwipeBack();
        navigation.Popped += (_, _) => UpdateSwipeBack();
        navigation.PoppedToRoot += (_, _) => UpdateSwipeBack();
    }

    /// <summary>
    ///     밀어서 뒤로 가기 — 손가락 끌기를 직접 쓰는 화면(원격 콘솔·터미널, <see cref="IOwnsTouchDrag" />)에서는 끈다.
    ///     켜 두면 가로로 끄는 순간 페이지의 밀기 인식기가 터치를 가로채(포인터 캡처) 콘솔 커서가 한 번 툭 움직이고
    ///     멈췄다(실제 터치 입력 경로로 재현). 뒤로 가기는 위쪽 ← 단추와 기기의 뒤로 가기 키로 한다.
    /// </summary>
    private void UpdateSwipeBack()
    {
        if (_navigation is not { } navigation) return;

        var enabled = navigation.CurrentPage is not IOwnsTouchDrag;
        navigation.IsGestureEnabled = enabled;
        foreach (var recognizer in navigation.GestureRecognizers)
            if (recognizer is Avalonia.Input.GestureRecognizers.SwipeGestureRecognizer swipe)
                swipe.IsEnabled = enabled;
    }

    /// <summary>이 화면이 놓인 창의 스택 — 콘솔 창은 자기 것을 쓴다(설정을 열고 닫아도 메인 창은 그대로).</summary>
    public static Navigator For(Control control)
    {
        return (TopLevel.GetTopLevel(control) as ConsoleWindow)?.Navigator ?? AppServices.Navigator;
    }

    /// <summary>이 화면을 닫을 때 부른다 — 위에 다른 화면이 쌓인 것은 닫은 것이 아니다.</summary>
    public static void OnClosed(Control view, Action closed)
    {
        Page? page = null;
        view.AttachedToVisualTree += (_, _) =>
        {
            if (page is not null || (page = view.FindLogicalAncestorOfType<Page>()) is null) return;

            page.NavigatedFrom += (_, e) =>
            {
                if (e.NavigationType != NavigationType.Push) closed();
            };
        };
    }

    /// <summary>이 스택이 있는 창(모바일은 null).</summary>
    public Window? Window => _navigation is null ? null : TopLevel.GetTopLevel(_navigation) as Window;

    public Task PushAsync(ViewModelBase viewModel)
    {
        if (ConsoleWindows.TryShow(viewModel)) return Task.CompletedTask;

        ConsoleWindows.ShowMain(Window);
        return Navigation.PushAsync(AskingBeforeLeave(Views.PageFactory.Create(viewModel)));
    }

    /// <summary>
    ///     화면 하나를 새 페이지로 쌓는다(옮겨 온 탭·표·편집 화면). 데스크톱도 같은 화면 스택을 쓴다 —
    ///     대화상자·확인 창이 늘 같은 창 위에 뜬다.
    /// </summary>
    public Task PushViewAsync(string title, Avalonia.Controls.Control content)
    {
        return Navigation.PushAsync(Host(title, content));
    }

    internal Task PushPageAsync(Page page)
    {
        return Navigation.PushAsync(page);
    }

    /// <summary>맨 위 화면을 다른 화면으로 바꿔 끼운다 — 쌓이지 않으므로 뒤로 가면 그 아래 화면이다.</summary>
    public Task ReplaceViewAsync(string title, Control content)
    {
        return Navigation.ReplaceAsync(Host(title, content), null);
    }

    private Page Host(string title, Control content)
    {
        var page = new ContentPage { Header = title, Content = content };
        if (content is NavWindow && PlatformInfo.IsDesktop) NavigationPage.SetTopCommandBar(page, QuickFind.CreateButton(content));
        return AskingBeforeLeave(page);
    }

    /// <summary>고친 것이 있으면 뒤로 가기 전에 버릴지 묻는 화면으로 만든다.</summary>
    private Page AskingBeforeLeave(Page page)
    {
        if (UnsavedIn(page) is { } view)
            page.Navigating += async e =>
            {
                if (e.NavigationType == NavigationType.Pop && !IsClosing) e.Cancel = !await UnsavedChanges.MayLeaveAsync(view, $"{page.Header}");
            };
        return page;
    }

    /// <summary>고친 것이 있는지 아는 쪽 — 화면이거나 그 뷰모델.</summary>
    private static IUnsavedChanges? UnsavedIn(Page page)
    {
        var content = (page as ContentPage)?.Content as Control;
        return content as IUnsavedChanges ?? content?.DataContext as IUnsavedChanges;
    }

    private static bool HasUnsaved(Page page)
    {
        return UnsavedIn(page) is { HasUnsavedChanges: true } || page is ContentPage { Content: WizardView { HasDraft: true } };
    }

    /// <summary>로그인한 서버의 첫 화면. 로그인 전이면 null.</summary>
    internal IServerHome? Home => _navigation?.NavigationStack.Select(page => page.DataContext).OfType<IServerHome>().FirstOrDefault();

    /// <summary>저장하지 않은 글이 있는 화면들의 제목.</summary>
    internal IEnumerable<string> UnsavedTitles => (_navigation?.NavigationStack ?? []).Where(HasUnsaved).Select(page => $"{page.Header}");

    /// <summary>지금 화면에 저장하지 않은 글이 있다.</summary>
    internal bool IsUnsaved => CurrentPage is { } page && HasUnsaved(page);

    /// <summary>사용자가 뒤로 간 것처럼 — 떠나도 되는지 묻는다.</summary>
    internal Task GoBackAsync() => Navigation.PopAsync();

    /// <summary>앱이 화면을 닫는 중이다 — 사용자가 뒤로 간 것이 아니므로 떠나도 되는지 묻지 않는다.</summary>
    public bool IsClosing { get; private set; }

    public async Task PopAsync()
    {
        IsClosing = true;
        try
        {
            await Navigation.PopAsync();
        }
        finally
        {
            IsClosing = false;
        }
    }

    public Task PopToRootAsync()
    {
        return Navigation.PopToRootAsync();
    }

    /// <summary>지금 보이는 페이지(붙기 전이면 null) — 디버그 자동 검사(Android)가 화면 상태를 읽는다.</summary>
    public Page? CurrentPage => _navigation?.CurrentPage;

    private NavigationPage Navigation =>
        _navigation ?? throw new InvalidOperationException("Navigator is not attached.");
}

/// <summary>로그인한 서버의 첫 화면(PC 메인·휴대폰 목록) — 다른 화면에서도 이 서버의 기능을 연다.</summary>
internal interface IServerHome
{
    ServerSession Session { get; }

    /// <summary>권한이 있어 쓸 수 있는 기능인가.</summary>
    bool CanRun(ClusterFeature feature);

    Task RunAsync(ClusterFeature feature);

    /// <summary>다른 배치의 홈에 넘긴다 — 그 뒤 이 화면이 닫혀도 연결은 그대로다.</summary>
    HomeState HandOff();
}

/// <summary>
///     배치가 바뀔 때 새 홈이 이어받는 것 — 연결과, 보던 목록. 목록은 객체째 넘긴다(진행 중 표시와 방금 바뀐 전원 상태가 거기 있다).
///     고른 탭·게스트·묶기·정렬·즐겨찾기는 <see cref="GuestListStore" /> 에 있다.
/// </summary>
internal sealed record HomeState(ServerSession Session)
{
    /// <summary>아직 읽지 못했으면 null.</summary>
    public ClusterOverview? Overview { get; init; }

    public IReadOnlyList<PveTask> Tasks { get; init; } = [];

    public DateTime LoadedAtUtc { get; init; }

    /// <summary>마지막 새로 고침이 실패한 까닭 — 성공했으면 null.</summary>
    public string? Error { get; init; }

    public string Query { get; init; } = string.Empty;

    public GuestFilter Filter { get; init; }

    public TaskFilter TaskFilter { get; init; }
}

/// <summary>손가락 끌기를 스스로 다루는 페이지 — 이 페이지가 보이는 동안 밀어서 뒤로 가기를 끈다.</summary>
public interface IOwnsTouchDrag;
