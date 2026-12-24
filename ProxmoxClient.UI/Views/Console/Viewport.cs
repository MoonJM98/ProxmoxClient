using Avalonia;

namespace ProxmoxClient.UI.Views.Console;

/// <summary>
///     원격 화면을 보기 영역에 놓는 방법 — 화면 맞춤 배율 × 확대 배율, 그리고 이동(원격 화면 왼쪽 위가 보기 영역의 어디에
///     오는지). 확대·이동은 늘 원격 화면이 보기 영역을 벗어나 빈 곳이 생기지 않게 맞춘다.
/// </summary>
public enum ViewMode
{
    Fit,
    Fill,
    Actual,
    Custom
}

public sealed class Viewport
{
    public const double MaxZoom = 5;

    public Size View { get; private set; }

    public Size Remote { get; private set; }

    /// <summary>화면 맞춤 배율에 곱하는 확대 배율(1 = 전체가 보임).</summary>
    public double Zoom { get; private set; } = 1;

    /// <summary>보기 픽셀 / 원격 픽셀.</summary>
    public double Scale => FitScale * Zoom;

    public double FitScale => Remote.Width <= 0 || Remote.Height <= 0 || View.Width <= 0 || View.Height <= 0
        ? 1
        : Math.Min(View.Width / Remote.Width, View.Height / Remote.Height);

    /// <summary>원격 화면 (0,0) 이 놓이는 보기 좌표.</summary>
    public Point Offset { get; private set; }

    /// <summary>보기 위에 겹친 막대가 가린 여백 — 원격 화면은 줄이지 않고, 가린 만큼 더 밀 수 있게 한다.</summary>
    public Thickness Covered
    {
        get;
        set
        {
            field = value;
            Clamp();
        }
    }

    /// <summary>막대에 가려지지 않은 곳.</summary>
    public Rect Uncovered => new Rect(View).Deflate(Covered);

    public event Action? Changed;

    /// <summary>화면 픽셀 / 논리 단위(TopLevel.RenderScaling, 폰은 2.625 처럼 소수) — 1:1 은 원격 1픽셀 = 화면 1픽셀.</summary>
    public double PixelScale { get; set; } = 1;

    /// <summary>
    ///     보기·원격 크기가 정해지거나 바뀌었다. 원격 크기가 바뀌면(해상도 변경) 전체 맞춤으로, 보기만 바뀌면(화면 회전·키보드)
    ///     채우기·1:1 은 새 크기로 다시 맞추고, 직접 확대한 화면은 보던 가운데를 그대로 둔다.
    /// </summary>
    public void SetSizes(Size view, Size remote)
    {
        if (remote != Remote)
        {
            View = view;
            Remote = remote;
            Zoom = 1;
            Mode = ViewMode.Fit;
            Clamp();
            return;
        }

        if (view == View)
        {
            Clamp();
            return;
        }

        // 보던 가운데(원격 좌표)를 기억해 새 보기의 가운데에 둔다
        var anchor = new Point((View.Width / 2 - Offset.X) / Scale, (View.Height / 2 - Offset.Y) / Scale);
        View = view;
        if (Mode is ViewMode.Fill or ViewMode.Actual)
        {
            Offset = new Point(View.Width / 2 - anchor.X * Scale, View.Height / 2 - anchor.Y * Scale);
            SetMode(Mode);
            return;
        }

        Offset = new Point(View.Width / 2 - anchor.X * Scale, View.Height / 2 - anchor.Y * Scale);
        Clamp();
    }

    public Point ToRemote(Point view)
    {
        var x = (view.X - Offset.X) / Scale;
        var y = (view.Y - Offset.Y) / Scale;
        return new Point(Math.Clamp(x, 0, Math.Max(0, Remote.Width - 1)), Math.Clamp(y, 0, Math.Max(0, Remote.Height - 1)));
    }

    public Point ToView(Point remote)
    {
        return new Point(Offset.X + remote.X * Scale, Offset.Y + remote.Y * Scale);
    }

    /// <summary>보기 좌표 <paramref name="center" /> 를 고정점으로 확대·축소(화면 모드는 직접 확대로 바뀐다).</summary>
    public void ZoomAt(double factor, Point center)
    {
        if (Zoom < 1 && factor < 1) return; // 맞춤보다 작은 1:1 — 줄이는데 맞춤 크기로 커지지 않게

        var anchor = new Point((center.X - Offset.X) / Scale, (center.Y - Offset.Y) / Scale);
        Zoom = Math.Clamp(Zoom * factor, 1, MaxZoom);
        Mode = Zoom <= 1.01 ? ViewMode.Fit : ViewMode.Custom;
        Offset = new Point(center.X - anchor.X * Scale, center.Y - anchor.Y * Scale);
        Clamp();
    }

