using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using ProxmoxClient.UI.Localization;
using ProxmoxClient.UI.Services;

namespace ProxmoxClient.UI.Views.Shared;

/// <summary>
///     서버에서 읽는 것 하나 — 처음 읽거나 사람이 다시 읽게 하면 진행 막대를, 읽지 못하면 까닭과 [다시 시도]를 보인다.
///     저절로 다시 읽을 때는 막대가 없어 깜빡이지 않고, 앞에서 읽은 것은 남겨 둔다.
/// </summary>
internal sealed class LoadState
{
    private readonly Func<Task> _load;
    private readonly string _failedKey;
    private readonly SelectableTextBlock _error = new()
    {
        Foreground = StatusChip.BrushOf(StatusLevel.Error), TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center,
        Margin = new Thickness(0, 0, 8, 0), [KeyboardNavigation.IsTabStopProperty] = false
    };
    private int _reads; // 겹쳐 읽으면 마지막에 시작한 것만 보인다

    /// <param name="load">읽어서 화면에 넣는다. 읽지 못하면 예외를 그대로 낸다.</param>
    public LoadState(Func<Task> load, string failedKey = "Guest_LoadFailed")
    {
        _load = load;
        _failedKey = failedKey;
        var retry = new Button { Content = L.T("Tables_Retry"), Classes = { "link" }, Margin = new Thickness(-8, 0, 0, 0) }; // 다음 줄로 내려가도 글과 왼쪽이 맞게
        retry.Click += async (_, _) => await ReadAsync();
        Failure = new WrapPanel { IsVisible = false, Children = { _error, retry } };
    }

    /// <summary>진행 막대 — 내용이 밀리지 않게 그 위에 겹쳐 둔다.</summary>
    public ProgressBar Bar { get; } = new() { IsIndeterminate = true, VerticalAlignment = VerticalAlignment.Top };

    /// <summary>읽지 못한 까닭과 [다시 시도].</summary>
    public WrapPanel Failure { get; }

    /// <summary>마지막에 읽지 못했고, 다시 읽는 중도 아니다.</summary>
    public bool HasFailed { get; private set; }

    /// <summary>진행 막대를 보이며 읽는다.</summary>
    public Task ReadAsync()
    {
        Failure.IsVisible = false;
        Bar.IsVisible = true;
        return RefreshAsync();
    }

    /// <summary>저절로 다시 읽는다.</summary>
    public async Task RefreshAsync()
    {
        HasFailed = false;
        var read = ++_reads;
        Exception? failure = null;
        try
        {
            await _load();
        }
        catch (OperationCanceledException)
        {
            return; // 화면을 떠나 그만뒀다 — 돌아오면 다시 읽는다
        }
        catch (Exception ex)
        {
            failure = ex;
        }

        if (read != _reads) return;

        HasFailed = failure is not null;
        if (failure is not null) _error.Text = L.T(_failedKey, ErrorText.Describe(failure));
        Failure.IsVisible = HasFailed;
        Bar.IsVisible = false;
    }
}
