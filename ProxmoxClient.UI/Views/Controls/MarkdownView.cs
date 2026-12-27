using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using ProxmoxClient.UI.Localization;
using ProxmoxClient.UI.Services;
using ProxmoxClient.UI.Views.Shared;

namespace ProxmoxClient.UI.Views.Controls;

/// <summary>
///     메모를 꾸며 보인다(제목·목록·굵게·코드·링크 — <see cref="Markdown" />). 남이 적은 글이라 링크는 바로 열지 않고,
///     누르면 어디로 가는지 보이고 묻는다.
/// </summary>
public sealed class MarkdownView : StackPanel
{
    private static readonly Cursor Hand = new(StandardCursorType.Hand);

    public static readonly StyledProperty<string?> TextProperty = AvaloniaProperty.Register<MarkdownView, string?>(nameof(Text));

    public static readonly StyledProperty<string?> HintProperty = AvaloniaProperty.Register<MarkdownView, string?>(nameof(Hint));

    public static readonly StyledProperty<bool> IsPreviewProperty = AvaloniaProperty.Register<MarkdownView, bool>(nameof(IsPreview));

    public string? Text
    {
        get => GetValue(TextProperty);
        set => SetValue(TextProperty, value);
    }

    /// <summary>보일 글이 없을 때 대신.</summary>
    public string? Hint
    {
        get => GetValue(HintProperty);
        set => SetValue(HintProperty, value);
    }

    /// <summary>앞부분만 보인다 — 코드 조각도 잘려 있을 수 있어 [복사]를 두지 않는다.</summary>
    public bool IsPreview
    {
        get => GetValue(IsPreviewProperty);
        set => SetValue(IsPreviewProperty, value);
    }

    /// <summary>메모를 읽어 보인다 — 읽지 못하면 옛 글을 지금 것처럼 두지 않고 비운다.</summary>
    public async Task LoadAsync(Func<Task<string?>> read)
    {
        try
        {
            Text = await read();
            Hint = L.T("Guest2_NoNotes");
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Text = Hint = null;
            throw;
        }
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == TextProperty || change.Property == HintProperty || change.Property == IsPreviewProperty) Build();
    }

    private void Build()
    {
        Children.Clear();
        MarkdownBlock? above = null;
        foreach (var block in Markdown.Parse(Text ?? string.Empty))
        {
            var view = ViewOf(block);
            view.Margin = new Thickness(block.Kind == MarkdownKind.Item ? block.Level * 16 : 0,
                above is null ? 0 : block.Kind == MarkdownKind.Item && above.Kind == MarkdownKind.Item ? 3 : 10, 0, 0);
            Children.Add(view);
            above = block;
        }

        if (above is null && !string.IsNullOrEmpty(Hint))
            Children.Add(new TextBlock { Classes = { "subtle" }, Text = Hint, TextWrapping = TextWrapping.Wrap });
    }

    private Control ViewOf(MarkdownBlock block)
    {
        switch (block.Kind)
        {
            case MarkdownKind.Heading:
                var heading = TextOf(block.Spans);
                heading[!TextBlock.FontSizeProperty] = TextScale.Font(block.Level switch { 1 => 18, 2 => 16, _ => 14 });
                heading[!TextBlock.LineHeightProperty] = TextScale.Size(24);
                heading.FontWeight = FontWeight.SemiBold;
                return heading;
            case MarkdownKind.Item:
                var text = TextOf(block.Spans);
                Grid.SetColumn(text, 1);
                return new Grid
                {
                    ColumnDefinitions = new ColumnDefinitions("Auto,*"),
                    Children = { new TextBlock { Text = block.Marker, [!TextBlock.LineHeightProperty] = TextScale.Size(20), MinWidth = 12, Margin = new Thickness(0, 0, 4, 0) }, text }
                };
            case MarkdownKind.Code:
                var code = new DockPanel { Children = { TextOf(block.Spans) } };
                if (!IsPreview)
                {
                    var copy = CopyBox.Button(block.Text, this);
                    copy.VerticalAlignment = VerticalAlignment.Top;
                    code.Children.Insert(0, copy);
                }

                return new Border
                {
                    Background = RowDetailSheet.Brush("BrushControl"), CornerRadius = new CornerRadius(4), Padding = new Thickness(10, 8), Child = code
                };
            case MarkdownKind.Rule:
                return new Border { Height = 1, Background = RowDetailSheet.Brush("BrushBorder") };
            default:
                return TextOf(block.Spans);
        }
    }

    private SelectableTextBlock TextOf(IReadOnlyList<MarkdownSpan> spans)
    {
        var text = new SelectableTextBlock { TextWrapping = TextWrapping.Wrap, [!TextBlock.LineHeightProperty] = TextScale.Size(20), HorizontalAlignment = HorizontalAlignment.Left };
        text.Inlines!.AddRange(spans.Select(RunOf));
        AutomationProperties.SetName(text, string.Concat(spans.Select(span => span.Text))); // 조각으로 만든 글은 낭독기가 읽지 못한다
        if (spans.All(span => span.Link is null)) return text;

        text.PointerMoved += (_, e) =>
        {
            var link = LinkAt(text, spans, e.GetPosition(text));
            text.Cursor = link is null ? null : Hand;
            ToolTip.SetTip(text, link?.AbsoluteUri);
        };
        text.Tapped += (_, e) =>
        {
            if (LinkAt(text, spans, e.GetPosition(text)) is { } link) _ = WebLink.AskAsync(link);
        };
        return text;
    }

    private static Run RunOf(MarkdownSpan span)
    {
        var run = new Run(span.Text);
        if (span.Bold) run.FontWeight = FontWeight.Bold;
        if (span.Italic) run.FontStyle = FontStyle.Italic;
        if (span.Code) run.FontFamily = AppFonts.MonoText;
        if (span.Link is null) return run;

        run.Foreground = RowDetailSheet.Brush("BrushLink");
        run.TextDecorations = TextDecorations.Underline;
        return run;
    }

    private static Uri? LinkAt(SelectableTextBlock text, IReadOnlyList<MarkdownSpan> spans, Point point)
    {
        var hit = text.TextLayout.HitTestPoint(point);
        if (!hit.IsInside) return null;

        var at = hit.TextPosition;
        foreach (var span in spans)
        {
            if (at < span.Text.Length) return span.Link;
            at -= span.Text.Length;
        }

        return null;
    }
}
