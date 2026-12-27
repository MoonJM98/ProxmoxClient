using System.Collections.ObjectModel;
using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using ProxmoxClient.Core.Api;
using ProxmoxClient.Core.Models;
using ProxmoxClient.UI.Localization;
using ProxmoxClient.UI.Platform;
using ProxmoxClient.UI.Services;
using ProxmoxClient.UI.ViewModels;

namespace ProxmoxClient.UI.Views.Shared;

/// <summary>
///     설정 파일 같은 긴 텍스트를 읽고(저장 함수가 있으면) 고친다. 고친 글이 있으면 다시 읽거나 떠나기 전에 버릴지 묻는다.
/// </summary>
public sealed class TextEditTab : UserControl, IUnsavedChanges, IShortcutTarget
{
    private readonly Func<Task<(string Text, string Digest)>> _load;
    private readonly Func<string, string, Task>? _save;
    private readonly string _title;
    private readonly TextBox _editor;
    private readonly Button _saveButton;
    private readonly TextBlock _status = new SelectableTextBlock
    {
        Classes = { "subtle" }, TextWrapping = TextWrapping.Wrap, VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center,
        [KeyboardNavigation.IsTabStopProperty] = false
    };
    private readonly Button _retry = new() { Content = L.T("Tables_Retry"), Classes = { "link" }, IsVisible = false };
    private readonly ProgressBar _progress = new()
        { IsIndeterminate = true, VerticalAlignment = Avalonia.Layout.VerticalAlignment.Top, IsVisible = false };
    private string? _saved; // 서버에 있는 글 — 아직 못 읽었으면 null
    private string _digest = string.Empty;
    private string _loaded = string.Empty;
    private bool _busy;

    /// <param name="titleKey">고치는 글의 이름 — 저장하거나 버릴지 물을 때 보인다.</param>
    /// <param name="lacking">고치는 데 모자란 권한.</param>
    public TextEditTab(Func<Task<(string Text, string Digest)>> load, Func<string, string, Task>? save,
        string hintKey, string? titleKey = null, string? lacking = null)
    {
        _load = load;
        _save = save;
        _title = titleKey is null ? string.Empty : L.T(titleKey);
        _editor = new TextBox
        {
            AcceptsReturn = true, TextWrapping = TextWrapping.NoWrap,
            VerticalContentAlignment = Avalonia.Layout.VerticalAlignment.Top, // WPF 처럼 글은 위에서부터
            FontFamily = ProxmoxClient.UI.AppFonts.MonoText, [!FontSizeProperty] = TextScale.Font(13)
        };
        _editor.PropertyChanged += (_, e) =>
        {
            if (e.Property == TextBox.TextProperty) Update();
        };
        _saveButton = ActionBar.IconButton(L.T("Common_Save"), "IconSave", this);
        _saveButton.Click += async (_, _) => await SaveAsync();
        var reload = ActionBar.IconButton(L.T("Common_Refresh"), "IconRefresh", this);
        reload.Click += async (_, _) => await ReloadAsync();
        var bar = new WrapPanel { Children = { reload } };
        if (save is not null || lacking is not null) bar.Children.Insert(0, _saveButton);
        _saveButton.DisableWithout(lacking);
        if (lacking is not null && PlatformInfo.IsTouch) bar.Children.Add(PrivilegeTip.Line(lacking));

        var top = new StackPanel
        {
            Spacing = 6, Margin = new Thickness(0, 0, 0, 8),
            Children =
            {
                bar,
                new TextBlock
                {
                    Text = L.T(hintKey), Classes = { "subtle" }, TextWrapping = TextWrapping.Wrap,
                    TextTrimming = TextTrimming.None, IsVisible = L.Has(hintKey)
                },
                new WrapPanel { Children = { _status, _retry } }
            }
        };
        _retry.Click += async (_, _) => await ReloadAsync();
        DockPanel.SetDock(top, Dock.Top);
        Content = new DockPanel { Classes = { "body" }, Margin = PageMargin.All, Children = { top, new Panel { Children = { _editor, _progress } } } };
        Update();
        AttachedToVisualTree += async (_, _) =>
        {
            if (string.IsNullOrEmpty(_editor.Text) && !IsChanged) await ReloadAsync();
        };
    }

    private string Text => (_editor.Text ?? string.Empty).Replace("\r\n", "\n");

    private bool IsChanged => _saved is not null && Text != _saved;

    public bool HasUnsavedChanges => IsChanged;

    public void DiscardChanges() => _editor.Text = _saved;

    private void Update()
    {
        _editor.IsReadOnly = _save is null || _saved is null || _busy; // 못 읽은 글을 빈 글로 덮어쓰지 않게
        _saveButton.IsEnabled = IsChanged && !_busy;
    }

