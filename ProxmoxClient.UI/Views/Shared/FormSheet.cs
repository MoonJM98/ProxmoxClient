using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using ProxmoxClient.Core.Api;
using ProxmoxClient.UI.Localization;
using ProxmoxClient.UI.Services;

namespace ProxmoxClient.UI.Views.Shared;

/// <summary>
///     입력 시트의 틀 — 제목 · 내용 · 단추. [확인]을 누르면 창을 둔 채 보내고 서버가 받아들인 뒤에 닫는다.
///     거절되거나 변경 확인에서 취소하면 적은 값이 그대로 남는다.
/// </summary>
public abstract class FormSheet : UserControl, IDismissible, IBusySheet
{
    private readonly StackPanel _body = new() { Spacing = 10 };
    private readonly Panel _options = new();
    private readonly TextBlock _doing = new() { Classes = { "subtle" }, TextWrapping = TextWrapping.Wrap };
    private readonly StackPanel _progress;
    private readonly Button _ok = Button("Common_Ok");
    private readonly Button _cancel = Button("Common_Cancel");
    private ProxmoxApiException? _outdated;
    private bool _accepted;

    protected FormSheet(string title)
    {
        _ok.Classes.Add("accent");
        _ok.Click += async (_, _) => await SubmitAsync();
        _cancel.Click += (_, _) => Dismiss();
        _progress = new StackPanel
        {
            Spacing = 6, IsVisible = false, Children = { new ProgressBar { IsIndeterminate = true }, _doing }
        };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { _cancel, _ok } };
        Grid.SetColumn(buttons, 1);
        Error.Bind(IsVisibleProperty, Error.GetObservable(TextBlock.TextProperty, text => !string.IsNullOrEmpty(text)));

        // 화면 순서 = Tab 순서: 입력 칸 → 고급 → 취소 → 확인
        Content = new Grid
        {
            RowDefinitions = RowDefinitions.Parse("Auto,*,Auto"),
            Children =
            {
                new TextBlock { Text = title, Classes = { "headline" }, Margin = new Thickness(20, 18, 20, 8) },
                InRow(1, new ScrollViewer { MaxHeight = 520, Padding = new Thickness(20, 4, 20, 4), Content = _body }),
                InRow(2, new StackPanel
                {
                    Margin = new Thickness(20, 8, 20, 16), Spacing = 10,
                    Children =
                    {
                        Error, _progress,
                        new Grid { ColumnDefinitions = ColumnDefinitions.Parse("*,Auto"), Children = { _options, buttons } }
                    }
                })
            }
        };
    }

    /// <summary>보내는 중 — 닫히지 않는다.</summary>
    public bool IsBusy { get; private set; }

    /// <summary>입력 칸들이 놓이는 곳.</summary>
    protected Avalonia.Controls.Controls Body => _body.Children;

    /// <summary>단추 왼쪽(고급 확인란).</summary>
    protected Avalonia.Controls.Controls Options => _options.Children;

    /// <summary>창 아래의 붉은 글.</summary>
    protected TextBlock Error { get; } = new() { Foreground = RowDetailSheet.Brush("BrushErr"), TextWrapping = TextWrapping.Wrap };

    public void Dismiss()
    {
        if (!IsBusy) AppServices.Dialogs.CloseSheet(this);
    }

    /// <summary>적은 값을 검사한다 — 고칠 것이 있으면 어디인지 알리고 false.</summary>
    protected abstract bool Check();

    /// <summary>검사한 값을 보낸다.</summary>
    protected abstract Task SendAsync();

    /// <summary>서버가 거절한 까닭을 보인다.</summary>
    protected virtual void ShowRefusal(ProxmoxApiException ex)
    {
        Error.Text = ErrorText.Describe(ex);
    }

    /// <summary>띄우고 닫힐 때까지 기다린다 — 보냈으면 true, 취소했으면 false.</summary>
    protected async Task<bool> RunAsync()
    {
        await AppServices.Dialogs.ShowSheetAsync(this);
        // 그사이 바뀐 설정을 덮어쓰지 않게 거절됐다 — 부른 쪽이 알리고 다시 읽는다(DigestGuard)
        if (!_accepted && _outdated is not null) throw _outdated;
        return _accepted;
    }

    private async Task SubmitAsync()
    {
        Error.Text = null;
        if (IsBusy || !Check()) return;

        var focused = TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() as InputElement;
        SetBusy(true);
        AppServices.Dialogs.PropertyChanged += ShowDoing;
        try
        {
            await SendAsync();
            _accepted = true;
        }
        catch (WriteCancelledException)
        {
            // 변경 확인에서 취소 — 고칠 수 있게 그대로 둔다
        }
        catch (ProxmoxApiException ex) when (ex.IsDigestMismatch)
        {
            _outdated = ex;
            Error.Text = L.T("FormDialog_Outdated");
        }
        catch (ProxmoxApiException ex)
        {
            ShowRefusal(ex);
        }
        catch (Exception ex)
        {
            Error.Text = ErrorText.Describe(ex);
        }

        AppServices.Dialogs.PropertyChanged -= ShowDoing;
        SetBusy(false);
        if (_accepted) AppServices.Dialogs.CloseSheet(this);
        else if (!IsKeyboardFocusWithin) focused?.Focus();
    }

    /// <summary>보내면서 하는 일(게스트 정지 등) — 진행 표시는 창 뒤에 있어 여기에 옮겨 적는다.</summary>
    private void ShowDoing(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(DialogService.BusyText)) _doing.Text = AppServices.Dialogs.BusyText;
    }

    private void SetBusy(bool busy)
    {
        IsBusy = busy;
        _doing.Text = null;
        _progress.IsVisible = busy;
        _body.IsEnabled = !busy;
        _options.IsEnabled = !busy;
        _ok.IsEnabled = !busy;
        _cancel.IsEnabled = !busy;
    }

    private static Button Button(string key)
    {
        return new Button { Content = L.T(key), MinWidth = 88, MinHeight = 40 };
    }

    private static T InRow<T>(int row, T control) where T : Control
    {
        Grid.SetRow(control, row);
        return control;
    }
}
