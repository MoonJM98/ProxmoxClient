using System.Collections.ObjectModel;
using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using ProxmoxClient.Core.Models;
using ProxmoxClient.UI.Localization;
using ProxmoxClient.UI.Platform;
using ProxmoxClient.UI.Services;
using ProxmoxClient.UI.ViewModels;

namespace ProxmoxClient.UI.Views.Node;

/// <summary>사용량 한 줄 — 막대와 글자.</summary>
public sealed record NodeUsageLine(string Label, double Percent, string Text);

/// <summary>정보 한 줄.</summary>
/// <param name="CanCopy">검색하거나 남에게 보낼 만한 값(버전·커널·CPU) — [복사]를 붙인다.</param>
public sealed record NodeInfoLine(string Label, string Value, bool CanCopy = false);

/// <summary>노드의 사용량과 정보 — PC 메인의 노드 탭, 노드 관리의 요약, 휴대폰 노드 화면이 함께 쓴다.</summary>
public partial class NodeStatusView : UserControl
{
    public static readonly StyledProperty<PveNodeStatus?> StatusProperty =
        AvaloniaProperty.Register<NodeStatusView, PveNodeStatus?>(nameof(Status));

    private readonly ObservableCollection<NodeInfoLine> _info = [];

    public NodeStatusView()
    {
        InitializeComponent();
        // 누르는 넓이는 두고 줄 높이만 글자에 맞춘다 — 손가락은 위아래 줄의 단추와 헷갈리지 않을 만큼 벌린다
        Resources["CopyMargin"] = new Thickness(0, PlatformInfo.IsTouch ? -6 : -10);
        Info.ItemsSource = _info;
        Show(null);
    }

    /// <summary>아직 읽지 않았으면 null — 값 자리에 줄표를 보인다.</summary>
    public PveNodeStatus? Status
    {
        get => GetValue(StatusProperty);
        set => SetValue(StatusProperty, value);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == StatusProperty) Show(Status);
    }

    private void Show(PveNodeStatus? s)
    {
        Usage.ItemsSource = UsageLines(s);
        var lines = s is null
            ? new[] { "Node_Load", "Node_Uptime", "Nh_CpuModel", "MainWindow_46", "Nh_PveVersion" }.Select(key => new NodeInfoLine(L.T(key), "-"))
            : InfoLines(s).Where(line => line.Value.Length > 0); // 옛 서버가 주지 않는 값은 줄을 뺀다
        CollectionSync.Sync(_info, lines.ToList(), line => line.ToString(), (_, _) => { }); // 몇 초마다 다시 읽는 동안 누르던 [복사]가 사라지지 않게 같은 줄은 둔다
    }

    private async void OnCopy(object? sender, RoutedEventArgs e)
    {
        await ClipboardHelper.SetTextAsync(((NodeInfoLine)((Control)sender!).DataContext!).Value);
    }

    private static List<NodeUsageLine> UsageLines(PveNodeStatus? s)
    {
        var lines = new List<NodeUsageLine>
        {
            new("CPU", s?.CpuUsagePercent ?? 0,
                s is null ? "-" : L.T("Node_CpuText", Format.Percent(s.CpuUsagePercent), s.CpuCores, s.CpuSockets)),
            Used("Common_Memory", s?.MemUsedBytes, s?.MemTotalBytes),
            Used("Node_Swap", s?.SwapUsedBytes, s?.SwapTotalBytes),
            Used("Node_RootFs", s?.RootFsUsedBytes, s?.RootFsTotalBytes)
        };
        if (s?.IoWaitPercent is { } wait) lines.Insert(1, new NodeUsageLine(L.T("Nh_IoWait"), wait, Format.Percent(wait)));
        return lines;

        static NodeUsageLine Used(string key, long? used, long? total) =>
            new(L.T(key), Format.Ratio(used ?? 0, total ?? 0), total is null ? "-" : Format.UsedOf(used ?? 0, total.Value));
    }

    private static IEnumerable<NodeInfoLine> InfoLines(PveNodeStatus s)
    {
        yield return new(L.T("Node_Load"),
            string.Create(CultureInfo.CurrentCulture, $"{s.LoadAverage1:0.00} · {s.LoadAverage5:0.00} · {s.LoadAverage15:0.00}"));
        yield return new(L.T("Node_Uptime"), Format.Uptime(s.UptimeSeconds));
        yield return new(L.T("Nh_CpuModel"), s.CpuModel, true);
        yield return new(L.T("MainWindow_46"), s.KernelVersion, true);
        yield return new(L.T("Nh_PveVersion"), s.PveVersion, true);
        yield return new(L.T("Nh_BootMode"), s.BootMode switch
        {
            "" => string.Empty,
            "efi" => s.SecureBoot ? $"UEFI · {L.T("Nh_SecureBoot")}" : "UEFI",
            "legacy-bios" => L.T("Nh_LegacyBios"),
            var other => other
        });
        yield return new(L.T("Nh_KsmShared"), s.KsmSharedBytes > 0 ? Format.Bytes(s.KsmSharedBytes) : string.Empty);
    }
}
