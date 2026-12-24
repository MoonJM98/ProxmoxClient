using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using ProxmoxClient.UI.Localization;
using ProxmoxClient.UI.Services;

namespace ProxmoxClient.UI.Views.Console;

/// <summary>원격 화면 아래에 겹치는 띠 — 글을 넣는 진행과 [그만], 올린 파일의 경로처럼 이어서 할 일이 있는 결과.</summary>
internal sealed class ConsoleNote : Border
{
    private readonly TextBlock _text = new() { Foreground = Brushes.White, TextWrapping = TextWrapping.Wrap };
    private readonly ProgressBar _progress = new() { Margin = new Thickness(0, 8, 0, 0), MinWidth = 0 };
    private readonly WrapPanel _buttons = new() { HorizontalAlignment = HorizontalAlignment.Right };
    private int _shown;
    private Action? _kept;

    public ConsoleNote()
    {
        Background = new SolidColorBrush(Color.Parse("#E6202020"));
        CornerRadius = new CornerRadius(10);
        Padding = new Thickness(14, 10);
        Margin = new Thickness(12);
        IsVisible = false;
        this.Scaled(note => (note.MinWidth, note.MaxWidth) = (TextScale.Of(260), TextScale.Of(420)));
        Child = new StackPanel { Children = { _text, _progress, _buttons } };
    }

    /// <summary>알린다 — 이어서 할 일이 있으면 단추와 함께. 단추를 누르거나 <paramref name="seconds" /> 가 지나면 사라진다.</summary>
    public void Show(string text, int seconds, params (string Label, Func<Task> Run)[] actions)
    {
        Open(text, actions.Length > 0 ? () => Task.CompletedTask : null, actions);

        var shown = _shown;
        // 헤드리스 검사에서도 돌도록 타이머 대신 Task.Delay + Post
        _ = Task.Delay(seconds * 1000).ContinueWith(_ => Dispatcher.UIThread.Post(() =>
        {
            if (shown == _shown) Close();
        }), TaskScheduler.Default);
    }

    /// <summary>[닫기]나 <see cref="Release" /> 까지 남는 알림 — 다른 알림이나 진행이 덮어도 그 뒤에 다시 보인다.</summary>
    public void Keep(string text, params (string Label, Func<Task> Run)[] actions)
    {
        _kept = () =>
        {
            Open(text, () =>
            {
                Release();
                return Task.CompletedTask;
            }, actions);
        };
        _kept();
    }

    public void Release()
    {
        _kept = null;
        Close();
    }

    /// <summary>진행을 보인다 — 끝나면 <see cref="Close" />.</summary>
    public void ShowProgress(string text, Action stop)
    {
        Open(text);
        IsHitTestVisible = true;
        _progress.Value = 0;
        _progress.IsVisible = true;
        AddButton(L.T("Con_StopRetry"), () =>
        {
            stop();
            return Task.CompletedTask;
        });
    }

    public bool ShowsProgress => IsVisible && _progress.IsVisible;

    public void Report(string text, double percent)
    {
        _text.Text = text;
        _progress.Value = percent;
    }

    public void Close()
    {
        _shown++;
        IsVisible = false;
        _kept?.Invoke();
    }

    /// <param name="close">[닫기] — 없으면 글만 보이고 뒤의 원격 화면이 눌린다.</param>
    private void Open(string text, Func<Task>? close = null, params (string Label, Func<Task> Run)[] actions)
    {
        _shown++;
        _text.Text = text;
        _progress.IsVisible = false;
        _buttons.Children.Clear();
        if (close is not null) AddButton(L.T("Common_Close"), close);
        foreach (var (label, run) in actions.Reverse()) AddButton(label, run); // 먼저 권하는 일이 오른쪽 끝
        if (actions.Length > 0) _buttons.Children[^1].Classes.Add("AccentButton");
        IsHitTestVisible = close is not null;
        IsVisible = true;
    }

    private void AddButton(string label, Func<Task> run)
    {
        var button = new Button { Content = label, Margin = new Thickness(6, 8, 0, 0), Focusable = false };
        button.Click += async (_, _) =>
        {
            Close();
            await run();
        };
        _buttons.Children.Add(button);
    }
}
