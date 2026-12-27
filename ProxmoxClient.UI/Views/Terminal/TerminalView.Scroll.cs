using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using ProxmoxClient.UI.Localization;
using ProxmoxClient.UI.Platform;
using ProxmoxClient.UI.Views.Controls;
using ProxmoxClient.UI.Views.Shared;

namespace ProxmoxClient.UI.Views.Terminal;

/// <summary>지난 출력 보기 — 휠, 손가락(놓은 뒤에도 굴러간다), 끌 수 있는 스크롤 막대, [맨 아래로].</summary>
public sealed partial class TerminalView
{
    /// <summary>PC 스크롤 막대의 폭 — 이 안을 누르면 잡힌다.</summary>
    private const double BarWidth = 14;

    /// <summary>손가락으로 잡을 때 막대 둘레의 여유.</summary>
    private const double BarSlack = 12;

    /// <summary>손가락을 놓은 뒤 속도가 줄어드는 빠르기(ms) — 클수록 오래 굴러간다.</summary>
    private const double FlingMs = 500;

    /// <summary>이보다 느리면 멈춘다(px/ms).</summary>
    private const double FlingStop = 0.08;

    /// <summary>놓기 직전 이만큼의 움직임으로 속도를 잰다(ms).</summary>
    private const int FlingSample = 100;

    private readonly Button _toBottom;
    private readonly Queue<(ulong Time, double Y)> _trail = new();
    private double _scrollRemainder;
    private object? _fling; // 굴러가는 중 — 비거나 다른 것으로 바뀌면 멈춘다
    private double? _barGrab; // 스크롤 막대를 잡고 있다 — 손잡이 위쪽 끝에서 잡은 곳까지
    private bool _overBar;
    private long _cursorRow;
    private bool _newOutput;
    private bool _wasAlternate;

    /// <summary>스크롤 막대의 손잡이. 지난 출력이 없거나, 손가락 화면에서 맨 아래를 보고 있으면 null.</summary>
    public Rect? ScrollThumb
    {
        get
        {
            var past = Buffer.IsAlternateScreen ? 0 : Buffer.ScrollbackCount;
            if (past == 0 || PlatformInfo.IsTouch && ScrollOffset == 0 && _barGrab is null) return null;

            var width = PlatformInfo.IsTouch ? 28 : BarWidth;
            var height = Math.Max(PlatformInfo.IsTouch ? 48 : 28, Bounds.Height * Buffer.Rows / (past + Buffer.Rows));
            return new Rect(Bounds.Width - width, (Bounds.Height - height) * (1 - (double)ScrollOffset / past), width, height);
        }
    }

    /// <summary>지난 출력은 여기서 굴리지 않는다 — 프로그램이 휠이나 방향키를 받아 스스로 한다.</summary>
    private bool ProgramScrolls => Buffer.IsAlternateScreen || Tracking != MouseTracking.None;

    private Button BuildToBottom()
    {
        var button = new Button
        {
            HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom,
            Margin = new Thickness(0, 0, PlatformInfo.IsTouch ? 44 : 24, 12), Padding = new Thickness(12, 4),
            IsVisible = false, Focusable = false
        };
        IconAssist.SetIcon(button, RowDetailSheet.Icon("IconArrowDown"));
        button.Click += (_, _) =>
        {
            _fling = null;
            if (_held is not null) ClearSelection();
            ScrollTo(0);
        };
        return button;
    }

    /// <summary>위로 올려 보거나 고르느라 멈춘 동안 [맨 아래로] — 그사이 새 출력이 왔으면 눈에 띄게.</summary>
    private void UpdateToBottom()
    {
        var held = HasSelection && _held is { Length: > 0 }; // 손가락을 대고 있을 뿐이면 떼는 대로 그린다
        _toBottom.IsVisible = ScrollOffset > 0 || held;
        _newOutput = held || _newOutput && ScrollOffset > 0;
        _toBottom.Content = L.T(_newOutput ? "Term_NewOutput" : "Tables_LogToEnd");
        _toBottom.Classes.Set("accent", _newOutput);
    }

