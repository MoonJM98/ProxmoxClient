using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.LogicalTree;
using Avalonia.Media;
using Avalonia.Threading;
using ProxmoxClient.Core.Api;
using ProxmoxClient.Core.Models;
using ProxmoxClient.UI.Localization;
using ProxmoxClient.UI.Services;
using ProxmoxClient.UI.Views.Datacenter;
using ProxmoxClient.UI.Views.Guest;
using ProxmoxClient.UI.Views.Guest.Hardware;
using ProxmoxClient.UI.Views.Shared;

namespace ProxmoxClient.UI.Views.Create;

/// <summary>마법사 한 단계 — 제목, 화면 그리기, 다음으로 넘어가기 전 검사, 처음 열 때 할 일, 확인 단계에 보일 요약.</summary>
internal sealed class WizardStep
{
    public required string TitleKey { get; init; }
    public required Action<WizardPage> Build { get; init; }

    /// <summary>검사하기 전에 서버에 물어볼 것(번호가 비어 있는지).</summary>
    public Func<Task>? Prepare { get; init; }

    /// <summary>문제가 있으면 보여 줄 문구(null 이면 통과).</summary>
    public Func<string?>? Validate { get; init; }

    /// <summary>이 단계에서 고른 내용 — 확인 단계가 보인다.</summary>
    public Func<string>? Summary { get; init; }

    /// <summary>단계를 열 때마다 — 웹 UI 처럼 처음 열 때의 OS 로 기본값을 정하는 단계가 쓴다.</summary>
    public Action? OnShown { get; init; }
}

/// <summary>
///     웹 UI 와 같은 단계별 만들기 화면(앱 화면 스택의 한 페이지). 위쪽에 단계 표시, 가운데 입력(스크롤),
///     아래 이전·다음·만들기. 폭 412px 에서도 한 열로 쌓여 잘리지 않는다.
///     마지막 단계에서 <c>finish</c> 를 실행하고, 성공하면 만든 게스트의 화면을 연다(실패하면 까닭을 보이고 입력은 남는다).
///     만드는 동안 로그를 보거나 나갈 수 있다 — 작업은 서버에서 계속된다.
///     만들기 요청은 평소 통신 경로(WriteConfirmation)를 거치므로 서버로 보내기 전에 사용자 확인을 받는다.
/// </summary>
internal sealed class WizardView : UserControl
{
    private readonly string _title;
    private readonly ServerSession _session;
    private readonly IReadOnlyList<WizardStep> _steps;
    private readonly Func<Task<PveResource>> _finish;
    private readonly TextBlock _stepCount = new() { Classes = { "subtle" }, FontSize = 13 };
    private readonly TextBlock _stepTitle = new() { Classes = { "headline" }, TextWrapping = TextWrapping.Wrap };
    private readonly StackPanel _chips = new() { Orientation = Orientation.Horizontal }; // 단계는 한 줄(넘치면 옆으로 민다)
    private readonly ScrollViewer _scroll;
    private readonly StackPanel _page = new() { Margin = new Thickness(16, 0, 16, 16) };
    private readonly ProgressBar _progress = new() { IsIndeterminate = true, Height = 3, MinWidth = 0, Margin = new Thickness(16, 0, 16, 6) };
    private readonly GuestTaskRow _task;
    private readonly TextBlock _status = new() { Classes = { "subtle" }, TextWrapping = TextWrapping.Wrap, IsVisible = false };
    private readonly AdvancedToggle _advanced = new();
    private readonly Button _back = new() { Content = Loc.T("Wizard_Back") };
    private readonly Button _next = new() { Content = Loc.T("Wizard_Next"), Classes = { "accent" } };
    private readonly Button _create = new() { Content = Loc.T("Wizard_Finish"), Classes = { "accent" } };
    private readonly Button _cancel = new() { Content = Loc.T("AppSettingsWindow_13") };
    private Page? _host;
    private bool _changed;
    private bool _showsProblem;
    private bool _busy;
    private bool _creating;
    private PveTask? _started; // 이 화면에서 마지막으로 시작한 작업(파일 받기·만들기)
    private PveResource? _created;
    private int _current = -1;
    private int _reached;

