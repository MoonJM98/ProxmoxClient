using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using ProxmoxClient.UI.Localization;
using ProxmoxClient.UI.Services;

namespace ProxmoxClient.UI.Views.Node;

/// <summary>노드 화면들이 함께 쓰는 도우미.</summary>
internal static class NodeUi
{
    /// <summary>이름과 값을 두 열로 — 값은 나중에 바꿀 수 있게 컨트롤로 받는다.</summary>
    internal static Grid Facts(IReadOnlyList<(string LabelKey, Control Value)> lines)
    {
        var grid = new Grid { ColumnDefinitions = ColumnDefinitions.Parse("Auto,*"), ColumnSpacing = 16, RowSpacing = 10 };
        foreach (var (labelKey, value) in lines)
        {
            var row = grid.RowDefinitions.Count;
            grid.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
            var label = new TextBlock
            {
                Text = L.T(labelKey), Classes = { "subtle" }, MaxWidth = TextScale.Of(130), TextWrapping = TextWrapping.Wrap,
                VerticalAlignment = value.VerticalAlignment, [Grid.RowProperty] = row
            };
            value.HorizontalAlignment = HorizontalAlignment.Left;
            Grid.SetRow(value, row);
            Grid.SetColumn(value, 1);
            grid.Children.AddRange([label, value]);
        }

        return grid;
    }
}
