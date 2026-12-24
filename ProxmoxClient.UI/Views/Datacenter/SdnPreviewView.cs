using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using ProxmoxClient.Core.Api;
using ProxmoxClient.UI.Localization;
using ProxmoxClient.UI.Platform;
using ProxmoxClient.UI.Services;
using ProxmoxClient.UI.Views.Shared;

namespace ProxmoxClient.UI.Views.Datacenter;

/// <summary>SDN 적용 미리 보기 — 고른 노드의 FRR·네트워크 설정이 어떻게 바뀌는지. 더해지는 줄은 초록, 빠지는 줄은 빨강.</summary>
public sealed class SdnPreviewView : UserControl
{
    private readonly ProxmoxApiClient _api;
    private readonly ComboBox _node = new() { MinWidth = 220 };
    private readonly NoticeBar _notice = new() { IsError = true, Margin = new Thickness(PageMargin.Side, 0, PageMargin.Side, 12) };
    private readonly TextBlock _status = new() { Classes = { "subtle" }, Margin = new Thickness(PageMargin.Side, 0), Text = L.T("StorageGraph_Loading") };
    private readonly SelectableTextBlock _frr = DiffText();
    private readonly SelectableTextBlock _interfaces = DiffText();
    private readonly Control _diffs;

    public SdnPreviewView(ProxmoxApiClient api)
    {
        _api = api;
        _node.HorizontalAlignment = PlatformInfo.IsDesktop ? HorizontalAlignment.Left : HorizontalAlignment.Stretch;
        _node.SelectionChanged += async (_, _) => await LoadAsync();
        _diffs = PlatformInfo.IsDesktop
            ? new UniformGrid { Columns = 1, Children = { Section("Sec_SdnFrr", _frr), Section("Sec_SdnInterfaces", _interfaces) } }
            : new SubTabsView([("Sec_SdnFrr", () => Scroll(_frr)), ("Sec_SdnInterfaces", () => Scroll(_interfaces))]);
        _diffs.IsVisible = false;

        var label = new TextBlock
            { Text = L.T("Table_Node"), Classes = { "subtle" }, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 0) };
        DockPanel.SetDock(label, Dock.Left);
        var bar = new DockPanel { Margin = PageMargin.All, Children = { label, _node } };
        DockPanel.SetDock(bar, Dock.Top);
        DockPanel.SetDock(_notice, Dock.Top);
        DockPanel.SetDock(_status, Dock.Top);
        Content = new DockPanel { Children = { bar, _notice, _status, _diffs } };
        AttachedToVisualTree += async (_, _) =>
        {
            if (_node.ItemCount == 0) await LoadNodesAsync();
        };
    }

    private async Task LoadNodesAsync()
    {
        try
        {
            var nodes = (await _api.GetNodesAsync()).Where(n => n.IsOnline).Select(n => n.Node).Order().ToList();
            var local = await LocalNodeAsync();
            _node.ItemsSource = nodes;
            _node.SelectedItem = nodes.Find(n => n == local) ?? nodes.FirstOrDefault();
        }
        catch (Exception ex)
        {
            ShowError(ex, LoadNodesAsync);
        }
    }

    /// <summary>지금 접속한 노드. 클러스터를 볼 권한이 없으면 모른다.</summary>
    private async Task<string?> LocalNodeAsync()
    {
        try
        {
            return (await _api.Cluster.StatusAsync()).FirstOrDefault(r => r.GetValueOrDefault("local") == "1")?["name"];
        }
        catch (ProxmoxApiException)
        {
            return null;
        }
    }

    private async Task LoadAsync()
    {
        if (_node.SelectedItem is not string node) return;

        _notice.Text = null;
        _diffs.IsVisible = false;
        _status.Text = L.T("StorageGraph_Loading");
        _status.IsVisible = true;
        try
        {
            var (frr, interfaces) = await _api.Sdn.DryRunAsync(node);
            if (_node.SelectedItem as string != node) return; // 읽는 사이 다른 노드를 골랐다

            _status.Text = L.T("Sec_SdnNoChangeOnNode");
            _status.IsVisible = frr.Length + interfaces.Length == 0;
            _diffs.IsVisible = !_status.IsVisible;
            Show(_frr, frr);
            Show(_interfaces, interfaces);
        }
        catch (Exception ex)
        {
            if (_node.SelectedItem as string == node) ShowError(ex, LoadAsync);
        }
    }

    private void ShowError(Exception ex, Func<Task> again)
    {
        var retry = new Button { Content = L.T("Tables_Retry") };
        retry.Click += async (_, _) => await again();
        _notice.Buttons = [retry];
        _notice.Text = ex is ProxmoxApiException { StatusCode: 403 } ? L.T("Sec_SdnPreviewDenied") : ErrorText.Describe(ex);
        _status.Text = null;
    }

    private static void Show(SelectableTextBlock target, string diff)
    {
        target.Inlines = [];
        if (diff.Length == 0) target.Inlines.Add(new Run(L.T("Sec_SdnNoChange")) { Foreground = StatusChip.BrushOf(StatusLevel.Neutral) });
        foreach (var line in diff.TrimEnd().ReplaceLineEndings("\n").Split('\n'))
        {
            var run = new Run(line + "\n");
            if (LevelOf(line) is { } level) run.Foreground = StatusChip.BrushOf(level);
            target.Inlines.Add(run);
        }
    }

    private static StatusLevel? LevelOf(string line)
    {
        return line switch
        {
            _ when line.StartsWith("--- ") || line.StartsWith("+++ ") || line.StartsWith("@@") => StatusLevel.Neutral,
            ['+', ..] => StatusLevel.Good,
            ['-', ..] => StatusLevel.Error,
            _ => null
        };
    }

    private static SelectableTextBlock DiffText()
    {
        return new SelectableTextBlock { FontFamily = AppFonts.MonoText, [!TextBlock.FontSizeProperty] = TextScale.Font(13) };
    }

    private static DockPanel Section(string titleKey, SelectableTextBlock text)
    {
        var title = new TextBlock { Text = L.T(titleKey), Classes = { "section" }, Margin = new Thickness(PageMargin.Side, 0) };
        DockPanel.SetDock(title, Dock.Top);
        return new DockPanel { Children = { title, Scroll(text) } };
    }

    private static Border Scroll(SelectableTextBlock text)
    {
        return new Border
        {
            Classes = { "FormPanel" }, Padding = new Thickness(10, 8), Margin = new Thickness(PageMargin.Side, 6, PageMargin.Side, 12),
            Child = new ScrollViewer { HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, Content = text }
        };
    }
}
