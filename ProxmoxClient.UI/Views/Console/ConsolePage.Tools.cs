using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Platform.Storage;
using ProxmoxClient.UI.Localization;
using ProxmoxClient.UI.Services;
using ProxmoxClient.UI.Views.Shared;

namespace ProxmoxClient.UI.Views.Console;

/// <summary>콘솔의 화면 저장과 손가락 조작 안내.</summary>
public sealed partial class ConsolePage
{
    // ------------------------------------------------------------- 화면 저장

    /// <summary>마지막으로 받은 원격 화면(원래 해상도) — 끊긴 뒤에도 남아 있다. 받은 적이 없으면 알리고 null.</summary>
    private Bitmap? CaptureScreen()
    {
        if (_vm?.Vnc is not { Framebuffer: { Length: > 0 } pixels, Width: var width, Height: var height } ||
            pixels.Length < width * height * 4)
        {
            AppServices.Dialogs.Toast(L.T("Con_NoScreen"));
            return null;
        }

        var image = new WriteableBitmap(new PixelSize(width, height), new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Opaque);
        using var target = image.Lock();
        for (var y = 0; y < height; y++)
            Marshal.Copy(pixels, y * width * 4, target.Address + y * target.RowBytes, width * 4);
        return image;
    }

    private async Task SaveScreenAsync()
    {
        using var image = CaptureScreen();
        if (image is not null)
            await FileSaver.SaveAsync(this, _vm!.Guest.Name, FilePickerFileTypes.ImagePng, "png", stream => image.Save(stream, PngBitmapEncoderOptions.Default));
    }

    private async Task CopyScreenAsync()
    {
        var image = CaptureScreen(); // 클립보드가 나중에 읽으므로 여기서 지우지 않는다
        if (image is null || TopLevel.GetTopLevel(this)?.Clipboard is not { } clipboard) return;

        if (await ClipboardHelper.UseAsync(() => clipboard.SetBitmapAsync(image))) AppServices.Dialogs.Toast(L.T("Con_ImageCopied"));
    }

    // ------------------------------------------------------------- 조작 안내

    /// <summary>손가락 조작 안내 — 터치 기기에서 처음 연결했을 때 한 번 저절로, 그 뒤로는 메뉴에서.</summary>
    private async Task ShowGuideAsync()
    {
        if (Navigator.For(this).CurrentPage != this) return; // 연결되는 사이 떠났다 — 다른 화면을 덮는다

        if (!_settings.TouchGuideShown) await ConsoleMemory.SaveAsync(s => s with { TouchGuideShown = true });

        await AppServices.Dialogs.ShowSheetAsync(new RowDetailSheet(L.T("Con_Guide"), null, StatusLevel.Neutral,
        [
            (L.T("Con_GuideMenu"), L.T("Con_GuideMenuDo")),
            (L.T("Con_GuideTap"), L.T("Con_GuideTapDo")),
            (L.T("Con_GuideDrag"), L.T("Con_GuideDragDo")),
            (L.T("Rem_GuideTapDrag"), L.T("Rem_GuideTapDragDo")),
            (L.T("Con_GuideTwoTap"), L.T("Con_GuideTwoTapDo")),
            (L.T("Con_GuideHold"), L.T("Con_GuideHoldDo")),
            (L.T("Con_GuideTwoDrag"), L.T("Con_GuideTwoDragDo")),
            (L.T("Con_GuidePinch"), L.T("Con_GuidePinchDo")),
            (L.T("Con_GuideThreeTap"), L.T("Con_GuideThreeTapDo")),
            (L.T("Rem_Hold"), L.T("Rem_HoldTip"))
        ], [], []));
    }
}