    private void ScrollBy(int lines) => ScrollTo(ScrollOffset + lines);

    private void ScrollTo(int offset)
    {
        offset = Buffer.IsAlternateScreen ? 0 : Math.Clamp(offset, 0, Buffer.ScrollbackCount);
        if (offset == ScrollOffset) return;

        ScrollOffset = offset;
        Refresh();
    }

    /// <summary>
    ///     새 출력을 반영한다 — 위로 올려 보거나 고르는 동안은 새 줄만큼 따라 올려 같은 내용을 보인다.
    ///     <see cref="TerminalBuffer.Gate" /> 안에서 부른다.
    /// </summary>
    private void FollowOutput()
    {
        var scrolled = Buffer.ScrolledLines - _seenScrolled;
        _seenScrolled = Buffer.ScrolledLines;
        if (ScrollOffset > 0 || _selecting || _touchHandles)
            ScrollOffset = (int)Math.Clamp(ScrollOffset + scrolled, 0, Buffer.ScrollbackCount);
        if (Buffer.IsAlternateScreen) ScrollOffset = 0;

        var row = Buffer.AbsoluteRow(Buffer.CursorY, 0);
        _newOutput |= row > _cursorRow;
        _cursorRow = row;

        // 다른 화면으로 바뀌었다(vim 을 열고 닫음) — 고른 글은 거기 없다
        if (_wasAlternate == Buffer.IsAlternateScreen) return;

        _wasAlternate = !_wasAlternate;
        ClearSelection();
    }

    // ------------------------------------------------------------ 휠

    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        base.OnPointerWheelChanged(e);
        e.Handled = true;

        if (e.KeyModifiers == KeyModifiers.Control)
        {
            _wheelY += e.Delta.Y;
            var steps = (int)Math.Truncate(_wheelY);
            _wheelY -= steps;
            if (steps != 0) Zoom(TerminalFontSize + steps);
            return;
        }

        if (ProgramScrolls) ClearSelection(); // 고른 글은 프로그램이 굴리면 달아난다
        if (ProgramHasMouse(e.KeyModifiers))
        {
            // 한 칸(노치)에 보고 하나. 터치패드의 잘게 나뉜 값은 모아서 한 칸이 되면 보낸다
            _wheelY += e.Delta.Y;
            _wheelX += e.Delta.X;
            var notchesY = (int)Math.Truncate(_wheelY);
            var notchesX = (int)Math.Truncate(_wheelX);
            _wheelY -= notchesY;
            _wheelX -= notchesX;
            var cell = ScreenCellAt(e.GetPosition(this));
            for (var i = 0; i < Math.Abs(notchesY); i++) ReportMouse(notchesY > 0 ? 64 : 65, cell, false, e.KeyModifiers);
            for (var i = 0; i < Math.Abs(notchesX); i++) ReportMouse(notchesX > 0 ? 66 : 67, cell, false, e.KeyModifiers);
            return;
        }

        // 화면 스크롤 — 한 칸에 3줄
        _wheelLines += e.Delta.Y * 3;
        var lines = (int)Math.Truncate(_wheelLines);
        _wheelLines -= lines;
        if (lines == 0) return;

