using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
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
    private readonly TextBlock _dropText = new()
    {
        FontWeight = FontWeight.SemiBold, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
        TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center, Margin = new(24)
    };

    private Border? _dropHint;

    /// <summary>파일들을 원격에 올리고 그곳의 경로를 돌려준다(그만뒀거나 실패했으면 빈 목록).</summary>
    internal Func<IReadOnlyList<LocalFile>, Task<IReadOnlyList<string>>>? Upload { get; set; }

    /// <summary>끌어온 파일을 놓으면 올라갈 곳. 지금 보낼 수 없으면 null.</summary>
    internal Func<string?>? DropPlace { get; set; }

    /// <summary>붙여넣기 — 파일, 글, 그림 순으로 있는 것을. 표 계산 앱은 글과 그림을 함께 복사해 두므로 글이 먼저다. 넣은 것이 없으면 false.</summary>
    public async Task<bool> PasteFromClipboardAsync()
    {
        if (TopLevel.GetTopLevel(this)?.Clipboard is not { } clipboard) return false;

        if (await LocalFile.CopiedFilesAsync(clipboard) is { Count: > 0 } files)
        {
            await SendFilesAsync(files);
            return true;
        }

        if (await clipboard.TryGetTextAsync() is { Length: > 0 } text)
        {
            await PasteAsync(text);
            return true;
        }

        if (await LocalFile.CopiedPictureAsync(clipboard) is not { Count: > 0 } picture) return false;

        await SendFilesAsync(picture);
        return true;
    }

    /// <summary>단추·메뉴·단축키로 붙여넣기 — 붙여넣을 것이 없으면 그렇다고 알린다.</summary>
    public async Task PasteOrTellAsync()
    {
        if (!await PasteFromClipboardAsync()) AppServices.Dialogs.Toast(L.T("Term_NothingToPaste"));
        FocusInput();
    }

    /// <summary>Claude Code 의 그림 붙여넣기 키(Alt+V) — 클립보드에 그림이나 파일이 없으면 false.</summary>
    private async Task<bool> PastePictureAsync()
    {
        if (TopLevel.GetTopLevel(this)?.Clipboard is not { } clipboard) return false;

        var files = await LocalFile.CopiedFilesAsync(clipboard);
        if (files.Count == 0) files = await LocalFile.CopiedPictureAsync(clipboard);
        if (files.Count == 0) return false;

        await SendFilesAsync(files);
        return true;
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
        DragDrop.SetAllowDrop(this, true);
        DragDrop.AddDragOverHandler(this, OnDragOver);
        DragDrop.AddDragLeaveHandler(this, (_, _) => ShowDropHint(null));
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
        ShowDropHint(!accepts ? null : isFile ? L.T("Transfer_Drop", place!) : L.T("Transfer_DropText"));
    }

    private async void OnDrop(object? sender, DragEventArgs e)
    {
        e.Handled = true;
        ShowDropHint(null);
        if (DropPlace?.Invoke() is null) return;

        if (e.DataTransfer.TryGetFiles() is { Length: > 0 } items) await SendFilesAsync(await LocalFile.FromAsync(items));
        else if (e.DataTransfer.TryGetText() is { Length: > 0 } text) await PasteAsync(text);
        else if (e.DataTransfer.TryGetBitmap() is { } picture) await SendFilesAsync([await LocalFile.FromAsync(picture)]);
        FocusInput();
    }

    /// <summary>끌어온 동안 화면 위에 놓으면 될 일을 보인다. null 이면 감춘다.</summary>
    private void ShowDropHint(string? text)
    {
        if (text is not null && _dropHint is null)
        {
            _dropHint = new Border
            {
                Background = new SolidColorBrush(Color.Parse("#C0101010")), BorderThickness = new(2), IsHitTestVisible = false,
                Child = _dropText
            };
            _dropHint.Bind(Border.BorderBrushProperty, _dropHint.GetResourceObservable("BrushAccent"));
            Children.Add(_dropHint);
        }

        if (_dropHint is null) return;

        _dropText.Text = text;
        _dropHint.IsVisible = text is not null;
    }
}
