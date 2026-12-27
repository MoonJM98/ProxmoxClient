using System.Collections.Specialized;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using Avalonia.Threading;
using ProxmoxClient.UI.Localization;
using ProxmoxClient.UI.Platform;
using ProxmoxClient.UI.Services;
using ProxmoxClient.UI.Views.Controls;

namespace ProxmoxClient.UI.Views.Shared;

/// <summary>
///     긴 로그·보고서 보기 — 보이는 줄만 그리고, 찾기·여러 줄 선택(마우스)·복사·파일로 저장이 있다.
///     맨 아래를 보고 있으면 새 줄을 따라 내려가고, 위를 읽는 중이면 그대로 둔다.
/// </summary>
public sealed class LogView : UserControl
{
    /// <summary>맨 아래에서 이만큼 안이면 바닥으로 본다.</summary>
    private const double BottomSlack = 24;

    private static readonly IBrush MatchBrush = new ImmutableSolidColorBrush(Color.Parse("#7A5A1E"));
    private static readonly IBrush CurrentMatchBrush = new ImmutableSolidColorBrush(Color.Parse("#C4560A"));
    private static readonly IBrush SelectionBrush = new ImmutableSolidColorBrush(Color.Parse("#007ACC"));

    private readonly IReadOnlyList<object> _lines;
    private readonly string _fileName;
    private readonly bool _startAtEnd;
    private readonly LineList _list;
    private readonly ScrollViewer _scroll;
    private readonly TextBox _find = new()
        { VerticalAlignment = VerticalAlignment.Center, IsTabStop = !PlatformInfo.IsTouch }; // 열 때 화면 키보드가 뜨지 않게
    private readonly TextBlock _count = new()
        { Classes = { "subtle" }, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0) };
    private readonly Button _previous;
    private readonly Button _next;
    private readonly Button _toEnd;
    private readonly TextBlock _hint;
    private readonly TextBlock _notice = new()
    {
        Classes = { "subtle" }, TextWrapping = TextWrapping.Wrap, TextTrimming = TextTrimming.None, IsVisible = false,
        HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center
    };

    /// <summary>찾은 줄 번호들과 그중 지금 보는 것(없으면 -1).</summary>
    private readonly List<int> _matches = [];
    private int _match = -1;

    private (int Line, int Char) _anchor;
    private (int Line, int Char) _caret;
    private bool _selecting;
    private bool _followTail;

    /// <param name="lines">로그 줄 — 글자이거나 색이 있는 <see cref="LogText" />. 바뀌면 알리는 목록이면 뒤에 붙인 줄을 화면이 따라간다.</param>
    /// <param name="fileName">저장할 때 권하는 파일 이름(확장자 없이).</param>
    /// <param name="hintKey">단추 옆(휴대폰은 아래)에 보일 설명.</param>
    /// <param name="startAtEnd">맨 아래(최신)부터 보인다 — 보고서처럼 위에서부터 읽는 글은 false.</param>
    /// <param name="conditions">휴대폰에서 찾기 줄과 함께 놓을 조건.</param>
    /// <param name="buttons">복사·저장 앞에 둘 단추(새로 고침 등).</param>
    public LogView(IReadOnlyList<object> lines, string fileName, string? hintKey = null,
        bool startAtEnd = true, LogConditions? conditions = null, params Button[] buttons)
    {
        _lines = lines;
        _fileName = fileName;
        _startAtEnd = _followTail = startAtEnd;

        _list = new LineList(this)
        {
            ItemsSource = lines, ItemsPanel = new FuncTemplate<Panel?>(() => new VirtualizingStackPanel()),
            Focusable = true, Background = Brushes.Transparent
        };
        _scroll = new ScrollViewer
        {
            // 휴대폰·태블릿은 폭이 좁아 줄을 바꾸고, PC 는 옆으로 민다
            HorizontalScrollBarVisibility =
                PlatformInfo.IsTouch ? ScrollBarVisibility.Disabled : ScrollBarVisibility.Auto,
            Content = _list
        };
        _scroll.ScrollChanged += OnScrollChanged;
        TextScale.Watch(this, _ =>
        {
            if (_startAtEnd && _followTail) ScrollToTail(); // 줄 높이가 바뀌면 보던 자리가 어긋난다
        });
        _list.PointerPressed += OnPointerPressed;
        _list.PointerMoved += OnPointerMoved;
        _list.PointerReleased += (_, _) => _selecting = false;
        _list.ContextRequested += OnContextRequested;

        var iconOnly = !PlatformInfo.IsDesktop;
        var copy = ActionBar.IconButton(L.T("Task_LogCopyAll"), "IconCopy", this, iconOnly);
        copy.Click += async (_, _) => await CopyAsync(Text);
        var save = ActionBar.IconButton(L.T("Tables_SaveFile"), "IconDownload", this, iconOnly);
        save.Click += async (_, _) => await TextFile.SaveAsync(this, Text, _fileName);
        _previous = ActionBar.IconButton(L.T("Tables_FindPrevious"), "IconArrowUp", this, true);
        _previous.Click += (_, _) => Step(-1);
        _next = ActionBar.IconButton(L.T("Tables_FindNext"), "IconArrowDown", this, true);
        _next.Click += (_, _) => Step(1);
        _toEnd = ActionBar.IconButton(L.T("Tables_LogToEnd"), "IconArrowDown", this);
        _toEnd.HorizontalAlignment = HorizontalAlignment.Right;
        _toEnd.VerticalAlignment = VerticalAlignment.Bottom;
        _toEnd.Margin = new Thickness(0, 0, 20, 12);
        _toEnd.IsVisible = false;
        _toEnd.Click += (_, _) => ScrollToTail();

        _find.PlaceholderText = L.T("Tables_LogFind");
        _find.TextChanged += (_, _) => Search();
        _find.KeyDown += OnFindKeyDown;

        _hint = new TextBlock
        {
            Text = hintKey is null ? null : L.T(hintKey), Classes = { "subtle" }, TextWrapping = TextWrapping.Wrap,
            IsVisible = !string.IsNullOrEmpty(hintKey), VerticalAlignment = VerticalAlignment.Center
        };
        buttons = [.. buttons, copy, save];
        var top = PlatformInfo.IsDesktop ? DesktopBar(buttons, _hint) : MobileBar(buttons, _hint, conditions);
        DockPanel.SetDock(top, Dock.Top);
        Content = new DockPanel
        {
            Children =
            {
                top,
                new Border
                {
                    Classes = { "FormPanel" }, Padding = new Thickness(10, 8),
                    Child = new Panel { Children = { _scroll, _notice, _toEnd } }
                }
            }
        };

        if (lines is INotifyCollectionChanged growing)
        {
            AttachedToVisualTree += (_, _) => growing.CollectionChanged += OnLinesChanged;
            DetachedFromVisualTree += (_, _) => growing.CollectionChanged -= OnLinesChanged;
        }

        Search();
    }

    /// <summary>전체 글(복사·저장용).</summary>
    public string Text => string.Join(Environment.NewLine, _lines);

    /// <summary>단추 옆의 설명을 보일지.</summary>
    public bool ShowsHint
    {
        set => _hint.IsVisible = value && !string.IsNullOrEmpty(_hint.Text);
    }

    public void FocusFind()
    {
        _find.Focus();
    }

    /// <summary>지금 맨 아래를 따라가는지 — 위를 읽는 중이면 false.</summary>
    public bool IsFollowingTail => _followTail;

    /// <summary>위로 올려 맨 위에 가까워졌다 — 더 옛 줄을 읽을 때.</summary>
    public event Action? NearTop;

    /// <summary>맨 위 가까이를 보고 있는지 — 줄이 화면을 다 채우지 못했을 때도.</summary>
    public bool IsNearTop => _scroll.Offset.Y < _scroll.Viewport.Height / 2;

    /// <summary>한 줄도 없을 때 보일 글.</summary>
    public string? Notice
    {
        set
        {
            _notice.Text = value;
            _notice.IsVisible = !string.IsNullOrEmpty(value);
        }
    }

    /// <summary>앞에 옛 줄을 붙이는 동안 읽던 줄을 그 자리에 둔다.</summary>
    public void KeepPlace(Action prepend)
    {
        var top = VisibleLines().MinBy(line => line.Index);
        var (index, count, offset) = (top?.Index ?? 0, _lines.Count, _scroll.Offset);
        var y = top?.TranslatePoint(default, _scroll)?.Y ?? 0;
        var lineHeight = _scroll.Extent.Height / Math.Max(1, count);
        prepend();
        if (top is null) return;

        // 가상화 목록은 보이지 않는 줄의 높이를 모른다 — 어림한 곳으로 옮겨 다시 그리게 한 뒤 그 줄에 맞춘다
        var added = _lines.Count - count;
        _scroll.UpdateLayout();
        _scroll.Offset = offset + new Vector(0, added * lineHeight);
        _scroll.UpdateLayout();
        _list.ScrollIntoView(index + added);
        _scroll.UpdateLayout();
        if (_list.ContainerFromIndex(index + added)?.TranslatePoint(default, _scroll) is { } at)
            _scroll.Offset += new Vector(0, at.Y - y);
    }

    private string Query => _find.Text ?? string.Empty;

    /// <summary>[단추들] 설명 … [찾기 칸 · 3/12 · ↑ ↓] — 좁으면 한 줄씩.</summary>
    private DockPanel DesktopBar(IReadOnlyList<Button> buttons, TextBlock hint)
    {
        var left = new WrapPanel();
        left.Children.AddRange(buttons);
        _find[!WidthProperty] = TextScale.Size(200);
        _find.Margin = new Thickness(0, 0, 0, 4);
        var found = new StackPanel { Orientation = Orientation.Horizontal, Children = { _count, _previous, _next } };
        var right = new FitWrapPanel { VerticalAlignment = VerticalAlignment.Top, Children = { _find, found } };
        _next.Margin = new Thickness(0, 0, 0, 4);
        hint.Margin = new Thickness(4, 0, 12, 4);
        var bar = new DockPanel { Margin = new Thickness(0, 0, 0, 6), Children = { right, new HintBar(left, hint) } };
        KeyboardNavigation.SetTabNavigation(bar, KeyboardNavigationMode.Local); // 찾기 칸을 먼저 놓지만 Tab 은 왼쪽 단추부터
        foreach (var button in buttons) button.TabIndex = 0;
        bar.SizeChanged += (_, _) => Place();
        found.SizeChanged += (_, _) => Place();
        return bar;

        // 단추들과 나란히 놓을 자리가 없으면 찾기 칸을 그 아래로 내린다
        void Place() =>
            DockPanel.SetDock(right, buttons.Sum(b => b.DesiredSize.Width) + right.DesiredSize.Width <= bar.Bounds.Width ? Dock.Right : Dock.Bottom);
    }

    /// <summary>찾기 칸이 폭을 채우고, 찾는 동안에는 다른 단추 자리에 ↑ ↓ 가 온다.</summary>
    private DockPanel MobileBar(IReadOnlyList<Button> buttons, TextBlock hint, LogConditions? conditions)
    {
        _find.InnerRightContent = _count;
        var row = new Grid { ColumnDefinitions = [new ColumnDefinition(GridLength.Star) { MaxWidth = 400 }], Children = { _find } };
        foreach (var button in (IEnumerable<Button>)[.. buttons, _previous, _next])
        {
            button.Margin = new Thickness(6, 0, 0, 0);
            row.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Auto));
            Grid.SetColumn(button, row.ColumnDefinitions.Count - 1);
            row.Children.Add(button);
        }

        _find.TextChanged += (_, _) =>
        {
            foreach (var button in buttons) button.IsVisible = Query.Length == 0;
        };
        DockPanel.SetDock(hint, Dock.Bottom);
        return new DockPanel
        {
            VerticalSpacing = 6, Margin = new Thickness(0, 0, 0, 8),
            Children = { hint, conditions is null ? row : new LogBar(conditions.Head, conditions.Fields, row) }
        };
    }

    // ------------------------------------------------------------ 찾기

    private void Search()
    {
        _matches.Clear();
        if (Query.Length > 0)
            for (var i = 0; i < _lines.Count; i++)
                if (IsMatch(Line(i)))
                    _matches.Add(i);

        // 지금 보는 곳에서 가까운 것부터 — 로그는 아래(최신)에서 위로, 보고서는 위에서 아래로
        var visible = VisibleLines().Select(line => line.Index).ToList();
        _match = _startAtEnd
            ? _matches.FindLastIndex(i => visible.Count == 0 || i <= visible.Max())
            : _matches.FindIndex(i => visible.Count == 0 || i >= visible.Min());
        if (_match < 0 && _matches.Count > 0) _match = 0;
        ShowMatch();
    }

    private string Line(int index) => _lines[index].ToString()!;

    private bool IsMatch(string line)
    {
        return line.Contains(Query, StringComparison.OrdinalIgnoreCase);
    }

    private void Step(int by)
    {
        if (_matches.Count == 0) return;

        _match = (_match + by + _matches.Count) % _matches.Count;
        ShowMatch();
    }

    private void ShowMatch()
    {
        ShowCount();
        if (_match >= 0) Reveal(_matches[_match]);
        Repaint();
    }

    private void ShowCount()
    {
        _count.Text = _matches.Count > 0 ? $"{_match + 1}/{_matches.Count}" : L.T("Tables_FindNone");
        _count.IsVisible = _previous.IsVisible = _next.IsVisible = Query.Length > 0;
        _previous.IsEnabled = _next.IsEnabled = _matches.Count > 0;
    }

    /// <summary>그 줄이 앞뒤 몇 줄과 함께 보이게 옮긴다. 줄을 바꾸지 않는 화면이면 찾은 글자까지 옆으로도.</summary>
    private void Reveal(int index)
    {
        _list.ScrollIntoView(index);
        if (_list.ContainerFromIndex(index) is not LogLine line || line.TranslatePoint(default, _scroll) is not { } at)
            return;

        var (x, y) = _scroll.Offset;
        var view = _scroll.Viewport;
        var margin = Math.Min(80, view.Height / 4);
        if (at.Y < margin) y -= margin - at.Y;
        else if (at.Y + line.Bounds.Height > view.Height - margin) y += at.Y + line.Bounds.Height - view.Height + margin;
        var found = line.TextLayout.HitTestTextPosition(Line(index).IndexOf(Query, StringComparison.OrdinalIgnoreCase)).X;
        if (found < x || found > x + view.Width - 60) x = Math.Max(0, found - 60);
        _scroll.Offset = new Vector(x, Math.Max(0, y));
    }

    private void OnFindKeyDown(object? sender, KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.Enter:
                // 처음 고른 쪽과 같은 방향으로 이어 찾는다. Shift 는 반대로
                Step(e.KeyModifiers.HasFlag(KeyModifiers.Shift) == _startAtEnd ? 1 : -1);
                break;
            case Key.Escape when Query.Length > 0:
                _find.Text = string.Empty;
                break;
            default:
                return;
        }

        e.Handled = true;
    }

    // ------------------------------------------------------------ 따라가기

    private void OnScrollChanged(object? sender, ScrollChangedEventArgs e)
    {
        // 줄이 늘어 범위만 커진 경우는 사용자가 움직인 것이 아니다 — 위치·창 크기가 바뀔 때만 다시 판단
        if (e.OffsetDelta.Y == 0 && e.ViewportDelta.Y == 0) return;

        // 처음 배치되거나(줄이 먼저 도착했다) 창 크기가 바뀐 것이면 따라가던 것을 잇는다
        if (e.ViewportDelta.Y != 0 && _startAtEnd && _followTail)
        {
            ScrollToTail();
            return;
        }

        _followTail = _scroll.Offset.Y + _scroll.Viewport.Height >= _scroll.Extent.Height - BottomSlack;
        _toEnd.IsVisible = _startAtEnd && !_followTail;
        if (e.OffsetDelta.Y < 0 && IsNearTop) NearTop?.Invoke();
    }

    private void OnLinesChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (e.Action != NotifyCollectionChangedAction.Add)
        {
            _anchor = _caret = default; // 고른 자리가 이제 없다
            _followTail = _startAtEnd;
            _toEnd.IsVisible = false;
            Search();
            return;
        }

        var (at, added) = (e.NewStartingIndex, e.NewItems!.Count);
        var older = at == 0 && _lines.Count > added;
        if (older) // 앞에 붙은 옛 줄 — 찾은 줄과 고른 자리를 그만큼 민다
        {
            for (var i = 0; i < _matches.Count; i++) _matches[i] += added;
            _anchor.Line += added;
            _caret.Line += added;
        }

        if (Query.Length > 0)
        {
            var found = Enumerable.Range(at, added).Where(i => IsMatch(Line(i))).ToList();
            _matches.InsertRange(older ? 0 : _matches.Count, found);
            if (_match < 0) _match = older ? found.Count - 1 : Math.Min(0, found.Count - 1);
            else if (older) _match += found.Count;
            ShowCount();
        }

        if (!older && _startAtEnd && _followTail) ScrollToTail();
    }

    /// <summary>배치가 끝난 뒤 맨 아래로 — 가상화 목록은 줄 높이를 어림하므로 한 번 더 맞춘다.</summary>
    private void ScrollToTail()
    {
        Dispatcher.UIThread.Post(() =>
        {
            _scroll.ScrollToEnd();
            Dispatcher.UIThread.Post(_scroll.ScrollToEnd, DispatcherPriority.Background);
        }, DispatcherPriority.Loaded);
    }

    // ------------------------------------------------------------ 선택·복사

    private ((int Line, int Char) From, (int Line, int Char) To) Selection =>
        _anchor.CompareTo(_caret) <= 0 ? (_anchor, _caret) : (_caret, _anchor);

    private void OnPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        // 손가락은 화면을 미는 데 쓴다 — 길게 누르면 메뉴로 한 줄을 복사한다
        if (e.Pointer.Type != PointerType.Mouse || !e.GetCurrentPoint(_list).Properties.IsLeftButtonPressed) return;

        _list.Focus();
        _caret = Hit(e);
        if (!e.KeyModifiers.HasFlag(KeyModifiers.Shift)) _anchor = _caret;
        _selecting = true;
        e.Pointer.Capture(_list);
        Repaint();
    }

    private void OnPointerMoved(object? sender, PointerEventArgs e)
    {
        if (!_selecting) return;

        // 화면 밖으로 끌면 그쪽으로 민다
        var y = e.GetPosition(_scroll).Y;
        if (y < 0) _scroll.Offset -= new Vector(0, Math.Min(_scroll.Offset.Y, 30));
        else if (y > _scroll.Viewport.Height) _scroll.Offset += new Vector(0, 30);
        _caret = Hit(e);
        Repaint();
    }

    /// <summary>포인터에 가장 가까운 줄과 글자 자리.</summary>
    private (int Line, int Char) Hit(PointerEventArgs e)
    {
        var line = VisibleLines().MinBy(l => Math.Abs(e.GetPosition(l).Y - l.Bounds.Height / 2));
        return line is null ? default : (line.Index, line.TextLayout.HitTestPoint(e.GetPosition(line)).TextPosition);
    }

    private string SelectedText()
    {
        var (from, to) = Selection;
        if (from == to || to.Line >= _lines.Count) return string.Empty;
        if (from.Line == to.Line) return Line(from.Line)[from.Char..to.Char];

        return string.Join(Environment.NewLine,
        [
            Line(from.Line)[from.Char..], .. _lines.Skip(from.Line + 1).Take(to.Line - from.Line - 1),
            Line(to.Line)[..to.Char]
        ]);
    }

    /// <summary>비밀 값(복구 코드) — 복사할 때 클립보드 기록에 남지 않게 한다.</summary>
    public bool IsSecret { get; init; }

    private Task CopyAsync(string text) => IsSecret ? ClipboardHelper.SetSecretAsync(text) : ClipboardHelper.SetTextAsync(text);

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.Handled || Application.Current?.PlatformSettings?.HotkeyConfiguration is not { } keys) return;

        if (IShortcutTarget.IsFind(e)) FocusFind();
        else if (keys.Copy.Any(key => key.Matches(e)) && SelectedText() is { Length: > 0 } text)
            _ = CopyAsync(text);
        else if (keys.SelectAll.Any(key => key.Matches(e)) && _lines.Count > 0)
            (_anchor, _caret) = (default, (_lines.Count - 1, Line(_lines.Count - 1).Length));
        else return;

        e.Handled = true;
        Repaint();
    }

    private void OnContextRequested(object? sender, ContextRequestedEventArgs e)
    {
        if (e.Source is not LogLine line) return;

        var selected = SelectedText();
        var copy = new MenuItem { Header = L.T(selected.Length > 0 ? "Common_Copy" : "Tables_CopyLine") };
        copy.Click += async (_, _) => await CopyAsync(selected.Length > 0 ? selected : line.Text ?? "");
        var copyAll = new MenuItem { Header = L.T("Task_LogCopyAll") };
        copyAll.Click += async (_, _) => await CopyAsync(Text);
        var menu = new MenuFlyout { Items = { copy, copyAll } };
        if (AddressAt(line, e) is { } address)
        {
            var copyAddress = new MenuItem { Header = L.T("Term_CopyLink") };
            copyAddress.Click += async (_, _) => await ClipboardHelper.SetTextAsync(address);
            var open = new MenuItem { Header = L.T("Tables_OpenAddress") };
            open.Click += async (_, _) => await WebLink.OpenAsync(new Uri(address));
            menu.Items.Add(new Separator());
            menu.Items.Add(copyAddress);
            menu.Items.Add(open);
        }

        menu.ShowAt(line, true);
        e.Handled = true;
    }

    /// <summary>누른 자리의 주소, 거기에 없으면 그 줄의 첫 주소.</summary>
    private static string? AddressAt(LogLine line, ContextRequestedEventArgs e)
    {
        var text = line.Text ?? string.Empty;
        var at = e.TryGetPosition(line, out var point) ? line.TextLayout.HitTestPoint(point).TextPosition : 0;
        return WebLink.Find(text).OrderBy(a => at < a.Start || at >= a.Start + a.Length).Select(a => text.Substring(a.Start, a.Length)).FirstOrDefault();
    }

    // ------------------------------------------------------------ 그리기

    private IEnumerable<LogLine> VisibleLines()
    {
        return _list.GetRealizedContainers().OfType<LogLine>().Where(line =>
            line.TranslatePoint(default, _scroll) is { } at && at.Y < _scroll.Viewport.Height && at.Y + line.Bounds.Height > 0);
    }

    private void Repaint()
    {
        foreach (var line in _list.GetRealizedContainers()) line.InvalidateVisual();
    }

    /// <summary>이 줄에서 칠할 곳 — 찾은 글자들, 그 위에 선택한 부분.</summary>
    private IEnumerable<(int Start, int Length, IBrush Brush)> Marks(int index, string text)
    {
        if (Query.Length > 0)
        {
            var brush = _match >= 0 && _matches[_match] == index ? CurrentMatchBrush : MatchBrush;
            for (var at = 0; (at = text.IndexOf(Query, at, StringComparison.OrdinalIgnoreCase)) >= 0; at += Query.Length)
                yield return (at, Query.Length, brush);
        }

        var (from, to) = Selection;
        if (index < from.Line || index > to.Line) yield break;

        var start = index == from.Line ? from.Char : 0;
        var end = index == to.Line ? to.Char : text.Length;
        if (end > start) yield return (start, end - start, SelectionBrush);
    }

    /// <summary>줄마다 <see cref="LogLine" /> 하나를 돌려쓰는 가상화 목록.</summary>
    private sealed class LineList(LogView owner) : ItemsControl
    {
        protected override Type StyleKeyOverride => typeof(ItemsControl);

        protected override bool NeedsContainerOverride(object? item, int index, out object? recycleKey)
        {
            recycleKey = DefaultRecycleKey;
            return true;
        }

        protected override Control CreateContainerForItemOverride(object? item, int index, object? recycleKey)
        {
            return new LogLine(owner.Marks);
        }

        protected override void PrepareContainerForItemOverride(Control container, object? item, int index)
        {
            var line = (LogLine)container;
            line.Index = index;
            line.Text = item?.ToString();
            if ((item as LogText)?.Color is { } color) line.Foreground = color;
            else line.ClearValue(TextBlock.ForegroundProperty);
        }

        protected override void ContainerIndexChangedOverride(Control container, int oldIndex, int newIndex)
        {
            base.ContainerIndexChangedOverride(container, oldIndex, newIndex);
            ((LogLine)container).Index = newIndex;
        }
    }
}

