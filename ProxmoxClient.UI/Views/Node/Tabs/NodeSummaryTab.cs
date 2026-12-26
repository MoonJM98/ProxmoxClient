using Avalonia;
using Avalonia.Controls;
using Avalonia.Data;
using Avalonia.Data.Converters;
using ProxmoxClient.Core.Api;
using ProxmoxClient.UI.Localization;
using ProxmoxClient.UI.Services;
using ProxmoxClient.UI.Views.Controls;
using ProxmoxClient.UI.Views.Shared;

namespace ProxmoxClient.UI.Views.Node.Tabs;

/// <summary>노드 창의 요약 탭 — 사용량과 정보, 그래프를 주기적으로 새로 읽는다.</summary>
public sealed class NodeSummaryTab : UserControl
{
    private static readonly TimeSpan RefreshInterval = TimeSpan.FromSeconds(5);

    private readonly ProxmoxApiClient _api;
    private readonly string _node;
    private readonly PeriodicRefresher _refresher;
    private readonly NodeStatusView _view = new();
    private readonly NoticeBar _repositories;
    private readonly TextBlock _status = StatusLine();
    /// <summary>작업 결과 — 주기 조회의 <see cref="_status" /> 가 지우지 않게 따로 둔다.</summary>
    private readonly TextBlock _actionStatus = StatusLine();
    private readonly Border _graphs; // 꺼진 노드의 그래프는 읽을 수 없다 — 상태를 읽은 뒤에 보인다

    /// <param name="openRepositories">APT 저장소 화면으로 옮긴다.</param>
    public NodeSummaryTab(ProxmoxApiClient api, string node, IReadOnlyList<TableAction> actions, Action openRepositories)
    {
        _api = api;
        _node = node;

        var actionPanel = new WrapPanel { Margin = new Thickness(0, 0, 0, 8) };
        ActionBar.Populate(actionPanel, actions, this, _actionStatus);

        var show = new Button { Content = L.T("Nh_AptShowRepositories") };
        show.Click += (_, _) => openRepositories();
        _repositories = new NoticeBar(show) { Margin = new Thickness(0, 0, 0, 12) };

        _graphs = new Border
        {
            Classes = { "card" }, Margin = new Thickness(0, 12, 0, 0), IsVisible = false,
            Child = new StackPanel
            {
                Children =
                {
                    new TextBlock { Text = L.T("MainWindow_29"), Classes = { "FormSection" }, Margin = new Thickness(0, 0, 0, 8) },
                    new UsageGraphBox(async (timeframe, cf) => new UsageHistory(timeframe, await api.GetNodeRrdDataAsync(node, timeframe, cf)))
                }
            }
        };

        _refresher = new PeriodicRefresher(RefreshInterval, RefreshAsync);
        AttachedToVisualTree += async (_, _) =>
        {
            _refresher.Start();
            await Task.WhenAll(_refresher.RefreshNowAsync(), CheckRepositoriesAsync());
        };
        DetachedFromVisualTree += (_, _) => _refresher.Stop();

        Content = new ScrollViewer
        {
            Content = new StackPanel
            {
                Classes = { "body" }, Margin = PageMargin.All,
                Children = { actionPanel, _repositories, _view, _actionStatus, _status, _graphs }
            }
        };
    }

    private static TextBlock StatusLine() => new()
    {
        Classes = { "DialogStatus" }, Margin = new Thickness(0, 12, 0, 0),
        [!IsVisibleProperty] = new Binding("Text") { RelativeSource = new RelativeSource(RelativeSourceMode.Self), Converter = StringConverters.IsNotNullOrEmpty }
    };

    /// <summary>업데이트를 받지 못하는 설정이면 알린다 — 탭을 볼 때 한 번만 읽는다.</summary>
    private async Task CheckRepositoriesAsync()
    {
        try
        {
            var problem = (await AptStatus.ReadAsync(_api, _node)).Banner(withAdvice: false);
            _repositories.IsError = problem?.IsError == true;
            _repositories.Text = problem?.Text;
        }
        catch (Exception ex)
        {
            PresentationLog.Warn($"[노드] 저장소 상태를 읽지 못함: {ex.Message}"); // 사용량은 그대로 볼 수 있다
        }
    }

    private async Task RefreshAsync()
    {
        try
        {
            _view.Status = await _api.GetNodeStatusAsync(_node);
            _graphs.IsVisible = true;
            _status.Text = string.Empty;
        }
        catch (Exception ex)
        {
            _status.Show(Loc.T("MainViewModel_M07", ErrorText.Describe(ex)), StatusLevel.Error);
        }
    }
}
