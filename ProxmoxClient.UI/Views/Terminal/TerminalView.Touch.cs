using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using ProxmoxClient.UI.Localization;
using ProxmoxClient.UI.Platform;
using ProxmoxClient.UI.Services;
using Cell = (long Row, int Col);
using CellRange = ((long Row, int Col) Start, (long Row, int Col) End);

namespace ProxmoxClient.UI.Views.Terminal;

/// <summary>
///     손가락 — 끌어 스크롤, 두 손가락 벌려 글자 크기, 탭하면 키보드(링크면 링크를 고른다). 길게 누르면 단어를 고르고 양 끝
///     손잡이·확대경·막대([복사] 등)가 나온다. 빈 곳을 길게 누르면 붙여넣기 막대만.
/// </summary>
public sealed partial class TerminalView
{
    private const double HandleRadius = 9;
    private const double HandleGrab = 30; // 손잡이를 잡았다고 보는 거리(손가락은 크다)
    private const double HandleStart = 6; // 손잡이를 잡은 채 이만큼은 움직여야 고친다 — 살짝 닿은 것으로는 바뀌지 않게
    private const double HandleRow = 12; // 위아래로 이만큼까지는 잡은 줄에 머문다(손잡이는 글 아래에 있다)
    private const double BarGap = 8;

    private readonly Dictionary<IPointer, Point> _touches = [];
    private Point _touchStart;
    private Cell _touchCell; // 처음 댄 칸 — 기다리는 사이 새 출력에 밀려 올라갈 수 있다
    private DateTime _touchStartTime;
    private bool _touchMoved;
    private bool _touchSelecting;
    private bool _touchHandles; // 손가락으로 만든 선택 — 양 끝에 손잡이를 그리고, 손잡이를 끌어 넓히거나 줄인다
    private double? _handleY; // 잡은 손잡이의 줄 가운데
    private double _pinchDistance;
    private double _pinchFont;

    /// <summary>막대를 놓는 층 — 글자 크기나 칸 수에 영향을 주지 않는다.</summary>
    private readonly Canvas _overlay = new();

    private Border? _bar;
    private Button _barCopy = null!, _barJoined = null!, _barAddress = null!, _barOpen = null!, _barPaste = null!, _barAll = null!;
    private Point? _menuAt; // 길게 누른 빈 곳

    private void PressTouch(IPointer pointer, Point pos)
    {
        var rolling = _fling is not null;
        _fling = null;
        _trail.Clear();
        _longPress.Stop();
        _touches[pointer] = pos;
        if (_touches.Count == 2)
        {
            var pts = _touches.Values.ToArray();
            _pinchDistance = Distance(pts[0], pts[1]);
            _pinchFont = _renderer.FontSize;
        }

        if (_touches.Count != 1) return;

        _scrollRemainder = 0;
        _touchStart = _dragPos = pos;
        _touchCell = CellAt(pos);
        _touchStartTime = DateTime.UtcNow;
        _touchMoved = rolling; // 굴러가는 화면을 멈추려고 댄 것은 탭이 아니다
        _menuAt = null;
        if (GrabScrollBar(pos, true)) return;

        _touchSelecting = GrabHandle(pos);
        if (!_touchSelecting && !rolling) _longPress.Start();
        Refresh();
    }

    private void MoveTouch(IPointer pointer, Point pos, ulong time)
    {
        _touches[pointer] = pos;
        if (_touches.Count >= 2)
        {
            var pts = _touches.Values.ToArray();
            if (_pinchDistance > 10) Zoom(_pinchFont * Distance(pts[0], pts[1]) / _pinchDistance);
            _touchMoved = true;
            return;
        }

        if (_barGrab is not null)
        {
            DragScrollBar(pos);
            return;
        }

        if (_touchSelecting)
        {
            if (_handleY is { } rowY)
            {
                if (!_touchMoved && Distance(pos, _touchStart) < HandleStart) return;

                _touchMoved = true;
                if (Math.Abs(pos.Y - _touchStart.Y) < HandleRow) pos = pos.WithY(rowY);
                else _handleY = null;
            }

            DragSelection(pos);
            return;
        }

        if (!_touchMoved && Distance(pos, _touchStart) < 10) return;

        _touchMoved = true;
        _longPress.Stop();
        _menuAt = null;
        _trail.Enqueue((time, pos.Y));
        ScrollWithFinger(pos.Y - _touchStart.Y, pos);
        _touchStart = pos;
        PlaceBar();
    }

