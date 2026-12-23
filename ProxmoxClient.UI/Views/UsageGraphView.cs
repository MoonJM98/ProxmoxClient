using Avalonia;
using Avalonia.Controls;
using ProxmoxClient.Core.Models;
using ProxmoxClient.UI.Views.Controls;

namespace ProxmoxClient.UI.Views;

/// <summary>휴대폰의 사용량 그래프 화면(게스트·노드 공용).</summary>
public sealed class UsageGraphView : UserControl
{
    /// <param name="load">기간(hour·day·week·month·year)의 표본을 읽는다.</param>
    public UsageGraphView(Func<string, Task<IReadOnlyList<RrdSample>>> load)
    {
        Content = new ScrollViewer
        {
            Content = new Border { Classes = { "card" }, Margin = new Thickness(16, 8, 16, 24), Child = new UsageGraphBox(load) }
        };
    }
}
