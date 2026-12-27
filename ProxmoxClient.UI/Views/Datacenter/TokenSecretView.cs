using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using ProxmoxClient.UI.Localization;
using ProxmoxClient.UI.Services;
using ProxmoxClient.UI.Views.Shared;

namespace ProxmoxClient.UI.Views.Datacenter;

/// <summary>새 API 토큰의 비밀 값 — 닫으면 다시 볼 수 없어, 복사하지 않고 닫으려 하면 한 번 묻는다.</summary>
internal sealed class TokenSecretView : UserControl, IDismissible
{
    private bool _copied;

    private TokenSecretView(string tokenId, string secret)
    {
        var close = new Button { Content = L.T("Common_Close"), MinWidth = 88, HorizontalAlignment = HorizontalAlignment.Right };
        close.Click += (_, _) => Dismiss();

        Content = new ScrollViewer
        {
            Content = new StackPanel
            {
                Margin = new Thickness(20, 18, 20, 16), Spacing = 14,
                Children =
                {
                    new TextBlock { Text = L.T("DcTokens_SecretTitle"), Classes = { "headline" } },
                    new TextBlock { Text = L.T("Sec_SecretOnce"), TextWrapping = TextWrapping.Wrap, Foreground = RowDetailSheet.Brush("BrushWarn") },
                    CopyBox.Create("Sec_TokenId", tokenId),
                    CopyBox.Create("DcTokens_SecretTitle", secret, () => _copied = true, secret: true),
                    CopyBox.Create("Sec_TokenHeader", $"PVEAPIToken={tokenId}={secret}", () => _copied = true, secret: true),
                    close
                }
            }
        };
    }

    /// <summary>화면 위에 띄우고 닫힐 때까지 기다린다.</summary>
    public static Task ShowAsync(string tokenId, string secret)
    {
        return AppServices.Dialogs.ShowSheetAsync(new TokenSecretView(tokenId, secret));
    }

    public async void Dismiss()
    {
        if (_copied || await Ask.ConfirmAsync(L.T("Sec_SecretNotCopied"), L.T("DcTokens_SecretTitle"), destructive: true))
            AppServices.Dialogs.CloseSheet(this);
    }
}