    private void ReleaseTouch(IPointer pointer, Point pos, ulong time)
    {
        _longPress.Stop();
        _touches.Remove(pointer);
        if (_touches.Count > 0)
        {
            _touchStart = _touches.Values.First(); // 두 손가락 중 하나를 뗐다 — 남은 손가락은 그 자리에서부터
            return;
        }

        if (_barGrab is not null || _touchSelecting)
        {
            _barGrab = null;
            _touchSelecting = false;
            Refresh();
        }
        else if (_touchMoved)
        {
            Fling(time);
        }
        else if (_menuAt is null)
        {
            // 타이머가 늦었어도(바쁜 UI 스레드) 오래 눌렀으면 길게 누르기
            if (DateTime.UtcNow - _touchStartTime >= _longPress.Interval) PickTouched();
            else Tap(pos);
        }
    }

    /// <summary>탭 — 선택 해제, 키보드, (프로그램이 마우스를 받으면) 클릭. 링크면 키보드 대신 복사·열기 막대.</summary>
    private void Tap(Point pos)
    {
        TerminalBuffer.Link? link;
        lock (Buffer.Gate) link = Buffer.LinkAt(_touchCell); // 누르는 사이 글이 밀렸어도 처음 댄 링크
        if (link is null) ClearSelection();
        else PickTouched(link.Range); // 멈춰 둔 출력을 먼저 그리면 링크가 달아난다

        if (ProgramHasMouse(KeyModifiers.None))
        {
            var cell = ScreenCellAt(pos);
            ReportMouse(0, cell, false, KeyModifiers.None);
            ReportMouse(0, cell, true, KeyModifiers.None);
        }

        if (link is null) FocusInput();
    }

    private void OnLongPress()
    {
        _longPress.Stop();
        if (_touchMoved || _touches.Count != 1) return;

        PickTouched();
        _touchSelecting = HasSelection; // 누른 채 끌면 넓어진다
        _handleY = null;
        Refresh();
    }

    /// <summary>길게 누른 곳의 단어를 고른다. 빈 곳이면 붙여넣기 막대를 띄운다.</summary>
    private void PickTouched()
    {
        CellRange? word;
        lock (Buffer.Gate) word = Buffer.WordAt(_touchCell); // 고른 것을 먼저 풀면 멈춰 둔 출력이 그려져 글이 달아난다
        if (word is { } picked)
        {
            PickTouched(picked);
            return;
        }

        ClearSelection();
        _menuAt = _touchStart;
        Refresh();
    }

    private void PickTouched(CellRange range)
    {
        _unit = SelectUnit.Cell;
        _touchHandles = true;
        Select(range, range);
        ScrollBy((int)(CellAt(_touchStart).Row - _touchCell.Row)); // 밀려 올라간 글을 다시 손가락 아래로 — 이어서 끌 수 있게
    }

    // ------------------------------------------------------------ 손잡이·확대경

    /// <summary>선택 끝(시작이면 그 칸 왼쪽, 끝이면 오른쪽)의 화면 위치 — 칸 아래쪽. 화면 밖이면 null.</summary>
    private Point? EdgePoint(Cell cell, bool isEnd)
    {
        var top = Buffer.AbsoluteRow(0, Math.Min(ScrollOffset, Buffer.ScrollbackCount));
        var row = cell.Row - top;
        if (row < 0 || row >= Buffer.Rows) return null;

        var x = Pad.Left + (cell.Col + (isEnd ? 1 : 0)) * _renderer.CellWidth;
        return new Point(Math.Round(x), Pad.Top + (row + 1) * _renderer.CellHeight);
    }

    /// <summary>손잡이 동그라미 가운데 — 칸 아래, 아래에 자리가 없으면(맨 아랫줄) 칸 위로 뒤집는다.</summary>
    private Point KnobCenter(Point edge, bool isEnd)
    {
        var x = Math.Clamp(edge.X + (isEnd ? HandleRadius : -HandleRadius), HandleRadius,
            Math.Max(HandleRadius, _surface.Bounds.Width - HandleRadius)); // 화면 끝에서 잘리지 않게
        var below = edge.Y + HandleRadius * 2 <= _surface.Bounds.Height;
        return new Point(x, below ? edge.Y + HandleRadius : edge.Y - _renderer.CellHeight - HandleRadius);
    }

    /// <summary>손잡이 근처를 눌렀으면 반대쪽 끝을 고정하고 true.</summary>
    private bool GrabHandle(Point pos)
    {
        if (!_touchHandles || !HasSelection) return false;

        var (start, end) = Selected;
        lock (Buffer.Gate)
        {
            double To(Cell cell, bool isEnd) => EdgePoint(cell, isEnd) is { } p ? Distance(pos, KnobCenter(p, isEnd)) : double.MaxValue;
            var (toStart, toEnd) = (To(start, false), To(end, true));
            if (Math.Min(toStart, toEnd) > HandleGrab) return false;

            var (fixedEnd, moving) = toEnd <= toStart ? (start, end) : (end, start);
            _unit = SelectUnit.Cell;
            _from = (fixedEnd, fixedEnd);
            _to = (moving, moving);
            _handleY = EdgePoint(moving, false)!.Value.Y - _renderer.CellHeight / 2;
            return true;
        }
    }