    private void SetBusy(bool busy)
    {
        _busy = busy;
        if (!busy) _progress.IsVisible = false;
        Update();
    }

    bool IShortcutTarget.OnShortcut(KeyEventArgs e)
    {
        if (e.Key != Key.F5) return false;

        _ = ReloadAsync();
        return true;
    }

    private async Task ReloadAsync()
    {
        if (_busy || !await UnsavedChanges.MayLeaveAsync(this, _title)) return;

        SetBusy(true);
        _progress.IsVisible = true;
        try
        {
            var (text, digest) = await _load();
            _editor.Text = _saved = text.Replace("\r\n", "\n");
            _digest = digest;
            ShowStatus(string.Empty, "SubtleTextBrush");
        }
        catch (Exception ex)
        {
            ShowStatus(L.T("MainViewModel_M07", ErrorText.Describe(ex)), "BrushErr");
            _retry.IsVisible = true;
        }
        finally
        {
            SetBusy(false);
        }
    }

    private async Task SaveAsync()
    {
        if (_busy || _save is null) return;

        SetBusy(true);
        AppServices.Dialogs.PropertyChanged += ShowSaving;
        try
        {
            using (WriteConfirmation.Begin(L.T("Nh_SaveNamed", _title))) await _save(Text, _digest);
            _saved = Text;
        }
        catch (WriteCancelledException)
        {
            ShowStatus(string.Empty, "SubtleTextBrush");
            return;
        }
        catch (Exception ex)
        {
            ShowStatus(ex is ProxmoxApiException { IsDigestMismatch: true }
                ? L.T("Nh_TextOutdated")
                : L.T("TableTab_ActionFailed", ErrorText.Describe(ex)), "BrushErr");
            return;
        }
        finally
        {
            AppServices.Dialogs.PropertyChanged -= ShowSaving;
            SetBusy(false);
        }

        await ReloadAsync();
        if (!_retry.IsVisible) ShowStatus(L.T("TextEditTab_Saved"), "BrushOk");
    }

    /// <summary>저장할지 묻는 창이 닫히면 보내기 시작한다.</summary>
    private void ShowSaving(object? sender, PropertyChangedEventArgs e)
    {
        if (AppServices.Dialogs.IsDialogOpen) return;

        ShowStatus(L.T("Common_Saving"), "SubtleTextBrush");
        _progress.IsVisible = true;
    }

    private void ShowStatus(string text, string brush)
    {
        _status.Text = text;
        _status.Foreground = RowDetailSheet.Brush(brush);
        _retry.IsVisible = false;
    }
}

/// <summary>표 하나를 새 화면으로 — WPF TableWindow.ShowModal 대신(모달 창 없이 화면 스택에 쌓는다).</summary>
public static class TableWindow
{
    public static string? ShowModal(object? owner, string title, Control content)
    {
        _ = AppServices.Navigator.PushViewAsync(title, content);
        return null;
    }
}

/// <summary>긴 텍스트를 새 화면으로 — WPF TextViewWindow.ShowModal 대신.</summary>
public static class TextViewWindow
{
    /// <param name="secret">비밀 값이다(<see cref="LogView.IsSecret" />).</param>
    public static string? ShowModal(object? owner, string title, string text, bool secret = false)
    {
        return Show(title, Lines(text).Select(line => new LogText(line)), secret);
    }

    /// <summary>바뀐 내용 — 더한 줄은 초록, 뺀 줄은 빨강.</summary>
    public static string? ShowDiff(string title, string diff)
    {
        return Show(title, Lines(diff).Select(line => new LogText(line, line.Length == 0 ? null : line[0] switch
        {
            '+' => RowDetailSheet.Brush("BrushOk"),
            '-' => RowDetailSheet.Brush("BrushErr"),
            '@' => RowDetailSheet.Brush("BrushDim"),
            _ => null
        })));
    }

    private static string? Show(string title, IEnumerable<LogText> lines, bool secret = false)
    {
        _ = AppServices.Navigator.PushViewAsync(title,
            new LogView(new ObservableCollection<LogText>(lines), title, startAtEnd: false) { Margin = PageMargin.All, IsSecret = secret });
        return null;
    }

    private static string[] Lines(string text) => text.ReplaceLineEndings("\n").TrimEnd('\n').Split('\n');
}

/// <summary>작업 로그 화면 — WPF TaskLogViewer.Show 대신.</summary>
public static class TaskLogViewer
{
    public static void Show(ProxmoxApiClient api, PveTask task, object? owner)
    {
        _ = AppServices.Navigator.PushAsync(new TaskLogViewModel(api, task));
    }
}
