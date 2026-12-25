using Avalonia;
using Avalonia.Controls;

namespace ProxmoxClient.UI.Views.Main;

/// <summary>사용률 막대와 값 — 80% 부터 노랑, 90% 부터 빨강. 사용률을 모르면(<see cref="UsageBar.Percent" /> 가 null) 값만 보인다.</summary>
public partial class UsageMeter : UserControl
{
    public static readonly StyledProperty<UsageBar> BarProperty =
        AvaloniaProperty.Register<UsageMeter, UsageBar>(nameof(Bar), UsageBar.Empty);

    public static readonly StyledProperty<double> TextWidthProperty =
        AvaloniaProperty.Register<UsageMeter, double>(nameof(TextWidth), double.NaN);

    public static readonly StyledProperty<bool> ShowTextProperty =
        AvaloniaProperty.Register<UsageMeter, bool>(nameof(ShowText), true);

    public UsageMeter()
    {
        InitializeComponent();
    }

    public UsageBar Bar
    {
        get => GetValue(BarProperty);
        set => SetValue(BarProperty, value);
    }

    public double TextWidth
    {
        get => GetValue(TextWidthProperty);
        set => SetValue(TextWidthProperty, value);
    }

    public bool ShowText
    {
        get => GetValue(ShowTextProperty);
        set => SetValue(ShowTextProperty, value);
    }
}
