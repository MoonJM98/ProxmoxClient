using System.Collections.ObjectModel;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ProxmoxClient.UI.Localization;

namespace ProxmoxClient.UI.Services;

/// <summary>
///     화면 위에 겹쳐 띄우는 대화상자·알림(토스트)·진행 표시. 모바일에는 별도 창이 없으므로
///     최상위 셸(<see cref="Views.AppShell" />)의 덮개 층에 그린다. 한 번에 대화상자 하나만 보인다.
/// </summary>
public sealed partial class DialogService : ObservableObject
{
    private const int MaxNotices = 3;
    private static readonly TimeSpan ToastDuration = TimeSpan.FromSeconds(3);
    private readonly Queue<DialogRequest> _pending = new();
    private DispatcherTimer? _toastTimer;
    /// <summary>떠 있는 진행 표시들(겹쳐 불릴 수 있다) — 맨 뒤가 화면에 보이는 것.</summary>
    private readonly List<BusyScope> _busyScopes = [];

    [ObservableProperty] public partial DialogRequest? Current { get; private set; }

    [ObservableProperty] public partial string? ToastText { get; private set; }

    /// <summary>직접 만든 내용의 대화상자(입력 폼 등). 한 번에 하나.</summary>
    [ObservableProperty] public partial Avalonia.Controls.Control? Sheet { get; private set; }

    public bool IsSheetOpen => Sheet is not null;

    /// <summary>열린 시트들 — 맨 뒤가 보이는 것. 보내는 중인 입력 창 위에만 겹친다.</summary>
    private readonly List<(Avalonia.Controls.Control Content, TaskCompletionSource Closed)> _sheets = [];

    /// <summary>모두 닫은 횟수 — 기다리는 사이 바뀌면 띄우지 않는다.</summary>
    private int _closedAll;

    /// <summary>먼저 열린 대화상자가 닫히기를 기다리게 됐다.</summary>
    public event Action? Waiting;

    partial void OnSheetChanged(Avalonia.Controls.Control? value)
    {
        OnPropertyChanged(nameof(IsSheetOpen));
    }

    /// <summary>
    ///     내용을 화면 위에 띄우고 <see cref="CloseSheet" /> 가 불릴 때까지 기다린다(결과는 내용이 스스로 보관).
    ///     이미 열린 것이 있으면 그것이 닫힌 뒤에 띄운다. 보내는 중인 입력 창은 그 요청이 끝나야 닫히므로,
    ///     그사이 필요한 것(2단계 인증 등)은 그 위에 띄운다.
    /// </summary>
    public async Task ShowSheetAsync(Avalonia.Controls.Control content)
    {
        var closedAll = _closedAll;
        while (_sheets.Count > 0 && _sheets[^1].Content is not IBusySheet { IsBusy: true })
        {
            Waiting?.Invoke();
            await _sheets[^1].Closed.Task;
            if (closedAll != _closedAll) return;
        }

        var closed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _sheets.Add((content, closed));
        Sheet = content;
        await closed.Task;
    }

    /// <summary>시트를 닫는다 — 무엇인지 주지 않으면 맨 위의 것.</summary>
    public void CloseSheet(Avalonia.Controls.Control? content = null)
    {
        var index = content is null ? _sheets.Count - 1 : _sheets.FindIndex(s => s.Content == content);
        if (index < 0) return;

        var closed = _sheets[index].Closed;
        _sheets.RemoveAt(index);
        Sheet = _sheets.Count > 0 ? _sheets[^1].Content : null;
        closed.TrySetResult();
    }

    /// <summary>열린 시트를 모두 닫는다 — 차례를 기다리던 것도 띄우지 않는다.</summary>
    public void CloseSheets()
    {
        _closedAll++;
        while (IsSheetOpen) CloseSheet();
    }

    [ObservableProperty] public partial string? BusyText { get; private set; }

    public bool IsDialogOpen => Current is not null;

    public bool IsToastVisible => ToastText is not null;

    public bool IsBusyVisible => BusyText is not null;

    /// <summary>진행 표시에 취소 단추가 있다(오래 걸리는 연결 등).</summary>
    public bool CanCancelBusy => TopBusy?.Cancel is not null;

    public string BusyCancelText => L.T("Common_Cancel");

    private BusyScope? TopBusy => _busyScopes.Count > 0 ? _busyScopes[^1] : null;

    partial void OnCurrentChanged(DialogRequest? value)
    {
        OnPropertyChanged(nameof(IsDialogOpen));
    }

    partial void OnToastTextChanged(string? value)
    {
        OnPropertyChanged(nameof(IsToastVisible));
    }

    partial void OnBusyTextChanged(string? value)
    {
        OnPropertyChanged(nameof(IsBusyVisible));
    }

