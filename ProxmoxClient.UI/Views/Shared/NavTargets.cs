using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Styling;
using ProxmoxClient.Core.Models;
using ProxmoxClient.UI.Localization;
using ProxmoxClient.UI.Platform;
using ProxmoxClient.UI.Services;
using ProxmoxClient.UI.Views.Controls;

namespace ProxmoxClient.UI.Views.Shared;

/// <summary>관리 창에서 바꿔 볼 수 있는 대상 — 같은 종류의 다른 것들.</summary>
/// <param name="LabelKey">고르는 단추의 이름("다른 노드").</param>
/// <param name="Current">지금 보는 것(<see cref="FindItem.Key" />).</param>
/// <param name="List">클러스터 현황에서 고를 것들을 뽑는다(지금 보는 것도 들어 있다).</param>
/// <param name="Create">고른 것의 창을 그 탭으로 만든다.</param>
public sealed record NavTargets(string LabelKey, string Current, Func<ClusterOverview, IEnumerable<FindItem>> List,
    Func<object, string?, NavWindow> Create);

/// <summary>
///     관리 창 메뉴 위에서 다른 대상으로 — 누르면 찾아 고르고, 옆의 화살표(Alt+↑↓)로 하나씩 옮긴다. 옮길 곳이 없으면 숨는다.
///     지금 대상의 이름은 창 제목에 있어 여기에는 적지 않는다.
/// </summary>
internal sealed class NavTargetBar : UserControl
{
    private readonly ServerSession _session;
    private readonly NavTargets _targets;
    private readonly Button _pick;
    private readonly Button _previous;
    private readonly Button _next;
    private readonly FindList _find = new() { Hint = L.T("Shell_TargetHint"), [!WidthProperty] = TextScale.Size(340), [!MaxHeightProperty] = TextScale.Size(420) };
    private readonly Flyout _picker;
    private List<FindItem> _items = [];

    public NavTargetBar(ServerSession session, NavTargets targets, Action<FindItem> open)
    {
        _session = session;
        _targets = targets;
        _picker = new Flyout { Content = _find, Placement = PlacementMode.BottomEdgeAlignedLeft };
        _picker.Opened += (_, _) =>
        {
            _find.Start(targets.Current);
            _ = RefreshAsync(); // 이름·상태가 바뀌었을 수 있다 — 가진 목록을 먼저 보이고 새로 읽는다
        };
        _find.Chosen += item =>
        {
            _picker.Hide();
            open(item);
        };
        _pick = Flat(new Button { Content = L.T(targets.LabelKey), Flyout = _picker });
        _pick.HorizontalAlignment = HorizontalAlignment.Left;
        IconAssist.SetDropdown(_pick, true);
        _previous = Arrow("IconArrowUp", "Shell_TargetPrevious", -1);
        _next = Arrow("IconArrowDown", "Shell_TargetNext", 1);
        Grid.SetColumn(_previous, 1);
        Grid.SetColumn(_next, 2);
        Margin = new Thickness(10, 10, 16, 8); // 단추의 글자를 아래 내용과 맞춘다
        Content = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto,Auto"), Children = { _pick, _previous, _next } };
        // 끝에 닿아 꺼진 화살표에 네모 바탕이 생기지 않게
        Styles.Add(new Style(x => x.OfType<Button>().Class(":disabled").Template().OfType<Border>())
        {
            Setters = { new Setter(Border.BackgroundProperty, Brushes.Transparent) }
        });
        AttachedToVisualTree += async (_, _) =>
        {
            Show();
            if (session.Overview is null) await RefreshAsync();
        };

        Button Arrow(string icon, string label, int step)
        {
            var button = Flat(ActionBar.IconButton(L.T(label), icon, this, iconOnly: true));
            button.Margin = default;
            button.Click += (_, _) =>
            {
                if (Neighbor(step) is { } item) open(item);
            };
            return button;
        }

        static Button Flat(Button button)
        {
            button.Background = Brushes.Transparent;
            button.BorderThickness = default;
            button.Padding = new Thickness(6, 4);
            return button;
        }
    }

    /// <summary>목록 순서로 앞(-1)·뒤(1)의 것. 끝이면 null.</summary>
    public FindItem? Neighbor(int step)
    {
        var index = _items.FindIndex(item => item.Key == _targets.Current);
        return index < 0 ? null : _items.ElementAtOrDefault(index + step);
    }

    private async Task RefreshAsync()
    {
        try
        {
            await _session.ReadOverviewAsync();
            Show();
        }
        catch (Exception ex)
        {
            PresentationLog.Warn($"[관리 창] 대상 목록 조회 실패: {ex.Message}"); // 가진 목록으로 고른다
        }
    }

    private void Show()
    {
        if (_session.Overview is { } overview) _items = [.._targets.List(overview)];
        _find.Show(_items, _targets.Current);
        IsVisible = _session.Overview is null || _items.Exists(item => item.Key != _targets.Current);
        _previous.IsVisible = _next.IsVisible = !PlatformInfo.IsTouch; // 손가락은 목록에서 고르는 편이 쉽다
        _previous.IsEnabled = Neighbor(-1) is not null;
        _next.IsEnabled = Neighbor(1) is not null;
    }
}
