using System.Windows.Input;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace ProxmoxClient.UI.Views.Main;

/// <summary>목록이 빈 까닭과 다음에 할 일 — 게스트·노드·스토리지·작업 탭이 함께 쓴다.</summary>
public partial class EmptyNote : UserControl
{
    public static readonly StyledProperty<Geometry?> IconProperty =
        AvaloniaProperty.Register<EmptyNote, Geometry?>(nameof(Icon));

    public static readonly StyledProperty<string?> TextProperty =
        AvaloniaProperty.Register<EmptyNote, string?>(nameof(Text));

    public static readonly StyledProperty<string?> ButtonTextProperty =
        AvaloniaProperty.Register<EmptyNote, string?>(nameof(ButtonText));

    public static readonly StyledProperty<ICommand?> CommandProperty =
        AvaloniaProperty.Register<EmptyNote, ICommand?>(nameof(Command));

    public EmptyNote()
    {
        InitializeComponent();
    }

    public Geometry? Icon
    {
        get => GetValue(IconProperty);
        set => SetValue(IconProperty, value);
    }

    public string? Text
    {
        get => GetValue(TextProperty);
        set => SetValue(TextProperty, value);
    }

    public string? ButtonText
    {
        get => GetValue(ButtonTextProperty);
        set => SetValue(ButtonTextProperty, value);
    }

    public ICommand? Command
    {
        get => GetValue(CommandProperty);
        set => SetValue(CommandProperty, value);
    }
}
