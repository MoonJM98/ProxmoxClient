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

    /// <summary>
    ///     비밀 값에 붙이는 표시 — 비밀번호 관리 프로그램들과 같은 것이라 클립보드 기록(Windows 는 다른 PC 로 넘기기도)에
    ///     남지 않는다.
    /// </summary>
    private static readonly DataFormat<byte[]> SecretMark = DataFormat.CreateBytesPlatformFormat(
        OperatingSystem.IsWindows() ? "ExcludeClipboardContentFromMonitorProcessing"
        : OperatingSystem.IsMacOS() ? "org.nspasteboard.ConcealedType"
        : "x-kde-passwordManagerHint");

    /// <summary>비밀 값을 클립보드에 넣는 다른 길(Android) — 없으면 <see cref="SecretMark" /> 를 붙인다.</summary>
    public static Action<string>? SecretWriter { get; set; }

    /// <param name="told">넣은 뒤 알릴 말(없으면 '복사했습니다').</param>
    public static async Task SetTextAsync(string text, string? told = null)
    {
        if (TopLevel?.Clipboard is not { } clipboard || !await UseAsync(() => clipboard.SetTextAsync(text))) return;

        if (told is null) TellCopied(L.T("Common_Copied"));
        else AppServices.Dialogs.Toast(told);
    }

    /// <summary>복사했다고 알린다 — Android 13 부터는 운영체제가 알리므로 겹쳐 알리지 않는다.</summary>
    internal static void TellCopied(string text)
    {
        if (!OperatingSystem.IsAndroidVersionAtLeast(33)) AppServices.Dialogs.Toast(text);
    }

    /// <summary>비밀 값(토큰·키)을 클립보드에 — 기록과 복사 알림의 미리보기에 보이지 않게.</summary>
    public static async Task SetSecretAsync(string text)
    {
        if (TopLevel?.Clipboard is { } clipboard && await UseAsync(() => WriteSecretAsync(clipboard, text)))
            TellCopied(L.T("Common_Copied"));
    }

    private static Task WriteSecretAsync(IClipboard clipboard, string text)
    {
        if (SecretWriter is { } write)
        {
            write(text);
            return Task.CompletedTask;
        }

        var item = DataTransferItem.CreateText(text);
        item.Set(SecretMark, "secret"u8.ToArray());
        var data = new DataTransfer();
        data.Add(item);
        return clipboard.SetDataAsync(data);
    }

    /// <summary>비밀번호 관리 프로그램이 복사해 둔 것이다.</summary>
    internal static async Task<bool> HoldsSecretAsync(IClipboard clipboard)
    {
        return (await clipboard.GetDataFormatsAsync()).Contains(SecretMark);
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

    /// <summary>앱을 끝내도 복사한 것이 남게 한다 — Windows 에서는 앱이 들고 있다가 붙여 넣을 때 건넨다.</summary>
    internal static void KeepAfterExit()
    {
        if (OperatingSystem.IsWindows()) _ = OleFlushClipboard();
    }

    [DllImport("ole32.dll")]
    private static extern int OleFlushClipboard();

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
