using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Layout;
using Avalonia.Media;
using ProxmoxClient.Core.Models;
using ProxmoxClient.UI.Services;
using ProxmoxClient.UI.Views.Main;

namespace ProxmoxClient.UI.Views.Node;

/// <summary>노드 관리 창 머리글 — 켜져 있는지와, 어느 탭에서든 할 수 있는 일. 창이 보이는 동안 상태를 새로 읽는다.</summary>
public sealed class NodeHeader : UserControl
{
    private static readonly TimeSpan RefreshInterval = TimeSpan.FromSeconds(5);

    private readonly ServerSession _session;
    private readonly PveNode _node;
    private readonly Ellipse _dot = new() { Classes = { "dot" } };
    private readonly TextBlock _state = new() { FontWeight = FontWeight.SemiBold };
    private readonly NodeActionBar _actions = new(fill: true);
    private (bool IsOnline, bool IsOnly)? _shown;

    public NodeHeader(ServerSession session, string node)
    {
        _session = session;
        _node = new PveNode { Node = node, Status = "online" }; // 읽기 전에는 켜진 것으로 본다
        Content = new StackPanel
        {
            Margin = new Thickness(16, 0, 16, 8), Spacing = 10,
            Children =
            {
                new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { _dot, _state } }, _actions
            }
        };
        Show(isOnly: false);

        var refresher = new PeriodicRefresher(RefreshInterval, RefreshAsync);
        AttachedToVisualTree += (_, _) =>
        {
            refresher.Start();
            _ = refresher.RefreshNowAsync();
        };
        DetachedFromVisualTree += (_, _) => refresher.Stop();
    }

    private async Task RefreshAsync()
    {
        try
        {
            var nodes = await _session.Api.GetNodesAsync();
            if (nodes.FirstOrDefault(n => n.Node == _node.Node) is not { } fresh) return;

            _node.CopyFrom(fresh);
            Show(nodes.Count == 1);
        }
        catch (Exception ex)
        {
            PresentationLog.Warn($"[노드] {_node.Node} 상태 조회 실패: {ex.Message}"); // 다음 주기에 다시 읽는다
        }
    }

    private void Show(bool isOnly)
    {
        // 그대로면 단추를 다시 만들지 않는다 — 열어 둔 메뉴가 닫힌다
        if (_shown == (_node.IsOnline, isOnly)) return;

        _shown = (_node.IsOnline, isOnly);
        _state.Text = StatusNames.Resource(_node.Status);
        _dot.Fill = MainConv.StatusBrush.Convert(_node.Status, typeof(IBrush), null, CultureInfo.CurrentCulture) as IBrush;
        _actions.Actions = NodeActions.For(_session, _node, isOnly);
    }
}