/// <summary>색이 있을 수 있는 한 줄 — 색은 보기만 하고, 찾기·복사·저장은 글자로 한다.</summary>
public sealed record LogText(string Text, IBrush? Color = null)
{
    public override string ToString() => Text;
}

/// <summary>로그 한 줄 — 찾은 글자와 선택한 부분을 글자 뒤에 칠한다.</summary>
public sealed class LogLine : TextBlock
{
    private readonly Func<int, string, IEnumerable<(int Start, int Length, IBrush Brush)>> _marks;

    public LogLine(Func<int, string, IEnumerable<(int Start, int Length, IBrush Brush)>> marks)
    {
        _marks = marks;
        FontFamily = AppFonts.MonoText;
        this[!FontSizeProperty] = TextScale.Font(12);
        TextWrapping = PlatformInfo.IsTouch ? TextWrapping.Wrap : TextWrapping.NoWrap;
        // 줄을 바꾸는 화면에서는 어디서 다음 줄이 시작하는지 보이게 조금 띄운다
        if (PlatformInfo.IsTouch) Padding = new Thickness(0, 0, 0, 5);
        Background = Brushes.Transparent; // 줄 사이나 짧은 줄의 옆을 눌러도 메뉴가 뜨게
        Cursor = new Cursor(StandardCursorType.Ibeam);
    }

    public int Index { get; set; }

    protected override Type StyleKeyOverride => typeof(TextBlock);

    protected override void RenderTextLayout(DrawingContext context, Point origin)
    {
        foreach (var (start, length, brush) in _marks(Index, Text ?? string.Empty))
        foreach (var rect in TextLayout.HitTestTextRange(start, length))
            context.FillRectangle(brush, rect.Translate(origin));
        base.RenderTextLayout(context, origin);
    }
}
