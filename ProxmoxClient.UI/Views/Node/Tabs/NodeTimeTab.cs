using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using ProxmoxClient.Core.Api;
using ProxmoxClient.UI.Localization;
using ProxmoxClient.UI.Platform;
using ProxmoxClient.UI.Services;
using ProxmoxClient.UI.Views.Shared;

namespace ProxmoxClient.UI.Views.Node.Tabs;

/// <summary>노드의 시간 — 서버의 지금 시각과 이 기기와의 차이, 시간대.</summary>
public sealed class NodeTimeTab : UserControl
{
    /// <summary>이보다(초) 어긋나면 알린다 — 2단계 인증 코드가 30초마다 바뀐다.</summary>
    private const int MaxSkew = 30;

    private readonly ProxmoxApiClient _api;
    private readonly string _node;
    private readonly PeriodicRefresher _refresher;
    private readonly DispatcherTimer _clock;
    private readonly NoticeBar _notice = new();
    private readonly ProgressBar _loading = new() { IsIndeterminate = true };
    private readonly TextBlock _error = new()
        { TextWrapping = TextWrapping.Wrap, Foreground = StatusChip.BrushOf(StatusLevel.Error), IsVisible = false };
    private readonly TextBlock _server = new() { FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock _device = new() { TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock _difference = new() { TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock _zone = new() { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 12, 0) };
    private readonly Border _card = new()
    {
        Classes = { "card" }, IsVisible = false, [TextBlock.TextWrappingProperty] = TextWrapping.Wrap,
        HorizontalAlignment = PlatformInfo.IsDesktop ? HorizontalAlignment.Left : HorizontalAlignment.Stretch
    };
    private TimeSpan _skew; // 서버 시계 - 이 기기 시계
    private TimeSpan _offset; // 서버 시간대의 UTC 와의 차

    /// <param name="lacking">시간대를 바꾸는 데 모자란 권한.</param>
    public NodeTimeTab(ProxmoxApiClient api, string node, string? lacking)
    {
        _api = api;
        _node = node;
        _refresher = new PeriodicRefresher(TimeSpan.FromMinutes(1), LoadAsync);
        _clock = new DispatcherTimer(TimeSpan.FromSeconds(0.5), DispatcherPriority.Background, (_, _) => ShowClocks());
        _clock.Stop();

        var edit = ActionBar.IconButton(L.T("Nd_ChangeTimezone"), "IconPencil", this);
        edit.DisableWithout(lacking);
        edit.Click += async (_, _) => await ChangeZoneAsync();
        var zone = new WrapPanel
        {
            VerticalAlignment = VerticalAlignment.Center, [TextBlock.TextWrappingProperty] = TextWrapping.Wrap, Children = { _zone, edit }
        };
        if (lacking is not null && PlatformInfo.IsTouch) zone.Children.Add(PrivilegeTip.Line(lacking));

        _card.Child = NodeUi.Facts([("Nd_ServerTime", _server), ("Nd_DeviceTime", _device), ("Nd_TimeDifference", _difference), ("NodeTime_Timezone", zone)]);
        Content = new ScrollViewer
        {
            Content = new StackPanel
            {
                Classes = { "body" }, Margin = PageMargin.All, Spacing = 12,
                Children = { _loading, _notice, _error, _card }
            }
        };
        AttachedToVisualTree += (_, _) =>
        {
            _refresher.Start();
            _clock.Start();
            _ = _refresher.RefreshNowAsync();
        };
        DetachedFromVisualTree += (_, _) =>
        {
            _refresher.Stop();
            _clock.Stop();
        };
    }

    private async Task LoadAsync()
    {
        try
        {
            var asked = DateTimeOffset.UtcNow;
            var time = await _api.GetNodeSectionAsync(_node, "time");
            var answered = DateTimeOffset.UtcNow;
            var seconds = long.Parse(time["time"], CultureInfo.InvariantCulture);
            // 서버는 초까지만 알리고, 그 시각은 묻고 답하는 사이의 어디쯤이다 — 둘 다 가운데로 본다
            _skew = DateTimeOffset.FromUnixTimeSeconds(seconds).AddSeconds(0.5) - (asked + (answered - asked) / 2);
            _offset = TimeSpan.FromSeconds(long.Parse(time["localtime"], CultureInfo.InvariantCulture) - seconds); // 시간대가 이미 더해져 온다
            _zone.Text = time["timezone"];
            ShowDifference((int)Math.Round(_skew.TotalSeconds));
            ShowClocks();
            _card.IsVisible = true;
            _error.IsVisible = false;
        }
        catch (Exception ex)
        {
            _error.Text = ErrorText.Describe(ex);
            _error.IsVisible = true;
        }

        _loading.IsVisible = false;
    }

    private void ShowDifference(int seconds)
    {
        var amount = Format.Duration(TimeSpan.FromSeconds(Math.Abs(seconds)));
        _difference.Text = seconds switch
        {
            >= -1 and <= 1 => L.T("Nd_TimeSame"),
            > 0 => L.T("Nd_ServerAhead", amount),
            _ => L.T("Nd_ServerBehind", amount)
        };
        var isWrong = Math.Abs(seconds) > MaxSkew;
        if (isWrong) _difference.Foreground = StatusChip.BrushOf(StatusLevel.Warning);
        else _difference.ClearValue(TextBlock.ForegroundProperty);
        _notice.Text = isWrong ? L.T("Nd_TimeSkewed", amount) : null;
    }

    private void ShowClocks()
    {
        var now = DateTimeOffset.Now;
        _server.Text = Text((now + _skew).ToOffset(_offset));
        _device.Text = Text(now);

        static string Text(DateTimeOffset time) => time.ToString("yyyy-MM-dd HH:mm:ss 'UTC'zzz", CultureInfo.InvariantCulture);
    }

    private async Task ChangeZoneAsync()
    {
        var now = _zone.Text!;
        var done = await ActionHelpers.SubmitAsync(this, "Nd_ChangeTimezone",
        [
            new FormField
            {
                Key = "timezone", LabelKey = "NodeTime_Timezone", Required = true, Initial = now, Hint = L.T("Nd_TimezoneHint"),
                Choices = [.. TimeZoneNames.All.Select(zone => (zone, zone.Replace('_', ' ') is var words && words == zone ? zone : $"{zone} · {words.Split('/')[^1]}"))],
                Check = zone => zone == now || TimeZoneNames.All.Contains(zone) ? null : L.T("Nd_UnknownTimezone")
            }
        ], values => _api.UpdateNodeSectionAsync(_node, "time", values), "Nd_TimezoneChanged");
        if (done is null) return;

        AppServices.Dialogs.Toast(done);
        await _refresher.RefreshNowAsync();
    }
}
