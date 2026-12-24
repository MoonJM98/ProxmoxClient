using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;
using ProxmoxClient.Core.Api;
using ProxmoxClient.UI.Localization;
using ProxmoxClient.UI.Platform;
using ProxmoxClient.UI.Services;
using ProxmoxClient.UI.Views.Shared;

namespace ProxmoxClient.UI.Views.Node.Tabs;

/// <summary>노드 창의 요약 탭 — 사용량과 정보를 주기적으로 새로 읽는다.</summary>
public sealed class NodeSummaryTab : UserControl
{
    private static readonly TimeSpan RefreshInterval = TimeSpan.FromSeconds(5);

    private readonly ProxmoxApiClient _api;
    private readonly string _node;
    private readonly DispatcherTimer _timer = new() { Interval = RefreshInterval };
    private readonly NodeStatusView _view = new();
    private readonly NoticeBar _repositories;
    private readonly TextBlock _status = new() { Classes = { "DialogStatus" }, Margin = new Thickness(0, 12, 0, 0) };
    /// <summary>작업 결과 — 주기 조회의 <see cref="_status" /> 가 지우지 않게 따로 둔다.</summary>
    private readonly TextBlock _actionStatus = new() { Classes = { "DialogStatus" }, Margin = new Thickness(0, 12, 0, 0) };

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

        _timer.Tick += async (_, _) => await RefreshAsync();
        AttachedToVisualTree += async (_, _) =>
        {
            _timer.Start();
            await Task.WhenAll(RefreshAsync(), CheckRepositoriesAsync());
        };
        DetachedFromVisualTree += (_, _) => _timer.Stop();

        Content = new ScrollViewer
        {
            Content = new StackPanel
            {
                Classes = { "body" }, Margin = PlatformInfo.IsDesktop ? new Thickness(20, 16) : new Thickness(16),
                Children = { actionPanel, _repositories, _view, _actionStatus, _status }
            }
        };
    }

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
            _status.Text = string.Empty;
        }
        catch (Exception ex)
        {
            _status.Show(Loc.T("MainViewModel_M07", ErrorText.Describe(ex)), StatusLevel.Error);
        }
    }
}
