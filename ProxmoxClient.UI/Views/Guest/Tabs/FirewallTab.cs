using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using ProxmoxClient.Core.Api;
using ProxmoxClient.Core.Models;
using ProxmoxClient.UI.Localization;
using ProxmoxClient.UI.Services;
using ProxmoxClient.UI.Views.Shared;

namespace ProxmoxClient.UI.Views.Guest.Tabs;

/// <summary>
///     방화벽 탭(코드로 만든 화면) — 위는 사용 여부, 아래는 규칙 표(<see cref="FirewallRules" />: 추가·복사·보안 그룹·수정·삭제·이동).
///     데이터센터·노드·게스트·보안 그룹이 범위만 달리해 함께 쓴다.
/// </summary>
public sealed class FirewallTab : UserControl
{
    private readonly ProxmoxApiClient _api;
    private readonly FirewallScope _scope;
    private readonly PveResource? _guest;
    private readonly GuestNotice _notApplied = new() { Margin = new Thickness(0, 0, 0, 12) };
    private readonly CheckBox _toggle = new() { Content = L.T("FirewallWindow_03"), VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _status = new() { Classes = { "subtle" }, TextWrapping = TextWrapping.Wrap };
    private readonly DockPanel _optionsRow = new() { Margin = new Thickness(0, 0, 0, 10) };
    private bool _busy;

    /// <param name="canEdit">편집 권한 — 없으면 규칙 목록만 보이고 사용 여부도 바꿀 수 없다.</param>
    /// <param name="guest">게스트 방화벽이면 그 게스트 — 네트워크 장치마다 방화벽이 켜져 있는지 함께 본다.</param>
    public FirewallTab(ProxmoxApiClient api, FirewallScope scope, bool canEdit = true, PveResource? guest = null)
    {
        _api = api;
        _scope = scope;
        _guest = guest;

        var apply = ActionBar.IconButton(L.T("FirewallWindow_02"), "IconCheck", this);
        apply.Click += async (_, _) => await ApplyAsync();
        DockPanel.SetDock(apply, Dock.Right);
        _optionsRow.Children.Add(apply);
        _optionsRow.Children.Add(_toggle);
        _optionsRow.IsVisible = scope.HasOptions;
        _optionsRow.IsEnabled = canEdit;

        DockPanel.SetDock(_notApplied, Dock.Top);
        DockPanel.SetDock(_optionsRow, Dock.Top);
        DockPanel.SetDock(_status, Dock.Bottom);
        var rules = new ContentControl { Content = ViewSpecs.Build(FirewallRules.Create(api, scope, canEdit)).Embedded() }; // 이 화면이 이미 여백을 둔다
        Content = new DockPanel
        {
            Margin = new Thickness(16),
            Children = { _notApplied, _optionsRow, _status, rules }
        };

        // 옵션 탭에서 켜고 끌 수도 있어 돌아올 때마다 다시 읽는다
        AttachedToVisualTree += async (_, _) => await LoadOptionsAsync();
    }

    private async Task LoadOptionsAsync()
    {
        if (!_scope.HasOptions) return;

        try
        {
            _toggle.IsChecked = await IsEnabledAsync(_scope);
        }
        catch (Exception ex)
        {
            SetStatus(Loc.T("FirewallWindow_M02", ex.Message));
        }

        await ShowNotAppliedAsync();
    }

    private async Task<bool> IsEnabledAsync(FirewallScope scope)
    {
        return (await _api.GetFirewallOptionsAsync(scope)).GetValueOrDefault("enable") == "1";
    }

    /// <summary>규칙을 두어도 적용되지 않는 까닭을 알린다 — 데이터센터 방화벽이 꺼졌거나, 게스트·네트워크 장치에서 꺼져 있다.</summary>
    private async Task ShowNotAppliedAsync()
    {
        if (_scope == FirewallScope.Cluster) return;

        var reasons = new List<string>();
        try
        {
            if (!await IsEnabledAsync(FirewallScope.Cluster)) reasons.Add(Loc.T("Guest2_FirewallDatacenterOff"));
            if (_guest is not null)
            {
                if (_toggle.IsChecked != true) reasons.Add(Loc.T("Guest2_FirewallGuestOff"));
                var config = await _api.GetGuestConfigAsync(_guest.Node, _guest.Kind, _guest.VmId);
                var off = config.Where(c => IsNic(c.Key) && !c.Value.Split(',').Contains("firewall=1")).Select(c => c.Key).Order().ToList();
                if (off.Count > 0) reasons.Add(Loc.T("Guest2_FirewallNicOff", string.Join(", ", off)));
            }
        }
        catch (Exception ex)
        {
            PresentationLog.Warn($"[방화벽] 적용 상태 조회 실패: {ex.Message}"); // 데이터센터 설정을 볼 권한이 없을 수 있다
        }

        _notApplied.Text = string.Join('\n', reasons);
    }

    private static bool IsNic(string key) => key.StartsWith("net", StringComparison.Ordinal) && int.TryParse(key[3..], out _);

    private async Task ApplyAsync()
    {
        if (_busy) return;

        _busy = true;
        try
        {
            // 서버를 바꾸므로 쓰기 확인을 거친다(취소하면 요청이 나가지 않는다)
            using (WriteConfirmation.Begin(L.T("FirewallWindow_02")))
                await _api.SetFirewallEnabledAsync(_scope, _toggle.IsChecked == true);

            SetStatus(Loc.T("FirewallWindow_M03",
                Loc.T(_toggle.IsChecked == true ? "Firewall_StateEnabled" : "Firewall_StateDisabled")));
            await ShowNotAppliedAsync();
        }
        catch (WriteCancelledException)
        {
            // 사용자가 취소 — 아무것도 바뀌지 않았다
        }
        catch (Exception ex)
        {
            SetStatus(Loc.T("FirewallWindow_M04", ex.Message));
        }
        finally
        {
            _busy = false;
        }
    }

    private void SetStatus(string text)
    {
        _status.Text = text;
    }
}