    /// <summary>선택 양 끝 손잡이 — 끝 칸 아래의 세로 막대와 동그라미(Android 텍스트 선택처럼).</summary>
    private void DrawHandles(DrawingContext context)
    {
        if (!_touchHandles || !HasSelection) return;

        var (start, end) = Selected;
        var brush = _renderer.Brush(0x3B78FF);
        foreach (var (cell, isEnd) in new[] { (start, false), (end, true) })
        {
            if (EdgePoint(cell, isEnd) is not { } p) continue;

            context.FillRectangle(brush, new Rect(p.X - 1, p.Y - _renderer.CellHeight, 2, _renderer.CellHeight));
            var knob = KnobCenter(p, isEnd);
            context.DrawEllipse(brush, null, knob, HandleRadius, HandleRadius);
            // 막대에 붙은 쪽 모서리를 채워 물방울 모양으로
            var cornerY = knob.Y > p.Y ? p.Y : knob.Y;
            context.FillRectangle(brush, new Rect(isEnd ? p.X : p.X - HandleRadius, cornerY, HandleRadius, HandleRadius));
        }
    }

    /// <summary>
    ///     끄는 동안 손가락 위에 확대경 — 손가락에 가린 칸과 선택 끝을 1.6배로 보인다. 손가락 바로 위가 화면 위쪽 끝이면
    ///     손가락 아래에 둔다.
    /// </summary>
    private void DrawLoupe(DrawingContext context, int offset)
    {
        if (!_touchSelecting) return;

        const double zoom = 1.6;
        var r = _renderer;
        var bounds = _surface.Bounds;
        var w = Math.Min(bounds.Width - 16, Math.Round(r.CellWidth * 14 * zoom));
        var h = Math.Round(r.CellHeight * 2.2 * zoom);
        var x = Math.Clamp(_dragPos.X - w / 2, 8, Math.Max(8, bounds.Width - w - 8));
        var y = _dragPos.Y - 56 - h;
        if (y < 4) y = _dragPos.Y + 56;
        var frame = new Rect(x, y, w, h);

        // 확대할 곳: 손가락이 가리키는 칸의 가운데
        var (col, row) = ScreenCellAt(_dragPos);
        var focus = new Point(Pad.Left + (col + 0.5) * r.CellWidth, Pad.Top + (row + 0.5) * r.CellHeight);

        context.DrawRectangle(r.Brush(0x000000, 0x80), null, frame.Translate(new Vector(0, 2)).Inflate(1), 10, 10);
        using (context.PushClip(new RoundedRect(frame, 10)))
        {
            context.FillRectangle(r.Brush(r.ScreenBackground), frame);
            var matrix = Matrix.CreateTranslation(-focus.X, -focus.Y) * Matrix.CreateScale(zoom, zoom) *
                         Matrix.CreateTranslation(frame.Center.X, frame.Center.Y);
            using (context.PushTransform(matrix))
            {
                for (var i = Math.Max(0, row - 2); i <= Math.Min(Buffer.Rows - 1, row + 2); i++)
                    r.DrawLine(context, Buffer.GetVisibleLine(i, offset), Buffer.Columns,
                        new Point(Pad.Left, Pad.Top + i * r.CellHeight));
                DrawSelection(context, offset);
                // 지금 끄는 끝을 막대로
                var (start, end) = Selected;
                var isEnd = _to.End.CompareTo(_from!.Value.End) >= 0;
                if (EdgePoint(isEnd ? end : start, isEnd) is { } p)
                    context.FillRectangle(r.Brush(0x3B78FF), new Rect(p.X - 1, p.Y - r.CellHeight, 2, r.CellHeight));
            }
        }

        context.DrawRectangle(null, new Pen(r.Brush(0xFFFFFF, 0x60)), frame, 10, 10);
    }

    // ------------------------------------------------------------ 막대

