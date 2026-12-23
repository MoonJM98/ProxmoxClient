using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using ProxmoxClient.Core.Models;
using ProxmoxClient.UI.Converters;
using ProxmoxClient.UI.Localization;
using ProxmoxClient.UI.Platform;
using ProxmoxClient.UI.Services;
using ProxmoxClient.UI.Views.Shared;

namespace ProxmoxClient.UI.Views.Datacenter;

/// <summary>Ceph 상태(데이터센터·노드) — 서버의 긴 JSON 대신 상태·경고 문장·OSD·용량. 원본은 단추로 본다.</summary>
public sealed class CephStatusTab : UserControl
{
    private readonly Func<Task<string>> _loadJson;
    private readonly StackPanel _body = new() { Spacing = 12 };
    private readonly PeriodicRefresher _refresher;
    private readonly Button _raw;
    private string _json = string.Empty;

    public CephStatusTab(Func<Task<string>> loadJson, string hintKey)
    {
        _loadJson = loadJson;
        _refresher = new PeriodicRefresher(TimeSpan.FromSeconds(10), ReloadAsync);
        AttachedToVisualTree += (_, _) =>
        {
            _refresher.Start();
            _ = _refresher.RefreshNowAsync();
        };
        DetachedFromVisualTree += (_, _) => _refresher.Stop();

        _raw = ActionBar.IconButton(L.T("Tables_CephRaw"), "IconFile", this);
        _raw.IsVisible = false;
        _raw.HorizontalAlignment = HorizontalAlignment.Left;
        _raw.Click += (_, _) => TextViewWindow.ShowModal(this, "Ceph", _json);
        Content = new ScrollViewer
        {
            Content = new StackPanel
            {
                Margin = PlatformInfo.IsDesktop ? new Thickness(20, 16) : new Thickness(12), Spacing = 12,
                Children =
                {
                    new TextBlock { Text = L.T(hintKey), Classes = { "subtle" }, TextWrapping = TextWrapping.Wrap },
                    _body, _raw
                }
            }
        };
    }

    /// <summary>"OSD 3/4 작동 · 1.2 TB / 6 TB 사용".</summary>
    internal static string Describe(CephStatus ceph)
    {
        return L.T("Tables_CephDetail", ceph.OsdsUp, ceph.Osds, Format.UsedOf(ceph.UsedBytes, ceph.TotalBytes));
    }

    public async Task ReloadAsync()
    {
        try
        {
            _json = await _loadJson();
            _raw.IsVisible = _json.StartsWith('{');
            _body.Children.Clear();
            if (_raw.IsVisible) Show(CephStatus.Parse(_json));
            else _body.Children.Add(Line(_json)); // Ceph 가 없다는 안내
        }
        catch (Exception ex)
        {
            _body.Children.Clear();
            _body.Children.Add(Line(ErrorText.Describe(ex)));
        }
    }

    private void Show(CephStatus ceph)
    {
        var level = StatusChip.LevelOf(ceph.Health);
        var status = new StackPanel { Spacing = 8 };
        status.Children.Add(new StackPanel
        {
            Orientation = Orientation.Horizontal, Spacing = 8,
            Children =
            {
                new Avalonia.Controls.Shapes.Ellipse { Classes = { "dot" }, Fill = Conv.LevelBrush(level) },
                new TextBlock { Text = StatusChip.NameOf(ceph.Health), Classes = { "headline" } }
            }
        });
        if (ceph.Warnings.Count == 0) status.Children.Add(Line(L.T("Tables_CephNoWarnings")));
        foreach (var warning in ceph.Warnings) status.Children.Add(Line(warning, Conv.LevelBrush(level)));

        var usage = new StackPanel { Spacing = 6, Children = { Line(Describe(ceph)) } };
        usage.Children.Add(new ProgressBar
        {
            Classes = { "usage" }, Value = Format.Ratio(ceph.UsedBytes, ceph.TotalBytes),
            Foreground = (IBrush)Conv.UsageBrush.Convert(Format.Ratio(ceph.UsedBytes, ceph.TotalBytes), typeof(IBrush), null,
                System.Globalization.CultureInfo.CurrentCulture)!
        });
        if (ceph.OsdsIn < ceph.Osds) usage.Children.Add(Line(L.T("Tables_CephOut", ceph.Osds - ceph.OsdsIn)));

        _body.Children.Add(new Border { Classes = { "card" }, Child = status });
        _body.Children.Add(new Border { Classes = { "card" }, Child = usage });
    }

    private static TextBlock Line(string text, IBrush? color = null)
    {
        var line = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap };
        if (color is not null) line.Foreground = color;
        return line;
    }
}