    public Task AlertAsync(string title, string message)
    {
        return ShowAsync(new DialogRequest(title, message) { HasCancel = false });
    }

    /// <param name="details">[자세히]를 눌러야 보이는 글(요청 주소 등).</param>
    /// <param name="more">창을 띄운 뒤에야 아는 말(없으면 null) — 알게 되면 글 끝에 붙인다.</param>
    public async Task<bool> ConfirmAsync(string title, string message, string? confirmText = null,
        bool destructive = false, string? details = null, Task<string?>? more = null)
    {
        var request = new DialogRequest(title, message)
        {
            ConfirmText = confirmText ?? L.T("Common_Ok"),
            IsDestructive = destructive,
            Details = details
        };
        if (more is not null) _ = AppendAsync(request, more);
        return await ShowAsync(request);
    }

    private static async Task AppendAsync(DialogRequest request, Task<string?> more)
    {
        if (await more is { } text) request.Message += "\n\n" + text;
    }

    /// <summary>한 줄 입력 — 취소하면 null. <paramref name="checkLabel" /> 을 주면 확인란 하나를 함께 보여 준다.</summary>
    public async Task<PromptResult?> PromptAsync(string title, string message, string? initial = null,
        bool isPassword = false, string? watermark = null, string? checkLabel = null, bool isChecked = false)
    {
        var request = new DialogRequest(title, message)
        {
            HasInput = true,
            InputText = initial ?? string.Empty,
            IsPassword = isPassword,
            InputWatermark = watermark,
            CheckLabel = checkLabel,
            IsChecked = isChecked
        };
        return await ShowAsync(request) ? new PromptResult(request.InputText, request.IsChecked) : null;
    }

    public void Toast(string message)
    {
        Dispatcher.UIThread.Post(() =>
        {
            ToastText = message;
            _toastTimer ??= CreateToastTimer();
            _toastTimer.Stop();
            _toastTimer.Start();
        });
    }

    /// <summary>닫을 때까지 남는 알림(새 것이 아래) — 놓치면 안 되는 결과.</summary>
    public ObservableCollection<Notice> Notices { get; } = [];

    /// <summary>알림을 남긴다. 너무 많으면 오래된 것부터 뺀다. UI 스레드에서 부른다.</summary>
    public void Notify(Notice notice)
    {
        notice.Closed += () => Notices.Remove(notice);
        while (Notices.Count >= MaxNotices) Notices.RemoveAt(0);
        Notices.Add(notice);
    }

    /// <summary>
    ///     화면 전체를 막는 진행 표시 — 돌려준 값을 Dispose 하면 사라진다(겹쳐 불러도 된다).
    ///     <paramref name="cancel" /> 을 주면 취소 단추를 보이고, 누르거나 뒤로 가기를 하면 부른다(한 번만).
    /// </summary>
    public IDisposable ShowBusy(string text, Action? cancel = null)
    {
        var scope = new BusyScope(this, text, cancel);
        _busyScopes.Add(scope);
        UpdateBusy();
        return scope;
    }

    private void UpdateBusy()
    {
        BusyText = TopBusy?.Text;
        OnPropertyChanged(nameof(CanCancelBusy));
    }

    /// <summary>진행 중인 작업을 취소한다(취소할 수 있을 때만 true).</summary>
    [RelayCommand]
    private void CancelBusy()
    {
        TryCancelBusy();
    }

    public bool TryCancelBusy()
    {
        if (TopBusy is not { Cancel: { } cancel } top) return false;

        top.Cancel = null; // 두 번 누르지 않게 — 작업이 정리되며 진행 표시가 닫힌다
        OnPropertyChanged(nameof(CanCancelBusy));
        cancel();
        return true;
    }

    /// <summary>
    ///     뒤로 가기 — 열린 대화상자가 있으면 취소하고 true. 대화상자가 없고 진행 표시가 떠 있으면 취소할 수 있을 때
    ///     취소하고, 어느 쪽이든 진행 중에는 true(뒤 화면으로 넘어가지 않게).
    /// </summary>
    public bool HandleBack()
    {
        if (TryCancelCurrent()) return true;
        if (!IsBusyVisible) return false;

        TryCancelBusy();
        return true;
    }

    /// <summary>열린 대화상자가 있으면 취소하고 true.</summary>
    public bool TryCancelCurrent()
    {
        if (Current is null && Sheet is IDismissible sheet)
        {
            sheet.Dismiss();
            return true;
        }

        if (Current is not { } current) return false;

        current.CancelCommand.Execute(null);
        return true;
    }

