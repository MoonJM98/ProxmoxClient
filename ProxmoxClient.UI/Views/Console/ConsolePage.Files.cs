using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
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

    private readonly DropHint _dropHint = new();

    private async Task PickFilesAsync()
    {
        await UploadAsync(await LocalFile.PickAsync(this, L.T("Transfer_Title")));
    }

    /// <summary>[클립보드의 그림·파일 올리기]</summary>
    private async Task UploadCopiedAsync()
    {
        if (DeviceClipboard is not { } clipboard) return;

        var files = await LocalFile.CopiedFilesAsync(clipboard);
        if (files.Count == 0) files = await LocalFile.CopiedPictureAsync(clipboard);
        if (files.Count > 0) await UploadAsync(files);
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
        _note.Show($"{L.T("Rem_Uploaded")}\n{string.Join('\n', listed)}", null,
            (L.T("GuestFiles_CopyPath"), () => UseClipboardAsync(() => CopyPathAsync(text))), (L.T("Rem_TypePath"), () => TypeAsync(text)));
    }

    /// <summary>경로를 이 기기의 클립보드에, 게스트와 이어져 있으면 게스트에도 — 게스트에서 바로 붙여넣게.</summary>
    private async Task CopyPathAsync(string path)
    {
        if (_vm is { IsConnected: true } vm && await vm.Clipboard == ClipboardLink.Linked) await SendToGuestAsync(path);
        await ClipboardHelper.SetTextAsync(path);
    }

    private void AcceptDrops(Control screen)
    {
        DragDrop.SetAllowDrop(screen, true);
        DragDrop.AddDragOverHandler(screen, OnDragOver);
        DragDrop.AddDragLeaveHandler(screen, (_, _) => _dropHint.Show(null));
        DragDrop.AddDropHandler(screen, OnDrop);
    }

    private void OnDragOver(object? sender, DragEventArgs e)
    {
        var data = e.DataTransfer;
        var isFile = data.Contains(DataFormat.File) || !data.Contains(DataFormat.Text) && data.Contains(DataFormat.Bitmap);
        var accepts = _vm is { IsConnected: true } && !IsTyping && (isFile || data.Contains(DataFormat.Text));
        e.DragEffects = accepts ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
        _dropHint.Show(!accepts ? null : isFile ? L.T("Transfer_Drop", _vm!.Uploads.Place) : L.T("Transfer_DropText"));
    }

    private async void OnDrop(object? sender, DragEventArgs e)
    {
        e.Handled = true;
        _dropHint.Show(null);
        if (_vm is not { IsConnected: true } || IsTyping) return;

        if (e.DataTransfer.TryGetFiles() is { Length: > 0 } items) await UploadAsync(await LocalFile.FromAsync(items));
        else if (e.DataTransfer.TryGetText() is { Length: > 0 } text) await PasteTextAsync(text);
        else if (e.DataTransfer.TryGetBitmap() is { } picture) await UploadAsync([await LocalFile.FromAsync(picture)]);
        FocusScreen();
    }
}
