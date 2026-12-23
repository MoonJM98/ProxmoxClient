using Avalonia;
using Avalonia.Controls;
using ProxmoxClient.UI.Views.Controls;

namespace ProxmoxClient.UI.Views;

/// <summary>휴대폰의 사용량 그래프 화면(게스트·노드 공용).</summary>
public sealed class UsageGraphView : UserControl
{
    public UsageGraphView(Func<string, string, Task<UsageHistory>> load)
    {
        Content = new ScrollViewer
        {
            Content = new Border { Classes = { "card" }, Margin = new Thickness(16, 8, 16, 24), Child = new UsageGraphBox(load) }
        };
    }
}
