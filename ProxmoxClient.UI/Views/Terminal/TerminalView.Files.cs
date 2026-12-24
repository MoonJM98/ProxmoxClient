using Avalonia.Controls;
using Avalonia.Input;
using ProxmoxClient.Core.Files;
using ProxmoxClient.UI.Localization;
using ProxmoxClient.UI.Services;
using ProxmoxClient.UI.Views.Files;

namespace ProxmoxClient.UI.Views.Terminal;

/// <summary>
///     그림·파일 붙여넣기와 끌어다 놓기 — 원격 프로그램은 이 기기의 클립보드를 볼 수 없으므로 올린 뒤 그곳의 경로를 넣는다.
///     Claude Code 는 붙여넣은 그림 경로를 첨부로 바꾼다.
/// </summary>
public sealed partial class TerminalView
{
    private readonly DropHint _dropHint = new();

    /// <summary>파일들을 원격에 올리고 그곳의 경로를 돌려준다(그만뒀거나 실패했으면 빈 목록).</summary>
    internal Func<IReadOnlyList<LocalFile>, Task<IReadOnlyList<string>>>? Upload { get; set; }

    /// <summary>끌어온 파일을 놓으면 올라갈 곳. 지금 보낼 수 없으면 null.</summary>
    internal Func<string?>? DropPlace { get; set; }

    /// <summary>붙여넣기 — 글은 넣고 그림·파일은 올린다. 붙여넣을 것이 없으면 false(읽지 못했으면 이미 알렸으므로 true).</summary>
    /// <param name="withText">Claude Code 의 그림 붙여넣기 키(Alt+V)는 글을 넣지 않는다.</param>
    public async Task<bool> PasteFromClipboardAsync(bool withText = true)
    {
        if (TopLevel.GetTopLevel(this)?.Clipboard is not { } clipboard) return false;
        if (await ClipboardHelper.ReadAsync(clipboard, withText) is not { } copied) return true;

        if (copied.Files.Count > 0) await SendFilesAsync(copied.Files);
        else if (copied.Text is { Length: > 0 } text) await PasteAsync(text);
        else return false;
        return true;
    }

    /// <summary>단추·메뉴·단축키로 붙여넣기 — 붙여넣을 것이 없으면 그렇다고 알린다.</summary>
    public async Task PasteOrTellAsync()
    {
        if (!await PasteFromClipboardAsync()) AppServices.Dialogs.Toast(L.T("Term_NothingToPaste"));
        FocusInput();
    }

    /// <summary>올리고 경로를 넣는다 — 한 번에 붙여넣어야 받는 프로그램이 경로 묶음으로 알아본다.</summary>
    internal async Task SendFilesAsync(IReadOnlyList<LocalFile> files)
    {
        var paths = Upload is null ? [] : await Upload(files);
        if (paths.Count > 0) await PasteAsync(string.Join(' ', paths.Select(GuestPaths.Quote)) + " ");
        FocusInput();
    }

    private void AcceptDrops()
    {
        Children.Add(_dropHint);
        DragDrop.SetAllowDrop(this, true);
        DragDrop.AddDragOverHandler(this, OnDragOver);
        DragDrop.AddDragLeaveHandler(this, (_, _) => _dropHint.Show(null));
        DragDrop.AddDropHandler(this, OnDrop);
    }

    private void OnDragOver(object? sender, DragEventArgs e)
    {
        var place = DropPlace?.Invoke();
        var data = e.DataTransfer;
        var isFile = data.Contains(DataFormat.File) || !data.Contains(DataFormat.Text) && data.Contains(DataFormat.Bitmap);
        var accepts = place is not null && (isFile || data.Contains(DataFormat.Text));
        e.DragEffects = accepts ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
        _dropHint.Show(!accepts ? null : isFile ? L.T("Transfer_Drop", place!) : L.T("Transfer_DropText"));
    }

    private async void OnDrop(object? sender, DragEventArgs e)
    {
        e.Handled = true;
        _dropHint.Show(null);
        if (DropPlace?.Invoke() is null) return;

        if (e.DataTransfer.TryGetFiles() is { Length: > 0 } items) await SendFilesAsync(await LocalFile.FromAsync(items));
        else if (e.DataTransfer.TryGetText() is { Length: > 0 } text) await PasteAsync(text);
        else if (e.DataTransfer.TryGetBitmap() is { } picture) await SendFilesAsync([await LocalFile.FromAsync(picture)]);
        FocusInput();
    }
}