    public Task<bool> ShowAsync(DialogRequest request)
    {
        request.Closed += OnClosed;
        if (Current is null)
        {
            Current = request;
        }
        else
        {
            _pending.Enqueue(request);
            Waiting?.Invoke();
        }

        return request.Result;
    }

    private void OnClosed(DialogRequest request)
    {
        request.Closed -= OnClosed;
        if (!ReferenceEquals(Current, request)) return;

        Current = _pending.TryDequeue(out var next) ? next : null;
    }

    private DispatcherTimer CreateToastTimer()
    {
        var timer = new DispatcherTimer { Interval = ToastDuration };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            ToastText = null;
        };
        return timer;
    }

    /// <summary>진행 표시 한 겹.</summary>
    private sealed class BusyScope(DialogService owner, string text, Action? cancel) : IDisposable
    {
        public string Text { get; } = text;

        public Action? Cancel { get; set; } = cancel;

        public void Dispose()
        {
            if (!owner._busyScopes.Remove(this)) return;

            owner.UpdateBusy();
        }
    }
}

public sealed record PromptResult(string Text, bool IsChecked);

/// <summary>닫을 때까지 남는 알림 하나 — 제목·까닭과 단추 하나(예: 로그 보기).</summary>
public sealed partial class Notice(string title, string message)
{
    public string Title { get; } = title;

    public string Message { get; } = message;

    public bool HasMessage => Message.Length > 0;

    /// <summary>실패가 아니라 주의할 일 — 색만 다르다.</summary>
    public bool IsWarning { get; init; }

    public string? ActionText { get; init; }

    public Func<Task>? Action { get; init; }

    public bool HasAction => Action is not null;

    public event Action? Closed;

    [RelayCommand]
    public void Close()
    {
        Closed?.Invoke();
    }

    [RelayCommand]
    private async Task RunAction()
    {
        Close();
        if (Action is { } action) await action();
    }
}

/// <summary>뒤로 가기로 닫을 수 있는 시트(취소와 같다).</summary>
public interface IDismissible
{
    void Dismiss();
}

/// <summary>서버에 보내는 동안 닫히지 않는 시트(입력 창).</summary>
public interface IBusySheet
{
    bool IsBusy { get; }
}

/// <summary>표처럼 넓은 자리가 필요한 시트.</summary>
public interface IWideSheet;

/// <summary>화면 위쪽에 뜨는 시트(찾기) — 결과가 늘고 줄어도 입력 칸은 제자리다. 바깥을 누르거나 뒤로 가기로 닫힌다.</summary>
public interface ITopSheet : IDismissible;

/// <summary>화면 아래에서 올라오는 시트(휴대폰) — 바깥을 누르거나 뒤로 가기로 닫힌다.</summary>
public interface IBottomSheet : IDismissible;

/// <summary>대화상자 하나 — 확인/취소를 누르면 <see cref="Result" /> 가 끝난다.</summary>
public sealed partial class DialogRequest(string title, string message) : ObservableObject
{
    private readonly TaskCompletionSource<bool> _result = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public string Title { get; } = title;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasMessage))]
    public partial string Message { get; set; } = message;

    public bool HasMessage => Message.Length > 0;

    /// <summary>[자세히]를 눌러야 보이는 글.</summary>
    public string? Details { get; init; }

    public bool HasDetails => Details is not null;

    public string ConfirmText { get; init; } = L.T("Common_Ok");

    public string CancelText { get; init; } = L.T("Common_Cancel");

    public bool HasCancel { get; init; } = true;

    /// <summary>[취소]·[확인] 말고 할 수 있는 일(주소 복사 등) — 하면 취소한 것으로 닫힌다.</summary>
    public string? ActionText { get; init; }

    public Func<Task>? Action { get; init; }

    public bool HasAction => Action is not null;

    public bool IsDestructive { get; init; }

    public bool HasInput { get; init; }

    public bool IsPassword { get; init; }

    public char PasswordChar => IsPassword ? '•' : '\0';

    public string? InputWatermark { get; init; }

    public string? CheckLabel { get; init; }

    public bool HasCheck => CheckLabel is not null;

    [ObservableProperty] public partial string InputText { get; set; } = string.Empty;

    [ObservableProperty] public partial bool IsChecked { get; set; }

    public Task<bool> Result => _result.Task;

    public event Action<DialogRequest>? Closed;

    [RelayCommand]
    private void Confirm()
    {
        Close(true);
    }

    [RelayCommand]
    private void Cancel()
    {
        Close(false);
    }

    [RelayCommand]
    private async Task RunAction()
    {
        Close(false);
        await Action!();
    }

    private void Close(bool ok)
    {
        if (!_result.TrySetResult(ok)) return;

        Closed?.Invoke(this);
    }
}