        if (Buffer.IsAlternateScreen) SendScrollArrows(lines);
        else ScrollBy(lines);
    }

    /// <summary>대체 화면(less·vim 등)은 스크롤백이 없다 — 방향키로 보낸다(xterm alternateScroll, ?1007 로 끌 수 있다).</summary>
    private void SendScrollArrows(int lines)
    {
        if (!Buffer.AlternateScroll) return;

        var text = EncodeKey(lines > 0 ? Key.Up : Key.Down, KeyModifiers.None)!;
        Input?.Invoke(string.Concat(Enumerable.Repeat(text, Math.Abs(lines))));
    }

    // ------------------------------------------------------------ 손가락

    /// <summary>움직인 거리를 줄 수로 — 한 줄이 안 되는 나머지는 모아 둔다.</summary>
    private int LinesIn(double dy)
    {
        _scrollRemainder += dy / _renderer.CellHeight;
        var lines = (int)_scrollRemainder;
        _scrollRemainder -= lines;
        return lines;
    }

    /// <summary>손가락이 움직인 만큼 스크롤한다.</summary>
    private void ScrollWithFinger(double dy, Point pos)
    {
        var lines = LinesIn(dy);
        if (lines == 0) return;

        if (ProgramScrolls) ClearSelection(); // 고른 글은 프로그램이 굴리면 달아난다
        // 프로그램이 마우스를 받는다(Claude Code 전체 화면·htop·mc) — 휠로 보내 그 프로그램이 스크롤하게
        if (ProgramHasMouse(KeyModifiers.None))
            for (var i = 0; i < Math.Abs(lines); i++) ReportMouse(lines > 0 ? 64 : 65, ScreenCellAt(pos), false, KeyModifiers.None);
        else if (Buffer.IsAlternateScreen) SendScrollArrows(lines);
        else ScrollBy(lines);
    }

    /// <summary>손가락을 놓은 뒤에도 그 속도로 굴러가다 멈춘다.</summary>
    private async void Fling(ulong now)
    {
        while (_trail.TryPeek(out var old) && now - old.Time > FlingSample) _trail.Dequeue();
        if (_trail.Count < 2) return;

        var (first, last) = (_trail.Peek(), _trail.Last());
        var speed = (last.Y - first.Y) / Math.Max(1, last.Time - first.Time);
        var fling = _fling = new object();
        var clock = Stopwatch.StartNew();
        while (Math.Abs(speed) > FlingStop && !ProgramScrolls)
        {
            await Task.Delay(16);
            if (_fling != fling) return;

            var elapsed = clock.Elapsed.TotalMilliseconds;
            clock.Restart();
            speed *= Math.Exp(-elapsed / FlingMs);
            ScrollBy(LinesIn(speed * elapsed));
            if (ScrollOffset == (speed > 0 ? Buffer.ScrollbackCount : 0)) break;
        }

        _fling = null;
    }

    // ------------------------------------------------------------ 스크롤 막대

    /// <summary>스크롤 막대를 눌렀으면 잡는다. 마우스로 손잡이 밖을 누르면 손잡이가 그리로 온다 — 손가락은 손잡이만.</summary>
    private bool GrabScrollBar(Point pos, bool touch)
    {
        if (ScrollThumb is not { } thumb) return false;

        var area = touch ? thumb.Inflate(BarSlack) : thumb;
        var onThumb = pos.Y >= area.Top && pos.Y <= area.Bottom;
        if (pos.X < area.Left || touch && !onThumb) return false;

        _barGrab = onThumb ? pos.Y - thumb.Top : thumb.Height / 2;
        DragScrollBar(pos);
        _surface.InvalidateVisual();
        return true;
    }

    private void DragScrollBar(Point pos)
    {
        if (ScrollThumb is not { } thumb) return;

        var room = Math.Max(1, Bounds.Height - thumb.Height);
        ScrollTo((int)Math.Round(Buffer.ScrollbackCount * (1 - (pos.Y - _barGrab!.Value) / room)));
    }

    private void DrawScrollBar(DrawingContext context)
    {
        if (ScrollThumb is not { } thumb) return;

        var active = _overBar || _barGrab is not null;
        var width = active ? 8 : 5;
        context.DrawRectangle(_renderer.Brush(0xFFFFFF, (byte)(active ? 0xB0 : 0x60)), null,
            new Rect(Bounds.Width - width - 3, thumb.Top, width, thumb.Height), width / 2.0, width / 2.0);
    }
}
