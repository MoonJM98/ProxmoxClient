using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Shapes;
using Avalonia.Headless;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.TextFormatting;
using Avalonia.VisualTree;
using ProxmoxClient.Core.Settings;
using ProxmoxClient.UI.Platform;
using ProxmoxClient.UI.Services;
using ProxmoxClient.UI.Views.Guest.Tabs;
using ProxmoxClient.UI.Views.Shared;

namespace UiSnapshot.Checks;

/// <summary>지금 보이는 화면에서 글자 크기·대비와 폭이 규칙에 어긋난 것 — <c>AUDIT=1</c> 이면 저장하는 화면마다 적는다.</summary>
public static class DisplayAudit
{
    private static double WideButton => 240 * TextScale.Current;

    /// <summary>PC 는 칸이 하나인 화면의 폭(배치가 1px 올림한다), 휴대폰은 본문 폭까지 채운다.</summary>
    private static double WideInput => PlatformInfo.IsDesktop ? 520 * TextScale.Current + 1 : 720;

    public static IEnumerable<string> All(Window window) =>
        [.. TooWide(window).Select(x => $"넓음 | {x}"), .. TooSmall(window).Select(x => $"작은 글자 | {x}"), .. LowContrast(window).Select(x => $"대비 | {x}")];

    /// <summary>글 폭의 세 배가 넘고 240px(배율이 1일 때)보다 넓은 단추, 지나치게 넓은 한 줄 입력 칸.</summary>
    public static IEnumerable<string> TooWide(Window window)
    {
        foreach (var control in Shown<Control>(window))
        {
            var width = control.Bounds.Width;
            switch (control)
            {
                // 글이 왼쪽에서 시작하는 단추는 목록의 줄이다 — 줄 어디를 눌러도 되게 넓다
                case Button { HorizontalContentAlignment: HorizontalAlignment.Center } button when width > WideButton:
                    var isMain = button.Classes.Contains("wide") && width <= 400; // 휴대폰의 주 단추
                    var isLastRow = button.FindAncestorOfType<RowDetailSheet>() is not null; // 작업 시트의 [닫기]는 위의 작업 줄과 폭을 맞춘다
                    if (!isMain && !isLastRow && width > ContentWidth(button) * 3) yield return $"단추 '{Screen.LabelOf(button)}' {width:0}px (글 {ContentWidth(button):0}px)";
                    break;
                // 모니터의 명령 줄은 터미널처럼 출력과 같은 폭이다
                case ComboBox or NumericUpDown or TextBox { AcceptsReturn: false } when width > WideInput && control.TemplatedParent is null &&
                                                                                        control.FindAncestorOfType<MonitorTab>() is null:
                    yield return $"입력 {control.GetType().Name} {width:0}px '{(control as TextBox)?.PlaceholderText}'";
                    break;
            }
        }
    }

    /// <summary>손가락 화면에서 12px 보다 작은 글.</summary>
    public static IEnumerable<string> TooSmall(Window window) =>
        PlatformInfo.IsTouch ? Shown<TextBlock>(window).Where(t => t.FontSize < 12 && !string.IsNullOrEmpty(TextOf(t))).Select(t => $"{t.FontSize}px '{TextOf(t)}'") : [];

    /// <summary>말줄임도 없이 끊긴 단추 글자.</summary>
    public static IEnumerable<string> CutLabels(Window window) =>
        Shown<Button>(window).SelectMany(b => b.GetVisualDescendants().OfType<TextBlock>())
            .Where(t => t.IsEffectivelyVisible && t.TextLayout.TextLines.Any(line => !line.HasCollapsed && line.WidthIncludingTrailingWhitespace > t.Bounds.Width + 1))
            .Select(t => $"'{TextOf(t)}' {t.TextLayout.WidthIncludingTrailingWhitespace - t.Bounds.Width:0}px");

    /// <summary>글자 크기 설정을 바꿔도 그대로인 글.</summary>
    public static IReadOnlyList<string> NotScaled(Window window, Action<int> pump)
    {
        var percent = TextScale.UserPercent;
        var before = Shown<TextBlock>(window).Where(t => !string.IsNullOrWhiteSpace(TextOf(t))).Select(t => (Text: t, t.FontSize)).ToList();
        TextScale.UserPercent = percent == AppSettings.MaxTextPercent ? AppSettings.DefaultTextPercent : AppSettings.MaxTextPercent;
        pump(200);
        var same = before.Where(x => x.Text.IsAttachedToVisualTree() && x.Text.FontSize == x.FontSize).Select(x => $"{x.FontSize}px '{TextOf(x.Text)}'").ToList();
        TextScale.UserPercent = percent;
        pump(200);
        return same;
    }