    public WizardView(ServerSession session, string title, IReadOnlyList<WizardStep> steps, Func<Task> load, Func<Task<PveResource>> finish)
    {
        _session = session;
        _title = title;
        _steps = steps;
        _finish = finish;
        _task = new GuestTaskRow(session.Api);

        _scroll = new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            // 넓은 화면에서도 칸이 늘어지지 않게 — 왼쪽 끝은 단계 표시와 맞춘다
            Content = new Grid { ColumnDefinitions = { new ColumnDefinition(GridLength.Star) { MaxWidth = 720 } }, Children = { _page } }
        };

        var header = new StackPanel { Spacing = 6, Margin = new Thickness(16, 12, 16, 8) };
        header.Children.Add(_stepCount);
        header.Children.Add(_stepTitle);
        header.Children.Add(new ScrollViewer
        {
            Content = _chips, HorizontalScrollBarVisibility = ScrollBarVisibility.Hidden,
            VerticalScrollBarVisibility = ScrollBarVisibility.Disabled
        });

        var buttons = new WrapPanel();
        _advanced.Margin = new Thickness(0, 0, 14, 8);
        foreach (var button in new[] { _back, _next, _create, _cancel })
            button.Margin = new Thickness(0, 0, 8, 8);
        buttons.Children.Add(_advanced);
        buttons.Children.Add(_back);
        buttons.Children.Add(_next);
        buttons.Children.Add(_create);
        buttons.Children.Add(_cancel);
        var footer = new StackPanel { Spacing = 8, Margin = new Thickness(16, 8, 16, 12) };
        footer.Children.Add(_task);
        footer.Children.Add(_status);
        footer.Children.Add(buttons);

        var grid = new Grid { RowDefinitions = new RowDefinitions("Auto,Auto,*,Auto"), Children = { header, _progress, _scroll, footer } };
        Grid.SetRow(_progress, 1);
        Grid.SetRow(_scroll, 2);
        Grid.SetRow(footer, 3);
        Content = grid;

        _back.Click += (_, _) =>
        {
            if (!_busy && _current > 0) ShowStep(_current - 1);
        };
        _next.Click += async (_, _) => await GoAsync(_current + 1);
        _create.Click += async (_, _) => await (_created is null ? FinishAsync() : OpenCreatedAsync());
        _cancel.Click += (_, _) =>
        {
            if (!_busy || _creating) _ = AppServices.Navigator.PopAsync();
        };
        _advanced.IsCheckedChanged += (_, _) =>
        {
            if (_current >= 0) Rebuild();
        };

        AttachedToVisualTree += (_, _) =>
        {
            session.Tasks.Changed += ShowTask;
            if (_started is not null) ShowTask(_started); // 로그를 보는 사이 끝났을 수 있다
            if (_host is not null) return;

            _host = this.FindLogicalAncestorOfType<Page>()!;
            _host.Navigating += AskBeforeLeavingAsync;
        };
        DetachedFromVisualTree += (_, _) => session.Tasks.Changed -= ShowTask;

