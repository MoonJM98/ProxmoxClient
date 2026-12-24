using Avalonia.Controls;
using ProxmoxClient.Presentation.Node;
using ProxmoxClient.UI.Localization;
using ProxmoxClient.UI.Services;
using ProxmoxClient.UI.Views.Shared;

namespace ProxmoxClient.UI.Views.Node;

/// <summary>노드 인증서의 자세한 내용 — 목록에 이미 있는 값이라 새로 읽지 않는다.</summary>
public partial class CertificateView : UserControl
{
    public CertificateView()
    {
        InitializeComponent();
        Body.Margin = PageMargin.All;
        Scroll.Content = null;
        Scroll.Content = new LeftColumn(Body, 900); // 넓은 창에서도 [복사]가 글에서 멀어지지 않게
        Fingerprint.FontFamily = Pem.FontFamily = AppFonts.MonoText;
        CopyFingerprint.Click += async (_, _) => await ClipboardHelper.SetTextAsync(Fingerprint.Text!);
        CopyPem.Click += async (_, _) => await ClipboardHelper.SetTextAsync(Pem.Text!);
    }

    public static void Show(IReadOnlyDictionary<string, string> certificate)
    {
        var view = new CertificateView();
        view.Fill(certificate);
        _ = AppServices.Navigator.PushViewAsync(L.T("Nh_CertTitle", certificate.GetValueOrDefault("filename", "")), view);
    }

    private void Fill(IReadOnlyDictionary<string, string> certificate)
    {
        var state = CertificateInfo.State(certificate, DateTimeOffset.UtcNow);
        State.Content = StatusChip.Create(CertificateInfo.StateName(state), StatusChip.LevelOf(state));
        Details.ItemsSource = CertificateInfo.Details(certificate).Select(line => new NodeInfoLine(L.T(line.LabelKey), line.Value));
        Fingerprint.Text = certificate.GetValueOrDefault("fingerprint");
        FingerprintCard.IsVisible = Fingerprint.Text?.Length > 0;
        Pem.Text = certificate.GetValueOrDefault("pem")?.Trim();
        PemCard.IsVisible = Pem.Text?.Length > 0;
    }
}
