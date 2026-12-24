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
                Text = Loc.T(hintKey), Classes = { "subtle" }, TextWrapping = TextWrapping.Wrap, [!TextBlock.FontSizeProperty] = TextScale.Font(12)
            });
        return row;
    }
}

/// <summary>저장소를 고르는 칸의 글 — 이름과 남은 용량.</summary>
internal static class StorageText
{
    public static string WithFree(PveStorage storage)
    {
        return PlaceChoices.WithFree(storage.Storage, storage.MaxDiskBytes - storage.DiskBytes);
    }
}
