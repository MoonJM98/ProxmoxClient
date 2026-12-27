using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using ProxmoxClient.UI.Platform;
using ProxmoxClient.UI.Services;

namespace ProxmoxClient.UI.Views.Shared;

/// <summary>화면 위쪽에 두는 안내 — 주의할 상태와, 그 자리에서 할 수 있는 단추. 문구가 없으면 보이지 않는다.</summary>
public sealed class NoticeBar : UserControl
{
    private readonly TextBlock _text = new SelectableTextBlock
        { TextWrapping = TextWrapping.Wrap, TextTrimming = TextTrimming.None, VerticalAlignment = VerticalAlignment.Center, [KeyboardNavigation.IsTabStopProperty] = false };
    private readonly WrapPanel _buttons = new() { LineSpacing = 8 };
    private readonly DockPanel _line;
    private readonly Border _box;
    private readonly Avalonia.Controls.Shapes.Path _icon = new()
    {
        Classes = { "icon" }, Data = RowDetailSheet.Icon("IconAlertTriangle"), [!WidthProperty] = TextScale.Size(18), [!HeightProperty] = TextScale.Size(18), Margin = new Thickness(0, 0, 10, 0)
    };

    public NoticeBar(params Button[] actions)
    {
        _line = new DockPanel { Children = { _buttons, _icon, _text } };
        Content = _box = new Border { Classes = { "card" }, Padding = new Thickness(12, 10), Child = _line };
        Buttons = actions;
        IsError = false;
        Text = null;
        PlaceButtons();
        SizeChanged += (_, _) => PlaceButtons();
        TextScale.Watch(this, _ => PlaceButtons());
    }

    public string? Text
    {
        get => _text.Text;
        set
        {
            _text.Text = value;
            IsVisible = !string.IsNullOrEmpty(value);
        }
    }

    /// <summary>지금 고장 난 상태면 빨강, 주의할 상태면 노랑.</summary>
    public bool IsError
    {
        set => _box.BorderBrush = _icon.Stroke = StatusChip.BrushOf(value ? StatusLevel.Error : StatusLevel.Warning);
    }

    /// <summary>주의할 것이 아니라 알아 둘 것 — 경고 표시 없이 보통 카드로.</summary>
    public bool IsInfo
    {
        set
        {
            _icon.IsVisible = !value;
            if (value) _box.ClearValue(Border.BorderBrushProperty);
        }
    }

    public IReadOnlyList<Button> Buttons
    {
        set
        {
            _buttons.Children.Clear();
            _buttons.Children.AddRange(value);
            _buttons.IsVisible = value.Count > 0;
        }
    }

    /// <summary>글 오른쪽에, 폭이 좁거나 휴대폰이면 글 아래에 단추를 둔다.</summary>
    private void PlaceButtons()
    {
        var beside = PlatformInfo.IsDesktop && Bounds.Width >= TextScale.Of(480);
        DockPanel.SetDock(_buttons, beside ? Dock.Right : Dock.Bottom);
        _buttons.Margin = beside ? new Thickness(12, 0, 0, 0) : new Thickness(0, 8, 0, 0);
        _line.HorizontalAlignment = beside ? HorizontalAlignment.Left : HorizontalAlignment.Stretch; // 넓은 창에서도 단추가 글 옆에
    }
}
