using Avalonia;
using Avalonia.Controls;
using Avalonia.Data;
using Avalonia.Markup.Xaml.MarkupExtensions;
using ProxmoxClient.Core.Settings;
using ProxmoxClient.UI.Platform;

namespace ProxmoxClient.UI.Services;

/// <summary>
///     글자 크기 배율 — 화면이 클수록 조금씩 키우고(태블릿·펼친 폴더블·큰 모니터), 설정의 배율과 기기의 글자 크기를 곱한다.
///     화면에서는 {DynamicResource Font13}, 코드에서는 [!TextBlock.FontSizeProperty] = TextScale.Font(13) —
///     13 은 배율이 1일 때의 크기다. 글자와 함께 커져야 하는 폭·높이는 <see cref="Of" /> 로 구한다.
/// </summary>
public static class TextScale
{
    /// <summary>아무리 키워도 이만큼만 — 더 크면 단추·표가 화면을 벗어난다.</summary>
    private const double Max = 1.8;

    private static readonly int[] Fonts = [10, 11, 12, 13, 14, 15, 16, 17, 18, 19, 20, 22, 24];

    /// <summary>테마가 쓰는 크기.</summary>
    private static readonly (string Key, double Size)[] ThemeFonts =
    [
        ("ControlContentThemeFontSize", 14), ("ToolTipContentThemeFontSize", 12), ("TabbedPageTabItemHeaderFontSize", 12),
        ("CalendarFontSize", 20), ("CalendarDayButtonFontSize", 12)
    ];

    private static ResourceDictionary? _resources;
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
        app.Resources.MergedDictionaries.Add(_resources = Sizes());
        UserPercent = userPercent;
    }

    /// <summary>글자가 놓일 화면의 크기(논리 px) — 터치 기기는 앱 창, PC 는 모니터.</summary>
    public static void Follow(Size screen)
    {
        var side = Math.Min(screen.Width, screen.Height);
        _screen = PlatformInfo.IsTouch
            ? side switch { < 600 => 1.08, < 720 => 1.15, _ => 1.2 }
            : side switch { < 1300 => 1, < 2000 => 1.15, _ => 1.35 };
        Update();
    }

    /// <summary>배율을 곱한 크기 — 0.5px 단위.</summary>
    public static double Of(double size) => Math.Round(size * Current * 2) / 2;

    /// <summary>코드로 만드는 글자에 거는 크기 — 배율이 바뀌면 따라 바뀐다.</summary>
    public static BindingBase Font(int size) => new DynamicResourceExtension($"Font{size}");

    private static void Update()
    {
        var scale = Math.Min(Max, _screen * Device * UserPercent / 100);
        if (_resources is null || Math.Abs(scale - Current) < 0.001) return;

        Current = scale;
        // 하나씩 바꾸면 그때마다 화면 전체가 다시 읽으므로 한 번에 바꿔 끼운다
        var all = Application.Current!.Resources.MergedDictionaries;
        var at = all.IndexOf(_resources);
        all[at] = _resources = Sizes();
        Changed?.Invoke();
    }

    private static ResourceDictionary Sizes()
    {
        var sizes = new ResourceDictionary();
        foreach (var size in Fonts) sizes[$"Font{size}"] = Of(size);
        foreach (var (key, size) in ThemeFonts) sizes[key] = Of(size);
        return sizes;
    }
}
