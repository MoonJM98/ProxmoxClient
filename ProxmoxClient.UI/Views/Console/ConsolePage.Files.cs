using ProxmoxClient.Core.Files;
using ProxmoxClient.UI.Localization;
using ProxmoxClient.UI.Services;
using ProxmoxClient.UI.ViewModels;
using ProxmoxClient.UI.Views.Files;

namespace ProxmoxClient.UI.Views.Console;

/// <summary>그림·파일을 게스트에 올리기 — 메뉴로 고르거나 원격 화면에 끌어다 놓는다. 글을 놓으면 붙여넣기와 같다.</summary>
public sealed partial class ConsolePage
{
    private const int MaxListedPaths = 3;

    private async Task PickFilesAsync()
    {
        await UploadAsync(await LocalFile.PickAsync(this, L.T("Transfer_Title")));
    }

    /// <summary>[클립보드의 그림·파일 올리기]</summary>
    private async Task UploadCopiedAsync()
    {
        if (DeviceClipboard is not { } clipboard || await ClipboardHelper.ReadAsync(clipboard, withText: false) is not { } copied) return;

        if (copied.Files.Count > 0) await UploadAsync(copied.Files);
        else AppServices.Dialogs.Toast(L.T("Rem_NothingToUpload"));
    }

    /// <summary>올리고 게스트에서의 경로를 알린다.</summary>
    private async Task UploadAsync(IReadOnlyList<LocalFile> files)
    {
        if (_vm is not { } vm) return;

        var paths = await vm.Uploads.SendAsync(files, Navigator.For(this));
        FocusScreen();
        if (paths.Count == 0) return;

        var listed = paths.Count > MaxListedPaths
            ? paths.Take(MaxListedPaths).Append(L.T("Transfer_More", paths.Count - MaxListedPaths))
            : paths;
        var text = string.Join(' ', paths.Select(GuestPaths.Quote));
        _note.Keep($"{L.T("Rem_Uploaded")}\n{string.Join('\n', listed)}",
            (L.T("GuestFiles_CopyPath"), () => CopyPathAsync(text)), (L.T("Rem_TypePath"), TypePathAsync));

        async Task TypePathAsync()
        {
            if (await TypeAsync(text)) _note.Release();
        }
    }

    /// <summary>경로를 이 기기의 클립보드에, 게스트와 이어져 있으면 게스트에도 — 게스트에서 바로 붙여넣게.</summary>
    private async Task CopyPathAsync(string path)
    {
        if (_vm is { IsConnected: true } vm && await vm.Clipboard == ClipboardLink.Linked) await SendToGuestAsync(path);
        await CopyHereAsync(path);
    }
}