    /// <summary>바탕과의 대비가 4.5:1 이 안 되는 글(꺼진 것은 빼고).</summary>
    public static IEnumerable<string> LowContrast(Window window)
    {
        using var frame = window.CaptureRenderedFrame()!;
        foreach (var text in Shown<TextBlock>(window).Where(t => t.IsEffectivelyEnabled && !string.IsNullOrWhiteSpace(TextOf(t))))
        {
            if (text.Foreground is not ISolidColorBrush brush || VisibleRect(text) is not { Width: > 4, Height: > 4 } rect) continue;

            var back = Background(frame, rect);
            var opacity = text.GetSelfAndVisualAncestors().Aggregate(brush.Color.A / 255d * brush.Opacity, (all, v) => all * v.Opacity);
            if (opacity < 0.1) continue; // 숨긴 것
            var ratio = Contrast(Blend(brush.Color, back, opacity), back);
            if (ratio < 4.5) yield return $"{ratio:0.0} {Blend(brush.Color, back, opacity)} / {back} '{TextOf(text)}'";
        }
    }

    public static double Contrast(Color a, Color b)
    {
        var (light, dark) = (Math.Max(Luminance(a), Luminance(b)), Math.Min(Luminance(a), Luminance(b)));
        return (light + 0.05) / (dark + 0.05);
    }

    private static double Luminance(Color color)
    {
        static double Linear(byte value) => value / 255d is var x && x <= 0.03928 ? x / 12.92 : Math.Pow((x + 0.055) / 1.055, 2.4);
        return 0.2126 * Linear(color.R) + 0.7152 * Linear(color.G) + 0.0722 * Linear(color.B);
    }

    private static Color Blend(Color top, Color back, double opacity)
    {
        byte Mix(byte a, byte b) => (byte)Math.Round(a * opacity + b * (1 - opacity));
        return Color.FromRgb(Mix(top.R, back.R), Mix(top.G, back.G), Mix(top.B, back.B));
    }

    /// <summary>찍은 화면에서 그 자리에 가장 많은 색.</summary>
    internal static Color Background(Avalonia.Media.Imaging.WriteableBitmap frame, Rect rect)
    {
        using var pixels = frame.Lock();
        var counts = new Dictionary<uint, int>();
        for (var y = (int)rect.Top; y < Math.Min(rect.Bottom, pixels.Size.Height); y++)
        for (var x = (int)rect.Left; x < Math.Min(rect.Right, pixels.Size.Width); x++)
        {
            var pixel = (uint)System.Runtime.InteropServices.Marshal.ReadInt32(pixels.Address, y * pixels.RowBytes + x * 4);
            counts[pixel] = counts.GetValueOrDefault(pixel) + 1;
        }

        var most = counts.MaxBy(pair => pair.Value).Key;
        var (first, second, third) = ((byte)most, (byte)(most >> 8), (byte)(most >> 16));
        return pixels.Format == Avalonia.Platform.PixelFormat.Bgra8888 ? Color.FromRgb(third, second, first) : Color.FromRgb(first, second, third);
    }

    private static string? TextOf(TextBlock text) => text.Text ?? text.Inlines?.Text;

    /// <summary>단추 안의 글과 아이콘 폭의 합.</summary>
    private static double ContentWidth(Button button)
    {
        var parts = button.GetVisualDescendants().OfType<Control>().Where(v => v.IsEffectivelyVisible).ToList();
        return parts.OfType<TextBlock>().Sum(t => t.TextLayout.WidthIncludingTrailingWhitespace) + parts.OfType<Shape>().Sum(s => s.Bounds.Width) +
               parts.OfType<ContentPresenter>().Where(p => p is { Content: string, Child: null })
                   .Sum(p => new TextLayout((string)p.Content!, new Typeface(p.FontFamily, p.FontStyle, p.FontWeight), p.FontSize, null).Width);
    }

    /// <summary>화면에 보이는 것 — 창이 떠 있으면 그 안의 것만(뒤는 어둡게 가려진다).</summary>
    private static IEnumerable<T> Shown<T>(Window window) where T : Control
    {
        var dialogs = AppServices.Dialogs;
        Visual root = dialogs.IsDialogOpen ? window.GetVisualDescendants().First(v => v is Border { Name: "DialogCard" }) : dialogs.Sheet ?? (Visual)window;
        return root.GetVisualDescendants().OfType<T>().Where(c => c.IsEffectivelyVisible && VisibleRect(c) is not null);
    }

    /// <summary>스크롤로 가려진 데를 뺀, 창에서 보이는 자리.</summary>
    public static Rect? VisibleRect(Visual visual)
    {
        if (visual.GetTransformedBounds() is not { } bounds) return null;

        var rect = bounds.Bounds.TransformToAABB(bounds.Transform).Intersect(bounds.Clip);
        return rect is { Width: > 0, Height: > 0 } ? rect : null;
    }
}
