using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using ProxmoxClient.Core.Api;
using ProxmoxClient.Core.Models;
using ProxmoxClient.UI.Localization;
using ProxmoxClient.UI.Platform;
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
    private readonly bool _canEdit;
    private readonly NoticeBar _notice = new() { Classes = { "body" }, Margin = new Thickness(0, 0, 0, 12) };
    private readonly CheckBox _toggle = new() { VerticalAlignment = VerticalAlignment.Center };
    private readonly Button _apply;
    private readonly TextBlock _status = new SelectableTextBlock
        { Classes = { "subtle", "body" }, TextWrapping = TextWrapping.Wrap, [KeyboardNavigation.IsTabStopProperty] = false };
    private readonly Grid _optionsRow = new() { Classes = { "body" }, Margin = new Thickness(0, 0, 0, 10), ColumnDefinitions = new ColumnDefinitions("*,Auto") };
    private IReadOnlyDictionary<string, string>? _options; // 서버의 지금 값 — 읽지 못했으면 null
    private bool _busy;

    /// <param name="canEdit">편집 권한 — 없으면 규칙 목록만 보이고 사용 여부도 바꿀 수 없다.</param>
    /// <param name="guest">게스트 방화벽이면 그 게스트 — 네트워크 장치마다 방화벽이 켜져 있는지 함께 본다.</param>
    /// <param name="lacking">바꾸는 데 모자란 권한 — 있으면 단추를 숨기지 않고 까닭과 함께 끈다.</param>
    public FirewallTab(ProxmoxApiClient api, FirewallScope scope, bool canEdit = true, PveResource? guest = null, string? lacking = null)
    {
        _api = api;
        _scope = scope;
        _guest = guest;
        _canEdit = canEdit && lacking is null;

        _apply = ActionBar.IconButton(L.T("FirewallWindow_02"), "IconCheck", this);
        _apply.Margin = new Thickness(8, 0, 0, 0);
        _apply.Click += async (_, _) => await ApplyAsync();
        _toggle.IsCheckedChanged += (_, _) => UpdateState();
        Grid.SetColumn(_apply, 1);
        _optionsRow.Children.Add(_toggle);
        _optionsRow.Children.Add(_apply);
        _optionsRow.IsVisible = scope.HasOptions;
        _toggle.DisableWithout(lacking);
        _apply.DisableWithout(lacking);
        if (PlatformInfo.IsDesktop) _optionsRow.HorizontalAlignment = HorizontalAlignment.Left; // 넓은 창에서도 [옵션 적용]이 확인란 옆에
        UpdateState();

        DockPanel.SetDock(_notice, Dock.Top);
        DockPanel.SetDock(_optionsRow, Dock.Top);
        DockPanel.SetDock(_status, Dock.Bottom);
        var rules = new ContentControl { Content = ViewSpecs.Build(FirewallRules.Create(api, scope, canEdit, lacking)).Embedded() }; // 이 화면이 이미 여백을 둔다
        Content = new DockPanel
        {
            Margin = PageMargin.All,
            Children = { _notice, _optionsRow, _status, rules }
        };

        // 옵션 탭에서 켜고 끌 수도 있어 돌아올 때마다 다시 읽는다
        AttachedToVisualTree += async (_, _) => await LoadOptionsAsync();
    }

    private async Task LoadOptionsAsync()
    {
        if (!_scope.HasOptions) return;

        try
        {
            _options = await _api.Firewall.GetOptionsAsync(_scope);
            _toggle.IsChecked = _scope.IsEnabled(_options);
            await ShowNotAppliedAsync();
        }
        catch (Exception ex)
        {
            _options = null;
            _toggle.IsChecked = null; // 켜졌는지 모른다
            var retry = new Button { Content = L.T("Tables_Retry") };
            retry.Click += async (_, _) => await LoadOptionsAsync();
            _notice.IsError = true;
            _notice.Buttons = [retry];
            _notice.Text = L.T("FirewallWindow_M02", ErrorText.Describe(ex));
        }

        UpdateState();
    }

    /// <summary>서버 값과 다를 때만 적용할 수 있다 — 그대로 누르면 정하지 않은 값이 정한 값으로 바뀐다.</summary>
    private void UpdateState()
    {
        var known = _options is not null;
        _toggle.Content = known && !_options!.ContainsKey("enable")
            ? L.T("Sec_FwUseDefault", L.T(_scope.EnabledByDefault ? "Sec_On" : "Sec_Off"))
            : L.T("FirewallWindow_03");
        _toggle.InvalidateMeasure(); // 안내줄이 함께 나타나면 글자가 바뀌기 전의 폭으로 남아 잘린다
        _toggle.IsEnabled = _canEdit && known;
        _apply.IsEnabled = _canEdit && known && _toggle.IsChecked != _scope.IsEnabled(_options!);
    }

    /// <summary>규칙을 두어도 적용되지 않는 까닭을 알린다 — 데이터센터 방화벽이 꺼졌거나, 게스트·네트워크 장치에서 꺼져 있다.</summary>
    private async Task ShowNotAppliedAsync()
    {
        var reasons = new List<string>();
        try
        {
            if (_scope != FirewallScope.Cluster &&
                !FirewallScope.Cluster.IsEnabled(await _api.Firewall.GetOptionsAsync(FirewallScope.Cluster)))
                reasons.Add(Loc.T("Guest2_FirewallDatacenterOff"));
            if (_guest is not null)
            {
                if (!_scope.IsEnabled(_options!)) reasons.Add(Loc.T("Guest2_FirewallGuestOff"));
                var config = await _api.GetGuestConfigAsync(_guest.Node, _guest.Kind, _guest.VmId);
                var off = config.Where(c => IsNic(c.Key) && !c.Value.Split(',').Contains("firewall=1")).Select(c => c.Key).Order().ToList();
                if (off.Count > 0) reasons.Add(Loc.T("Guest2_FirewallNicOff", string.Join(", ", off)));
            }
        }
        catch (Exception ex)
        {
            PresentationLog.Warn($"[방화벽] 적용 상태 조회 실패: {ex.Message}"); // 데이터센터 설정을 볼 권한이 없을 수 있다
        }

        _notice.IsError = false;
        _notice.Buttons = [];
        _notice.Text = string.Join('\n', reasons);
    }

    private static bool IsNic(string key) => key.StartsWith("net", StringComparison.Ordinal) && int.TryParse(key[3..], out _);

    private async Task ApplyAsync()
    {
        if (_busy || _options is null) return;

        _busy = true;
        try
        {
            var enable = _toggle.IsChecked == true;
            var title = L.T(enable ? "Sec_FwOnTitle" : "Sec_FwOffTitle");
            if (!await AppServices.Dialogs.ConfirmAsync(title, Question(enable), L.T(enable ? "Sec_TurnOn" : "Sec_TurnOff"),
                    destructive: !enable)) return;

            var form = new Dictionary<string, string> { ["enable"] = enable ? "1" : "0" };
            if (DigestGuard.Of(_options) is { } digest) form["digest"] = digest;
            using (WriteConfirmation.Begin(title, confirmed: true)) await _api.Firewall.UpdateOptionsAsync(_scope, form);
            _status.Show(L.T("FirewallWindow_M03", L.T(enable ? "Firewall_StateEnabled" : "Firewall_StateDisabled")), StatusLevel.Good);
            await LoadOptionsAsync();
        }
        catch (ProxmoxApiException ex) when (ex.IsDigestMismatch)
        {
            _status.Show(L.T("Digest_Changed"), StatusLevel.Warning);
            await LoadOptionsAsync();
        }
        catch (Exception ex)
        {
            _status.Show(L.T("FirewallWindow_M04", ErrorText.Describe(ex)), StatusLevel.Error);
        }
        finally
        {
            _busy = false;
        }
    }

    /// <summary>무엇을 켜고 끄는지와 그 뜻.</summary>
    private string Question(bool enable)
    {
        if (_scope == FirewallScope.Cluster) return L.T(enable ? "Sec_FwOnDatacenter" : "Sec_FwOffDatacenter");

        var target = _scope.Level switch
        {
            FirewallLevel.Node => L.T("Sec_FwNode", _scope.Name),
            FirewallLevel.Vnet => L.T("Sec_FwVnet", _scope.Name),
            _ => GuestNames.Label(_scope.Name)
        };
        return L.T(enable ? "Sec_FwOn" : "Sec_FwOff", target);
    }
}
