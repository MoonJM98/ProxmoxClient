using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using ProxmoxClient.Core.Models;
using ProxmoxClient.UI.Localization;
using ProxmoxClient.UI.Platform;
using ProxmoxClient.UI.Services;
using ProxmoxClient.UI.Views.Shared;

namespace ProxmoxClient.UI.Views.Guest.Tabs;

/// <summary>입력 칸 한 줄 — 위에 라벨, 아래에 입력, 필요하면 작은 안내(WPF FormRow 대신 세로 배치: 412px 에서도 잘리지 않게).</summary>
internal static class GuestFormRow
{
    public static StackPanel Create(string labelKey, Control input, string? hintKey = null)
    {
        var row = new StackPanel
        {
            Spacing = 4,
            Children =
            {
                new TextBlock { Text = Loc.T(labelKey), Classes = { "label" } },
                input
            }
        };
        if (hintKey is not null)
            row.Children.Add(new TextBlock
            {
                Text = Loc.T(hintKey), Classes = { "subtle" }, TextWrapping = TextWrapping.Wrap, FontSize = 12
            });
        return row;
    }
}

/// <summary>저장소를 고르는 칸의 글 — 이름과 남은 용량.</summary>
internal static class StorageText
{
    public static string WithFree(PveStorage storage)
    {
        return storage.MaxDiskBytes > 0
            ? Loc.T("Guest2_StorageFree", storage.Storage, Format.Bytes(storage.MaxDiskBytes - storage.DiskBytes))
            : storage.Storage;
    }
}

/// <summary>탭 위쪽에 두는 안내 — 주의할 상태와, 그 자리에서 할 수 있는 단추. 문구가 없으면 보이지 않는다.</summary>
public sealed class GuestNotice : UserControl
{
    private readonly TextBlock _text = new() { TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };

    public GuestNotice(params Button[] actions)
    {
        IsVisible = false;
        var icon = new Avalonia.Controls.Shapes.Path
        {
            Classes = { "icon" }, Data = Hardware.HardwareInput.Resource("IconAlertTriangle") as Geometry, Stroke = Hardware.HardwareInput.Brush("BrushWarn"),
            Width = 18, Height = 18, Margin = new Thickness(0, 0, 10, 0)
        };
        var buttons = new WrapPanel { IsVisible = actions.Length > 0 };
        foreach (var action in actions) buttons.Children.Add(action);
        // PC 는 글 오른쪽에, 휴대폰은 글 아래에 단추를 둔다
        DockPanel.SetDock(buttons, PlatformInfo.IsDesktop ? Dock.Right : Dock.Bottom);
        buttons.Margin = PlatformInfo.IsDesktop ? new Thickness(12, 0, 0, 0) : new Thickness(0, 8, 0, 0);
        Content = new Border
        {
            Classes = { "card" }, Padding = new Thickness(12, 10), BorderBrush = Hardware.HardwareInput.Brush("BrushWarn"),
            Child = new DockPanel { Children = { buttons, icon, _text } }
        };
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
}