    /// <summary>고른 곳 가까이에 뜨는 막대 — 링크면 [복사][주소 복사][열기], 폭에 맞춰 나뉜 줄이면 [복사][줄 이어서 복사], 아니면 [복사][붙여넣기].</summary>
    private Border BuildBar()
    {
        _barCopy = BarButton(L.T("TerminalWindow_02"), () => CopyPickedAsync(false));
        _barJoined = BarButton(L.T("Term_CopyJoined"), () => CopyPickedAsync(true));
        _barAddress = BarButton(L.T("Term_CopyLink"), () => SelectedLink is { } link ? CopyAddressAsync(link) : Task.CompletedTask);
        _barOpen = BarButton(L.T("GuestFiles_Open"), () => SelectedLink is { } link ? OpenLinkAsync(link) : Task.CompletedTask);
        _barPaste = BarButton(L.T("TerminalWindow_04"), () =>
        {
            ClearSelection();
            return PasteOrTellAsync();
        });
        _barAll = BarButton(L.T("Term_SelectAll"), () =>
        {
            _touchHandles = true;
            SelectAll();
            return Task.CompletedTask;
        });
        return Floating(new StackPanel
        {
            Orientation = Orientation.Horizontal, Children = { _barCopy, _barJoined, _barAddress, _barOpen, _barPaste, _barAll }
        });
    }

    private async Task CopyPickedAsync(bool joined)
    {
        if (await CopyAsync(joined)) ClipboardHelper.TellCopied(L.T("TerminalWindow_M03"));
    }

    /// <summary>터미널 위에 뜨는 막대의 테두리.</summary>
    private static Border Floating(Control content)
    {
        var bar = new Border
        {
            CornerRadius = new CornerRadius(10), BorderThickness = new Thickness(1), BoxShadow = BoxShadows.Parse("0 3 12 0 #A0000000"),
            Child = content
        };
        bar.Bind(Border.BackgroundProperty, bar.GetResourceObservable("BrushControl"));
        bar.Bind(Border.BorderBrushProperty, bar.GetResourceObservable("BrushBorder"));
        return bar;
    }

    private static Button BarButton(string text, Func<Task> run)
    {
        var button = new Button
        {
            Content = text, Classes = { "icon" }, Padding = new Thickness(14, 0), CornerRadius = new CornerRadius(10),
            MinHeight = PlatformInfo.IsTouch ? 44 : 32, Focusable = false
        };
        button.Click += async (_, _) => await run();
        return button;
    }

    /// <summary>막대를 고른 글(또는 길게 누른 곳) 위에, 자리가 없으면 아래에 놓는다. 손잡이를 가리지 않는다.</summary>
    private void PlaceBar()
    {
        var target = BarTarget();
        if (_bar is not null) _bar.IsVisible = target is not null;
        if (target is not { } near) return;

        if (_bar is null) _overlay.Children.Add(_bar = BuildBar());
        var (link, several) = (SelectedLink, HasSeveralLines);
        _barCopy.IsVisible = HasSelection;
        _barJoined.IsVisible = HasBrokenLines && link is null;
        _barAddress.IsVisible = link?.IsHidden == true;
        _barOpen.IsVisible = link is not null;
        _barPaste.IsVisible = link is null && !several && DropPlace?.Invoke() is not null; // 연결돼 있을 때만
        _barAll.IsVisible = link is null;
        _bar.Measure(Size.Infinity);
        var (size, view) = (_bar.DesiredSize, _surface.Bounds.Size);
        var y = near.Top - BarGap - size.Height;
        if (y < 0) y = near.Bottom + BarGap;
        if (y + size.Height > view.Height) y = (view.Height - size.Height) / 2;
        Canvas.SetTop(_bar, y);
        Canvas.SetLeft(_bar, Math.Clamp(near.Center.X - size.Width / 2, 4, Math.Max(4, view.Width - size.Width - 4)));
    }

    /// <summary>고른 글이나 길게 누른 곳에 막대가 떠 있다.</summary>
    public bool HasBar => HasSelection || _menuAt is not null;

    /// <summary>막대가 피할 자리 — 고른 글과 손잡이, 또는 길게 누른 손가락. 띄우지 않을 때는 null.</summary>
    private Rect? BarTarget()
    {
        if (_menuAt is { } finger) return new Rect(finger.X, finger.Y - 20, 0, 40);
        if (!_touchHandles || !HasSelection || _touchSelecting) return null;

        lock (Buffer.Gate)
        {
            var (start, end) = Selected;
            var rows = CellRects((start, end), ScrollOffset).ToList();
            if (rows.Count == 0) return null;

            var area = rows.Aggregate((a, b) => a.Union(b));
            foreach (var (cell, isEnd) in new[] { (start, false), (end, true) })
                if (EdgePoint(cell, isEnd) is { } p)
                    area = area.Union(new Rect(KnobCenter(p, isEnd), default(Size)).Inflate(HandleRadius));
            return area;
        }
    }
}
