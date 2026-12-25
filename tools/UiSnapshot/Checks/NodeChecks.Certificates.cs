using Avalonia.Controls;
using Avalonia.Input.Platform;
using ProxmoxClient.UI.Localization;
using ProxmoxClient.UI.Services;
using ProxmoxClient.UI.Views.Node;
using ProxmoxClient.UI.Views.Shared;
using static UiSnapshot.Checks.Screen;

namespace UiSnapshot.Checks;

/// <summary>노드 인증서 — 만료 표시와 자세한 내용.</summary>
public static partial class NodeChecks
{
    private static async Task CertificatesAsync(CheckContext c)
    {
        await OpenNodeAsync(c, "pve1", "NodeTab_Certificates");
        c.WaitFor(() => TextBlocks(c).Any(t => t.Text == "pveproxy-ssl.pem"));
        c.Pump(300);
        c.Shot("certificates");
        var names = new[] { "pve-root-ca.pem", "pve-ssl.pem", "pveproxy-ssl.pem" };
        var rows = c.Desktop
            ? RowTexts(c, names).Select(row => $"{row[1]} {row[2]}").ToList()
            : names.Select(name => CardText(c, name)).ToList();
        c.Check("만료", "넉넉하면 정상, 3일 남으면 주의, 지났으면 만료됨", string.Join(" / ", rows),
            rows[0].Contains(L.T("Nh_CertValid")) && rows[0].Contains($"({L.T("Nh_DaysLeft", 3285)})")
            && rows[1].Contains(L.T("Nh_CertExpired")) && rows[1].Contains($"({L.T("Nh_DaysAgo", 2)})")
            && rows[2].Contains(L.T("Nh_CertExpiresSoon")) && rows[2].Contains($"({L.T("Nh_DaysLeft", 3)})"));
        var colors = new[] { "Nh_CertExpiresSoon", "Nh_CertExpired" }.Select(key => TextBlocks(c).First(t => t.Text == L.T(key)).Foreground).ToList();
        c.Check("만료 색", "주의는 노랑, 지났으면 빨강", string.Join(" / ", colors),
            colors.SequenceEqual([StatusChip.BrushOf(StatusLevel.Warning), StatusChip.BrushOf(StatusLevel.Error)]));

        OpenRow(c, "pveproxy-ssl.pem");
        c.WaitFor(() => Visible<CertificateView>(c).Any());
        c.Pump(300);
        c.Shot("certificate");
        var texts = Visible<TextBlock>(c).Select(t => t.Text ?? "").ToList();
        c.Check("자세한 내용", "주체·발급자·다른 이름·키·지문·원문을 우리말 이름으로", string.Join(" | ", texts.Where(t => t.Length is > 0 and < 60)),
            new[] { "Nh_CertStarts", "Nh_CertSubject", "Table_Issuer", "Table_San", "Nh_CertKey", "Table_Fingerprint", "Nh_CertPem" }.All(key => texts.Contains(L.T(key)))
            && texts.Contains("pve1.example.com\npve.example.com") && texts.Contains($"ECC {L.T("Nh_CertKeyBits", 384)}")
            && texts.Exists(t => t.StartsWith("-----BEGIN CERTIFICATE-----")));

        ClickAt(c, Visible<Button>(c).Where(b => LabelOf(b) == L.T("Common_Copy")).Last());
        c.Pump(300);
        var read = c.Window.Clipboard!.TryGetTextAsync();
        c.WaitFor(() => read.IsCompleted);
        var copied = read.Result;
        c.Check("원문 복사", "BEGIN 부터 END 까지", $"{copied?.Length}자", copied?.StartsWith("-----BEGIN") == true && copied.EndsWith("CERTIFICATE-----"));
        await BackAsync(c);
        c.Check("뒤로", "목록으로", $"{Visible<TableTab>(c).Count()}", Visible<TableTab>(c).Any());
    }
}
