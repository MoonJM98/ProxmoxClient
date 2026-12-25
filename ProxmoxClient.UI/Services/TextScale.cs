using Avalonia;
using Avalonia.Controls;
using Avalonia.Data;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Styling;
using ProxmoxClient.Core.Settings;
using ProxmoxClient.UI.Platform;

namespace ProxmoxClient.UI.Services;

/// <summary>
///     글자 크기 배율 — 화면이 클수록 조금씩 키우고(태블릿·펼친 폴더블·큰 모니터), 설정의 배율과 기기의 글자 크기를 곱한다.
///     화면에서는 글자에 {DynamicResource Font13}, 글자와 함께 커져야 하는 폭·높이에 {DynamicResource Size88},
///     코드에서는 <see cref="Font" />·<see cref="Size" /> 를 건다 — 13·88 은 배율이 1일 때의 크기다.
///     걸 수 없는 것(표의 열, 직접 그리는 그래프)은 <see cref="Of" /> 로 구하고 <see cref="Watch" /> 로 따라간다.
/// </summary>
public static class TextScale
{
    /// <summary>아무리 키워도 이만큼만 — 더 크면 단추·표가 화면을 벗어난다.</summary>
    private const double Max = 1.8;

    /// <summary>손에 든 기기에서 읽을 만한 가장 작은 글자.</summary>
    private const double MinTouchFont = 12;

    /// <summary>테마가 쓰는 크기.</summary>
    private static readonly Dictionary<string, double> ThemeFonts = new()
    {
        ["ControlContentThemeFontSize"] = 14, ["ToolTipContentThemeFontSize"] = 12, ["TabbedPageTabItemHeaderFontSize"] = 12,
        ["TabItemHeaderFontSize"] = 24,
        ["CalendarFontSize"] = 20, ["CalendarDayButtonFontSize"] = 12
    };

    private static readonly Sizes Resources = new();
    private static double _screen = 1;

    /// <summary>지금 배율.</summary>
    public static double Current { get; private set; } = 1;

    public static event Action? Changed;

    /// <summary>설정에서 고른 배율(%).</summary>
    public static int UserPercent
    {
        get;
        set
        {
            field = value;
            Update();
        }
    } = AppSettings.DefaultTextPercent;

    /// <summary>기기 설정의 글자 크기(Android) — 1이 보통이다.</summary>
    public static double Device
    {
        get;
        set
        {
            field = value;
            Update();
        }
    } = 1;

    public static void Install(Application app, int userPercent)
    {
        app.Resources.MergedDictionaries.Add(Resources);
        UserPercent = userPercent;
    }

    /// <summary>글자가 놓일 화면의 크기(논리 px) — 터치 기기는 앱 창, PC 는 모니터.</summary>
    public static void Follow(Size screen)
    {
        var side = Math.Min(screen.Width, screen.Height);
        _screen = PlatformInfo.IsTouch
            ? side switch { < 600 => 1.08, < 720 => 1.15, _ => 1.2 }
            : side switch { < 1000 => 1, < 1300 => 1.08, < 2000 => 1.15, _ => 1.35 };
        Update();
    }

    /// <summary>배율을 곱한 크기 — 0.5px 단위.</summary>
    public static double Of(double size) => Math.Round(size * Current * 2) / 2;

    /// <summary>배율을 곱한 글자 크기.</summary>
    public static double FontOf(double size) => PlatformInfo.IsTouch ? Math.Max(MinTouchFont, Of(size)) : Of(size);

    /// <summary>코드로 만드는 글자에 거는 크기 — 배율이 바뀌면 따라 바뀐다.</summary>
    public static BindingBase Font(int size) => new DynamicResourceExtension($"Font{size}");

    /// <summary>코드로 만드는 컨트롤의 폭·높이에 거는 크기 — 배율이 바뀌면 따라 바뀐다.</summary>
    public static BindingBase Size(int size) => new DynamicResourceExtension($"Size{size}");

    /// <summary>표의 줄 높이.</summary>
    public static BindingBase RowHeight => new DynamicResourceExtension("RowHeight");

    /// <summary>입력 칸의 높이.</summary>
    public static BindingBase InputHeight => new DynamicResourceExtension("InputHeight");

    /// <summary>PC·태블릿에서만 칸의 폭을 정한다 — 휴대폰은 남은 폭을 채운다.</summary>
    public static T WidthOnPc<T>(this T input, int width) where T : Layoutable
    {
        if (PlatformInfo.IsDesktop) input[!Layoutable.WidthProperty] = Size(width);
        return input;
    }

    /// <summary>
    ///     화면에 붙을 때와 배율이 바뀔 때마다 <paramref name="resize" /> 를 부른다 — 인자는 앞에 부른 때와의 비율이고,
    ///     처음에는 배율이 1일 때의 크기에서 시작한다.
    /// </summary>
    public static void Watch(Control control, Action<double> resize)
    {
        var applied = 1.0;
        control.AttachedToVisualTree += (_, _) =>
        {
            Changed += Apply;
            Apply();
        };
        control.DetachedFromVisualTree += (_, _) => Changed -= Apply;

        void Apply()
        {
            var ratio = Current / applied;
            applied = Current;
            resize(ratio);
        }
    }

    /// <summary>글자를 따라 커지되, 터치 기기에서는 손가락으로 누를 만한 크기보다 작아지지 않는다.</summary>
    private static double Finger(double size, double least) => PlatformInfo.IsTouch ? Math.Max(least, Of(size)) : Of(size);

    private static void Update()
    {
        var scale = Math.Min(Max, _screen * Device * UserPercent / 100);
        if (Math.Abs(scale - Current) < 0.001) return;

        Current = scale;
        Resources.Refresh();
        Changed?.Invoke();
    }

    /// <summary>이름에 적힌 수(Font13 · Size88)에 지금 배율을 곱해 내준다.</summary>
    private sealed class Sizes : ResourceProvider
    {
        public override bool HasResources => true;

        /// <summary>쓰는 곳이 모두 다시 읽게 한다.</summary>
        public void Refresh() => RaiseResourcesChanged();

        public override bool TryGetResource(object key, ThemeVariant? theme, out object? value)
        {
            value = key switch
            {
                "RowHeight" => Finger(30, 40),
                "InputHeight" => Finger(28, 44),
                string name when ThemeFonts.TryGetValue(name, out var size) => FontOf(size),
                string name when Number(name, "Font") is { } size => FontOf(size),
                string name when Number(name, "Size") is { } size => Of(size),
                _ => null
            };
            return value is not null;
        }

        private static int? Number(string name, string prefix) =>
            name.StartsWith(prefix, StringComparison.Ordinal) && int.TryParse(name.AsSpan(prefix.Length), out var size) ? size : null;
    }
}
