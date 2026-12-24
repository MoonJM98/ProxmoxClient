using System.Windows.Input;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.VisualTree;
using ProxmoxClient.UI.Localization;
using ProxmoxClient.UI.Services;
using ProxmoxClient.UI.Views.Main;

namespace ProxmoxClient.UI.Views.Shared;

/// <summary>게스트의 태그 — 색·순서·모양은 데이터센터 설정(<see cref="GuestTags" />)을 따른다. 태그가 없으면 자리도 없다.</summary>
public sealed class TagList : Decorator
{
    public static readonly StyledProperty<IReadOnlyList<string>?> TagsProperty =
        AvaloniaProperty.Register<TagList, IReadOnlyList<string>?>(nameof(Tags));

    public IReadOnlyList<string>? Tags
    {
        get => GetValue(TagsProperty);
        set => SetValue(TagsProperty, value);
    }

    public static readonly StyledProperty<ICommand?> CommandProperty = AvaloniaProperty.Register<TagList, ICommand?>(nameof(Command));

    /// <summary>태그를 누르면 실행한다(인자는 그 태그) — 없으면 보기만 한다.</summary>
    public ICommand? Command
    {
        get => GetValue(CommandProperty);
        set => SetValue(CommandProperty, value);
    }

    /// <summary>게스트 목록 — 데이터센터가 정한 모양(색 점·막대·숨김)으로. 그 밖에는 늘 이름까지 보인다.</summary>
    public bool IsCompact { get; set; }

    /// <summary>많으면 다음 줄로. 아니면 자리가 모자란 만큼 잘린다.</summary>
    public bool Wraps { get; set; }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if ((change.Property == TagsProperty || change.Property == CommandProperty) && this.IsAttachedToVisualTree()) Render();
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        GuestTags.Changed += Render;
        Render();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        GuestTags.Changed -= Render;
        base.OnDetachedFromVisualTree(e);
    }

    private void Render()
    {
        var tags = GuestTags.Ordered(Tags ?? []);
        var shape = IsCompact ? GuestTags.Shape : TagShape.Full;
        IsVisible = tags.Count > 0 && shape != TagShape.None;
        if (!IsVisible)
        {
            Child = null;
            return;
        }

        var spacing = shape switch { TagShape.Dense => 1, TagShape.Circle => 3, _ => 4 };
        Panel panel = Wraps
            ? new WrapPanel { ItemSpacing = spacing, LineSpacing = 4 }
            : new StackPanel { Orientation = Orientation.Horizontal, Spacing = spacing, VerticalAlignment = VerticalAlignment.Center };
        panel.Children.AddRange(tags.Select(tag => Mark(tag, shape)));
        if (Command is { } command)
            foreach (var (mark, tag) in panel.Children.Zip(tags))
            {
                mark.Cursor = new Cursor(StandardCursorType.Hand);
                ToolTip.SetTip(mark, L.T("Shell_FilterByTag"));
                mark.Tapped += (_, _) => command.Execute(tag);
            }

        if (shape != TagShape.Full)
        {
            panel.Background = Brushes.Transparent; // 점 사이에서도 도움 글이 뜨게
            ToolTip.SetTip(panel, string.Join(", ", tags));
        }

        Child = panel;
    }

    private static Control Mark(string tag, TagShape shape)
    {
        var (back, text) = MainConv.TagColor(tag);
        return shape switch
        {
            TagShape.Circle => new Ellipse { Width = 11, Height = 11, Fill = back },
            TagShape.Dense => new Rectangle { Width = 6, Height = 14, Fill = back },
            _ => Chip(tag, back, text)
        };
    }

    internal static Border Chip(string tag, IBrush back, IBrush text)
    {
        return new Border
        {
            Background = back, CornerRadius = new CornerRadius(99), Padding = new Thickness(7, 0),
            Child = new TextBlock { Text = tag, [!TextBlock.FontSizeProperty] = TextScale.Font(11), FontWeight = FontWeight.SemiBold, Foreground = text }
        };
    }
}
