using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.LogicalTree;
using Avalonia.Media;
using ProxmoxClient.Core.Api;
using ProxmoxClient.Core.Models;
using ProxmoxClient.UI.Localization;
using ProxmoxClient.UI.Services;
using ProxmoxClient.UI.Views.Controls;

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
    private readonly ProgressBar _bar = new() { Maximum = 1, IsIndeterminate = true };
    private readonly StackPanel _progress;
    private readonly Button _cancel = Button(L.T("Common_Cancel"));
    private readonly WrapPanel _submits = new() { ItemSpacing = 8, LineSpacing = 8, ItemsAlignment = WrapPanelItemsAlignment.End };
    private readonly Action<PveTask>? _following = TaskTracker.Following; // 단추를 누른 흐름에는 없다
    private ProxmoxApiException? _outdated;
    private bool _accepted;
    private bool _canSend = true;

    protected FormSheet(string title, string okKey = "Common_Ok")
    {
        Title = title;
        _cancel.Click += (_, _) =>
        {
            if (IsBusy) CancelSending?.Invoke();
            else Close();
        };
        UseSubmits([(L.T(okKey), () => { })]);
        _progress = new StackPanel { Spacing = 6, IsVisible = false, Children = { _bar, _doing } };
        var buttons = new WrapPanel
        {
            ItemSpacing = 8, LineSpacing = 8, ItemsAlignment = WrapPanelItemsAlignment.End,
            HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center, Children = { _cancel, _submits }
        };
        var fields = new ScrollViewer { Padding = new Thickness(20, 4, 20, 4), Content = _body };
        Error.Bind(IsVisibleProperty, Error.GetObservable(TextBlock.TextProperty, text => !string.IsNullOrEmpty(text)));

        // 화면 순서 = Tab 순서: 입력 칸 → 고급 → 취소 → 확인
        var layout = new Grid
        {
            RowDefinitions = RowDefinitions.Parse("Auto,*,Auto"),
            Children =
            {
                new TextBlock { Text = title, Classes = { "headline" }, Margin = new Thickness(20, 18, 20, 8) },
                InRow(1, fields),
                InRow(2, new StackPanel
                {
                    Margin = new Thickness(20, 8, 20, 16), Spacing = 10,
                    Children =
                    {
                        Error, _progress,
                        new DockPanel { Children = { _options, buttons } }
                    }
                })
            }
        };
        Content = new LowScreenScroll { Middle = fields, MiddleMaxHeight = 520, Content = layout };
    }

    /// <summary>보내는 중 — 닫히지 않는다.</summary>
    public bool IsBusy { get; private set; }

    public string Title { get; }

    /// <summary>지금 보낼 수 있는가 — 아니면 [확인]을 끈다.</summary>
    protected bool CanSend
    {
        set
        {
            _canSend = value;
            _submits.IsEnabled = value && !IsBusy;
        }
    }

    /// <summary>보내는 일을 멈추는 방법 — 정해 두면 보내는 중에도 [취소]를 누를 수 있다. 보내기 시작할 때 정한다.</summary>
    protected Action? CancelSending
    {
        get;
        set
        {
            field = value;
            _cancel.IsEnabled = !IsBusy || value is not null;
        }
    }

    /// <summary>입력 칸들이 놓이는 곳.</summary>
    protected Avalonia.Controls.Controls Body => _body.Children;

    /// <summary>단추 왼쪽(고급 확인란).</summary>
    protected Avalonia.Controls.Controls Options => _options.Children;

    /// <summary>창 아래의 붉은 글.</summary>
    protected TextBlock Error { get; } = new SelectableTextBlock
    {
        Foreground = RowDetailSheet.Brush("BrushErr"), TextWrapping = TextWrapping.Wrap, [KeyboardNavigation.IsTabStopProperty] = false
    };

    /// <summary>기본 단추(처음에는 [확인]).</summary>
    protected Button Submit => (Button)_submits.Children[^1];

    /// <summary>[확인] 대신 놓을 단추들 — 누르면 <paramref name="submits" /> 의 일을 하고 보낸다. 마지막이 기본 단추다.</summary>
    protected void UseSubmits(IEnumerable<(string Label, Action Choose)> submits)
    {
        _submits.Children.Clear();
        foreach (var (label, choose) in submits)
        {
            var button = Button(label);
            button.Click += async (_, _) =>
            {
                choose();
                await SubmitAsync();
            };
            _submits.Children.Add(button);
        }

        Submit.Classes.Add("accent");
    }

    /// <summary>닫기 전에 버릴지 물을 만큼 적었는가 — 두 칸부터. 긴 글은 다시 적기 어려워 한 칸이어도 묻는다.</summary>
    public virtual bool HasDraft
    {
        get
        {
            var edited = _body.GetLogicalDescendants().OfType<FormInput>().Where(input => input.IsEdited).ToList();
            return edited.Count > 1 || edited.Exists(input => input.Field.Kind == FormFieldKind.Multiline);
        }
    }

    /// <summary>뒤로 가기·Esc — [취소]와 달리 실수로 누르기 쉽다.</summary>
    public async void Dismiss()
    {
        if (IsBusy) return;
        if (!HasDraft || await Ask.DiscardAsync(Title)) Close();
    }

    private void Close()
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

    /// <summary>보내는 동안 얼마나 보냈는지(0~1) 보인다 — 알리지 않거나 null 이면 끝을 모르는 막대다.</summary>
    protected internal void ShowProgress(double? fraction, string text)
    {
        _bar.IsIndeterminate = fraction is null;
        _bar.Value = fraction ?? 0;
        _doing.Text = text;
    }

    /// <summary>띄우고 닫힐 때까지 기다린다 — 보냈으면 true, 취소했으면 false.</summary>
    protected async Task<bool> RunAsync()
    {
        await AppServices.Dialogs.ShowSheetAsync(this);
        // 그사이 바뀐 설정을 덮어쓰지 않게 거절됐다 — 부른 쪽이 알리고 다시 읽는다(DigestGuard)
        if (!_accepted && _outdated is not null) throw _outdated;
        return _accepted;
    }

    /// <summary>[확인]을 누른 것과 같다.</summary>
    protected async Task SubmitAsync()
    {
        Error.Text = null;
        if (IsBusy || !Check()) return;

        var focused = TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() as InputElement;
        SetBusy(true);
        TaskTracker.Following = _following;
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
        _bar.IsIndeterminate = true; // ShowProgress 가 바꿔 둔 것을 되돌린다
        _doing.Text = null;
        _progress.IsVisible = busy;
        _body.IsEnabled = !busy;
        _options.IsEnabled = !busy;
        _submits.IsEnabled = !busy && _canSend;
        CancelSending = null;
    }

    private static Button Button(string label)
    {
        return DialogFooter.Fit(new Button { Content = label });
    }

    private static T InRow<T>(int row, T control) where T : Control
    {
        Grid.SetRow(control, row);
        return control;
    }
}
