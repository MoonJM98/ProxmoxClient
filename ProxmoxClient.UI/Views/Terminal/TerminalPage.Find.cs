using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.TextInput;
using Avalonia.Layout;
using Avalonia.Media;
using ProxmoxClient.UI.Localization;
using ProxmoxClient.UI.Platform;
using ProxmoxClient.UI.Views.Controls;
using ProxmoxClient.UI.Views.Shared;

namespace ProxmoxClient.UI.Views.Terminal;

/// <summary>
///     출력에서 찾기 — [찾기]·Ctrl+Shift+F(Ctrl+F 는 셸이 쓴다). 막대는 터미널 위에 겹쳐 칸 수(PTY 크기)가 바뀌지 않는다.
///     새 출력이 아래에 쌓이므로 Enter 는 위로, Shift+Enter 는 아래로 찾는다.
/// </summary>
public sealed partial class TerminalPage
{
    private Border? _findBar;
    private TextBox? _findText;
    private TextBlock? _findCount;

    private bool IsFinding => _findBar?.IsVisible == true;

    private Border BuildFindBar()
    {
        _findText = new TextBox { PlaceholderText = L.T("Con_FindHint"), MinWidth = PlatformInfo.IsDesktop ? 220 : 0 };
        TextInputOptions.SetReturnKeyType(_findText, TextInputReturnKeyType.Search);
        _findText.TextChanged += (_, _) => ShowFound(_terminal.Find(_findText.Text ?? string.Empty));
        _findText.KeyDown += (_, e) =>
        {
            if (e.Key == Avalonia.Input.Key.Escape) CloseFind();
            else if (e.Key == Avalonia.Input.Key.Enter) ShowFound(_terminal.FindNext(!e.KeyModifiers.HasFlag(KeyModifiers.Shift)));
            else return;

            e.Handled = true;
        };
        _findCount = new TextBlock
        {
            MinWidth = 48, TextAlignment = TextAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(6, 0), Classes = { "subtle" }
        };

        var row = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto,Auto,Auto,Auto") };
        foreach (var control in new Control[]
                 {
                     _findText, _findCount,
                     FindButton("IconArrowUp", L.T("Con_FindOlder"), () => ShowFound(_terminal.FindNext(true))),
                     FindButton("IconArrowDown", L.T("Con_FindNewer"), () => ShowFound(_terminal.FindNext(false))),
                     FindButton("IconX", L.T("Common_Close"), CloseFind)
                 })
        {
            Grid.SetColumn(control, row.Children.Count);
            row.Children.Add(control);
        }

        var bar = new Border
        {
            Padding = new Thickness(6), VerticalAlignment = VerticalAlignment.Top, BorderThickness = new Thickness(1),
            HorizontalAlignment = PlatformInfo.IsDesktop ? HorizontalAlignment.Right : HorizontalAlignment.Stretch,
            Margin = PlatformInfo.IsDesktop ? new Thickness(0, 8, 16, 0) : new Thickness(0),
            CornerRadius = new CornerRadius(PlatformInfo.IsDesktop ? 6 : 0), Child = row
        };
        bar.Bind(Border.BackgroundProperty, bar.GetResourceObservable("BrushPanel"));
        bar.Bind(Border.BorderBrushProperty, bar.GetResourceObservable("BrushBorder"));
        return bar;
    }

    private static Button FindButton(string iconKey, string tip, Action click)
    {
        var size = PlatformInfo.IsTouch ? 44 : 32;
        var button = new Button
        {
            MinWidth = size, MinHeight = size, Padding = new Thickness(6), Margin = new Thickness(2, 0, 0, 0), Focusable = false
        };
        IconAssist.SetIcon(button, RowDetailSheet.Icon(iconKey));
        ToolTip.SetTip(button, tip);
        button.Click += (_, _) => click();
        return button;
    }

    private void OnFindShortcut(object? sender, KeyEventArgs e)
    {
        if (e is not { Key: Avalonia.Input.Key.F, KeyModifiers: (KeyModifiers.Control | KeyModifiers.Shift) or KeyModifiers.Meta }) return;

        OpenFind();
        e.Handled = true;
    }

    private void OpenFind()
    {
        if (_findBar is null) _terminalHost.Children.Add(_findBar = BuildFindBar());
        _findBar.IsVisible = true;
        _findText!.Focus();
        _findText.SelectAll();
        ShowFound(_terminal.Find(_findText.Text ?? string.Empty));
    }

    private void CloseFind()
    {
        _findBar!.IsVisible = false;
        _terminal.Find(string.Empty);
        _terminal.FocusInput();
    }

    private void ShowFound((int Index, int Count) found)
    {
        _findCount!.Text = string.IsNullOrEmpty(_findText!.Text) ? string.Empty
            : found.Count > 0 ? $"{found.Index}/{found.Count}"
            : L.T(_terminal.Buffer.IsAlternateScreen ? "Term_FindNoneShown" : "Con_FindNone"); // 전체 화면 프로그램은 보이는 데만 찾는다
    }

    /// <summary>메뉴·대화상자를 닫은 뒤 — 찾는 중이 아니면 터미널로 포커스를 돌린다.</summary>
    public void FocusUnlessFinding()
    {
        if (!IsFinding) _terminal.FocusInput();
    }
}
