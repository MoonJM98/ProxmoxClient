using System.Runtime.InteropServices;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using ProxmoxClient.UI.Localization;
using ProxmoxClient.UI.Services;
using ProxmoxClient.UI.Views.Files;

namespace ProxmoxClient.UI.Views;

public static class ClipboardHelper
{
    /// <summary>셸이 붙은 최상위 — 클립보드는 여기서 얻는다.</summary>
    internal static TopLevel? TopLevel { get; set; }

    /// <param name="told">넣은 뒤 알릴 말(없으면 '복사했습니다').</param>
    public static async Task SetTextAsync(string text, string? told = null)
    {
        if (TopLevel?.Clipboard is { } clipboard && await UseAsync(() => clipboard.SetTextAsync(text)))
            AppServices.Dialogs.Toast(told ?? L.T("Common_Copied"));
    }

    /// <summary>클립보드로 하는 일 — 다른 프로그램이 클립보드를 잡고 있으면(Windows) 그만두고 알린다. 다 했으면 true.</summary>
    internal static async Task<bool> UseAsync(Func<Task> work)
    {
        try
        {
            await work();
            return true;
        }
        catch (Exception ex) when (IsBusy(ex))
        {
            AppServices.Dialogs.Toast(L.T("Common_ClipboardBusy"));
            return false;
        }
    }

    internal static bool IsBusy(Exception ex) => ex is ExternalException or TimeoutException;

    /// <summary>
    ///     클립보드에 있는 것 — 파일, 글, 그림 순으로 하나. 표 계산 앱은 글과 그림을 함께 복사해 두므로 글이 먼저다.
    ///     읽지 못했으면 까닭을 알리고 null.
    /// </summary>
    internal static async Task<Copied?> ReadAsync(IClipboard clipboard, bool withText = true)
    {
        Copied? copied = null;
        await UseAsync(async () =>
        {
            if (await clipboard.TryGetFilesAsync() is { Length: > 0 } items)
            {
                if (await LocalFile.FromAsync(items) is { Count: > 0 } files) copied = new Copied(files, null); // 없으면 까닭을 알린 뒤다
                return;
            }

            var text = withText ? await clipboard.TryGetTextAsync() : null;
            if (!string.IsNullOrEmpty(text)) copied = new Copied([], text);
            else if (await clipboard.TryGetBitmapAsync() is { } picture) copied = new Copied([await LocalFile.FromAsync(picture)], null);
            else if (!(await clipboard.GetDataFormatsAsync()).Contains(DataFormat.Bitmap)) copied = new Copied([], null);
            else AppServices.Dialogs.Toast(L.T("Common_PictureUnreadable")); // Android: 복사한 앱이 읽을 권한을 주지 않았다
        });
        return copied;
    }
}

/// <summary>클립보드에서 읽은 것 — 파일(그림도 파일로)이나 글. 아무것도 없으면 둘 다 비어 있다.</summary>
internal sealed record Copied(IReadOnlyList<LocalFile> Files, string? Text);