        _ = LoadAsync(load);
    }

    /// <summary>값을 고쳤다 — 이제부터 나갈 때 버릴지 묻는다. 상태 줄에 남은 문제는 지운다(칸 아래의 문제는 칸이 고친다).</summary>
    public void OnEdited()
    {
        _changed = true;
        if (_showsProblem) SetStatus(string.Empty);
    }

    /// <summary>단계마다 고른 내용(제목, 요약).</summary>
    public IEnumerable<(string Label, string Value)> Summaries =>
        _steps.Where(step => step.Summary is not null).Select(step => (Loc.T(step.TitleKey), step.Summary!()));

    /// <summary>취소 단추·←·기기의 뒤로 가기·밀기가 모두 여기를 거친다. 위에 다른 화면이 뜨거나 서버와 끊길 때는 묻지 않는다.</summary>
    private async Task AskBeforeLeavingAsync(NavigatingFromEventArgs e)
    {
        if (e.NavigationType == NavigationType.Pop && _changed)
            e.Cancel = !await AppServices.Dialogs.ConfirmAsync(_title, Loc.T("Guest2_DiscardText"), Loc.T("Guest2_Discard"), destructive: true);
    }

    /// <summary>고를 목록을 읽는다(처음 열 때·노드를 바꿀 때) — 그동안 입력을 막는다.</summary>
    public async Task LoadAsync(Func<Task> load)
    {
        SetBusy(true);
        SetStatus(Loc.T("Hw_Loading"));
        string? problem = null;
        try
        {
            await load();
        }
        catch (Exception ex)
        {
            Trace.TraceWarning($"[만들기] 목록 조회 실패: {ex.Message}");
            problem = Loc.T("Wz_LoadFailed", ErrorText.Describe(ex));
        }

        SetBusy(false);
        if (_current < 0) ShowStep(0);
        else Rebuild();
        SetStatus(problem ?? string.Empty, isProblem: problem is not null);
    }

    /// <summary>지금 보이는 단계의 제목 키(아직 첫 단계 전이면 null).</summary>
    public string? CurrentStepKey => _current >= 0 ? _steps[_current].TitleKey : null;

    /// <summary>지금 단계를 다시 그린다(다른 칸에 영향을 주는 값이 바뀌었을 때).</summary>
    public void Rebuild()
    {
        if (_current < 0) return;
        var offset = _scroll.Offset;
        Render();
        UpdateChrome();
        _scroll.Offset = offset;
    }

    public void SetStatus(string text, bool isProblem = false)
    {
        _status.Text = text;
        _status.IsVisible = text.Length > 0;
        _showsProblem = isProblem;
        if (isProblem) _status.Foreground = HardwareInput.Brush("BrushErr");
        else _status.ClearValue(TextBlock.ForegroundProperty);
    }

    /// <summary>지금 흐름에서 시작하는 작업을 따라간다 — 다른 화면이 시작한 것은 보이지 않는다.</summary>
    internal void FollowTasks()
    {
        TaskTracker.Following = task =>
        {
            _started = task;
            ShowTask(task);
        };
    }

    /// <summary>이 화면에서 시작한 작업을 단추 위에 보인다. 잘 끝난 것은 작업 알림이 알리므로 줄을 거둔다.</summary>
    private void ShowTask(PveTask task)
    {
        if (task != _started) return;

        _task.Show(task);
        _task.IsVisible = _creating || !task.IsOk;
        if (_creating) SetStatus(string.Empty);
        UpdateChrome();
    }

    /// <summary>목록을 읽거나 만드는 동안 — 입력·단계 이동을 막는다(끝나기 전 값이 섞이지 않게).</summary>
    private void SetBusy(bool busy)
    {
        _busy = busy;
        UpdateChrome();
    }

    private void ShowStep(int index)
    {
        _current = index;
        _reached = Math.Max(_reached, index);
        _steps[index].OnShown?.Invoke();
        SetStatus(string.Empty);
        Render();
        UpdateChrome();
    }

    private WizardPage Render(bool showProblems = false)
    {
        _page.Children.Clear();
        var page = new WizardPage(_page, _advanced.IsChecked == true, showProblems, this);
        _steps[_current].Build(page);
        return page;
    }

    /// <summary>칸마다 문제를 보이고 첫 칸으로 옮긴다(고급에 숨어 있으면 고급을 켠다). 아래 상태 줄에도 남긴다(누른 단추 옆이라 먼저 보인다).</summary>
    private void ShowProblem(string problem)
    {
        if (Render(showProblems: true).HidesProblem)
        {
            _advanced.IsChecked = true;
            Render(showProblems: true);
        }

        SetStatus(problem, isProblem: true);
        if (_page.Children.FirstOrDefault(child => child is HardwareInput.Row { Problem: not null } or FormInput { Problem: not null }) is { } first)
            Dispatcher.UIThread.Post(() => first.BringIntoView(), DispatcherPriority.Loaded);
    }

    /// <summary>단계 표시·단추 상태를 맞춘다 — 지나온 단계만 눌러 돌아갈 수 있다.</summary>
    private void UpdateChrome()
    {
        var idle = !_busy;
        var sent = _creating && _started is not null; // 서버가 만들기 시작했다 — 나가도 계속된다
        _progress.Opacity = idle || sent ? 0 : 1;
        _chips.Children.Clear();
        if (_current < 0)
        {
            _stepCount.Text = string.Empty;
            _stepTitle.Text = string.Empty;
            _page.IsEnabled = _back.IsEnabled = _next.IsEnabled = _create.IsEnabled = _cancel.IsEnabled = false;
            _advanced.IsEnabled = false;
            return;
        }

        var last = _current == _steps.Count - 1;
        _stepCount.Text = Loc.T("Create_StepCount", _current + 1, _steps.Count);
        _stepTitle.Text = Loc.T(_steps[_current].TitleKey);
        for (var i = 0; i < _steps.Count; i++)
        {
            var index = i;
            var current = i == _current;
            var chip = new Button
            {
                Content = $"{i + 1}. {Loc.T(_steps[i].TitleKey)}", Padding = new Thickness(10, 4), FontSize = 13,
                Margin = new Thickness(0, 0, 6, 6), IsEnabled = idle && i <= _reached
            };
            if (current)
            {
                chip.Classes.Add("accent");
                Dispatcher.UIThread.Post(() => chip.BringIntoView(), DispatcherPriority.Loaded); // 좁은 화면은 단계 줄이 넘친다
            }

            chip.Click += async (_, _) => await GoAsync(index);
            _chips.Children.Add(chip);
        }

        _page.IsEnabled = idle;
        _back.IsEnabled = idle && _current > 0;
        _next.IsVisible = !last;
        _next.IsEnabled = idle;
        var created = _created is not null; // 로그를 보는 사이 끝났다
        _create.IsVisible = last;
        _create.IsEnabled = idle || created;
        _create.Content = Loc.T(created ? "Phone_OpenGuest" : "Wizard_Finish");
        _cancel.IsEnabled = idle || sent;
        _cancel.Content = Loc.T(created ? "Common_Close" : sent ? "Bk_KeepInBackground" : "AppSettingsWindow_13");
        _advanced.IsEnabled = idle;
    }

    /// <summary>단계를 옮긴다 — 앞으로 갈 때는 검사를 거친다(지나온 단계 다음까지만 갈 수 있다).</summary>
    private async Task GoAsync(int target)
    {
        if (_busy || target == _current) return;
        if (target < _current || await PrepareAsync() && CheckBefore(target)) ShowStep(target);
    }

    private async Task<bool> PrepareAsync()
    {
        if (_steps[_current].Prepare is not { } prepare) return true;

        _busy = true; // 묻는 동안 두 번 누르지 않게(잠깐이라 화면은 잠그지 않는다)
        try
        {
            await prepare();
            return true;
        }
        catch (Exception ex)
        {
            SetStatus(ErrorText.Describe(ex), isProblem: true);
            return false;
        }
        finally
        {
            _busy = false;
        }
    }

    /// <summary>앞 단계를 모두 검사한다(되돌아가 고친 값도 있다) — 문제가 있으면 그 단계로 옮겨 보인다.</summary>
    private bool CheckBefore(int end)
    {
        for (var i = 0; i < end; i++)
        {
            if (_steps[i].Validate?.Invoke() is not { } problem) continue;

            if (i != _current) ShowStep(i);
            ShowProblem(problem);
            return false;
        }

        return true;
    }

    private async Task FinishAsync()
    {
        if (_busy || !CheckBefore(_steps.Count)) return;

        _changed = false; // 보낸 뒤에는 나가도 잃을 것이 없다
        _creating = true;
        _started = null;
        _task.IsVisible = false; // 전에 실패한 작업
        SetBusy(true);
        SetStatus(Loc.T("Wizard_Creating"));
        try
        {
            // 이름만 알린다 — 확인 창은 POST 직전에 WriteConfirmation 이 띄운다(여기서 미리 확인으로 넘기지 않는다)
            using var flow = WriteConfirmation.Begin(_title);
            FollowTasks();
            _created = await _finish();
        }
        catch (Exception ex)
        {
            Trace.TraceWarning($"[만들기] 실패: {ex.Message}");
            _changed = true;
            _creating = false;
            SetBusy(false);
            if (_started is not null || ex is WriteCancelledException) SetStatus(string.Empty); // 시작한 작업의 실패는 작업 줄에 나와 있다
            else SetStatus(Loc.T("Wizard_Failed", ErrorText.Describe(ex)), isProblem: true);
            return;
        }

        await OpenCreatedAsync();
    }

    /// <summary>만든 게스트의 화면으로 — 나갔거나 로그를 보는 중이면 두고, 돌아오면 [게스트 열기]가 있다.</summary>
    private async Task OpenCreatedAsync()
    {
        UpdateChrome();
        if (AppServices.Navigator.CurrentPage != _host) return;

        await AppServices.Navigator.PopAsync();
        if (AppServices.Navigator.CurrentPage != _host) ResourceOpener.Open(_session, _created!, "summary"); // 이어서 켜고 콘솔에서 설치한다
    }
}