    public void PanBy(Vector delta)
    {
        Offset += delta;
        Clamp(panned: true);
    }

    public void Fit()
    {
        Zoom = 1;
        Mode = ViewMode.Fit;
        Clamp();
    }

    /// <summary>확대해 화면 일부만 보이는 상태 — 두 손가락 끌기가 원격 스크롤 대신 화면 이동이 된다.</summary>
    public bool IsZoomed => Zoom > 1.01;

    public ViewMode Mode { get; private set; } = ViewMode.Fit;

    /// <summary>
    ///     화면 모드 — 전체 맞춤(다 보임) · 채우기(빈 곳 없이 꽉 채우고 넘치는 쪽으로 이동) · 원본(원격 1픽셀 =
    ///     화면 물리 1픽셀, <see cref="PixelScale" /> 반영). 지금 보고 있는 가운데를 그대로 둔다.
    /// </summary>
    public void SetMode(ViewMode mode)
    {
        var center = new Point(View.Width / 2, View.Height / 2);
        var anchor = new Point((center.X - Offset.X) / Scale, (center.Y - Offset.Y) / Scale);
        var fit = FitScale;
        Zoom = mode switch
        {
            // 빈 곳 없이 화면을 꽉 채운다(가로·세로 중 큰 쪽 배율) — 세로 휴대폰의 가로 원격 화면은 높이를 채우고 옆으로 이동
            ViewMode.Fill when Remote.Width > 0 && Remote.Height > 0 =>
                Math.Clamp(Math.Max(View.Width / Remote.Width, View.Height / Remote.Height) / fit, 1, MaxZoom),
            ViewMode.Actual => Math.Min(1 / (fit * PixelScale), MaxZoom),
            _ => 1
        };
        Mode = mode;
        Offset = new Point(center.X - anchor.X * Scale, center.Y - anchor.Y * Scale);
        Clamp();
    }

    /// <summary>원격 좌표가 보이는 곳(가장자리 여유 포함)에 오도록 이동 — 마우스 모드에서 커서를 따라간다.</summary>
    public void EnsureVisible(Point remote, double margin = 40)
    {
        var at = ToView(remote);
        var inside = Inside(at, margin);
        if (inside != at) PanBy(inside - at);
    }

    /// <summary>보기 좌표를 보이는 곳(가장자리 여유 포함)으로 당긴 자리.</summary>
    public Point Inside(Point at, double margin)
    {
        var open = Uncovered;
        var (x, y) = (Math.Min(margin, open.Width / 2), Math.Min(margin, open.Height / 2));
        return new Point(Between(at.X, open.X + x, open.Right - x), Between(at.Y, open.Y + y, open.Bottom - y));
    }

    /// <summary>가장자리 <paramref name="zone" /> 안이면 그쪽 방향(-1~1, 가까울수록 크다) — 좁은 화면에서는 짧은 변의 1/4 까지만.</summary>
    public Vector EdgeDirection(Point at, double zone)
    {
        var open = Uncovered;
        zone = Math.Min(zone, Math.Min(open.Width, open.Height) / 4);
        return zone <= 0 ? default : new Vector(Push(at.X - open.X, open.Width), Push(at.Y - open.Y, open.Height));

        double Push(double pos, double size) =>
            pos < zone ? -Math.Min(1, (zone - pos) / zone) : pos > size - zone ? Math.Min(1, (pos - (size - zone)) / zone) : 0;
    }

    private void Clamp(bool panned = false)
    {
        var w = Remote.Width * Scale;
        var h = Remote.Height * Scale;
        var open = Uncovered;
        // 원격 화면이 보기보다 작으면 가운데(막대와 겹치면 비켜서), 크면 빈 곳이 생기지 않게. 막대 사이보다 크면 밀 수 있다
        var centered = h <= (panned ? open.Height : View.Height) + 0.5; // 맞춤의 h 는 반올림으로 보기보다 조금 클 수 있다
        Offset = new Point(Between(w <= View.Width ? (View.Width - w) / 2 : Offset.X, open.X, open.Right - w),
            Between(centered ? (View.Height - h) / 2 : Offset.Y, open.Y, open.Bottom - h));
        Changed?.Invoke();
    }

    /// <summary>두 끝 사이로 — 원격 화면이 막대 사이보다 크냐 작으냐에 따라 어느 끝이 앞인지가 바뀐다.</summary>
    private static double Between(double value, double a, double b) => Math.Max(Math.Min(a, b), Math.Min(value, Math.Max(a, b)));
}
