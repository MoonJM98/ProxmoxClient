using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using ProxmoxClient.UI.Localization;
using ProxmoxClient.UI.Services;
using ProxmoxClient.UI.Views.Shared;

namespace ProxmoxClient.UI.Views.Storage;

/// <summary>서버가 만든 백업 암호화 키 — 잃으면 백업을 복원할 수 없으므로, 복사하거나 파일로 저장해야 닫힌다.</summary>
internal sealed class EncryptionKeyView : UserControl, IDismissible
{
    private readonly Button _close = new() { Content = L.T("Common_Close"), MinWidth = 88, IsEnabled = false };

    private EncryptionKeyView(string fileName, string key)
    {
        _close.Click += (_, _) => Dismiss();
        var save = new Button { Content = L.T("Rs_KeySave"), HorizontalAlignment = HorizontalAlignment.Left };
        save.Click += async (_, _) =>
        {
            if (await TextFile.SaveAsync(this, key, fileName, "enc")) _close.IsEnabled = true;
        };
        var first = new TextBlock { Text = L.T("Rs_KeyKeepFirst"), Classes = { "subtle" }, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
        first.Bind(IsVisibleProperty, _close.GetObservable(IsEnabledProperty, enabled => !enabled));
        DockPanel.SetDock(_close, Dock.Right);

        Content = new ScrollViewer
        {
            Content = new StackPanel
            {
                Margin = new Thickness(20, 18, 20, 16), Spacing = 14,
                Children =
                {
                    new TextBlock { Text = L.T("Rs_KeyTitle"), Classes = { "headline" }, TextWrapping = TextWrapping.Wrap },
                    new TextBlock { Text = L.T("Rs_KeyOnce"), TextWrapping = TextWrapping.Wrap, Foreground = RowDetailSheet.Brush("BrushWarn") },
                    CopyBox.Create("Rs_EncryptionKey", key, () => _close.IsEnabled = true, secret: true),
                    save,
                    new DockPanel { Children = { _close, first } }
                }
            }
        };
    }

    /// <param name="fileName">권하는 파일 이름(확장자 없이).</param>
    public static Task ShowAsync(string fileName, string key)
    {
        return AppServices.Dialogs.ShowSheetAsync(new EncryptionKeyView(fileName, key));
    }

    public void Dismiss()
    {
        if (_close.IsEnabled) AppServices.Dialogs.CloseSheet(this);
        else AppServices.Dialogs.Toast(L.T("Rs_KeyKeepFirst"));
    }
}
