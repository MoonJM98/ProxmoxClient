using System.Text;
using Avalonia.Controls;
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
    /// <summary>파일들을 원격에 올리고 그곳의 경로를 돌려준다(그만뒀거나 실패했으면 빈 목록).</summary>
    internal Func<IReadOnlyList<LocalFile>, Task<IReadOnlyList<string>>>? Upload { get; set; }

    /// <summary>파일이 올라갈 곳. 지금 보낼 수 없으면 null.</summary>
    internal Func<string?>? DropPlace { get; set; }

    /// <summary>클립보드를 읽는 동안 친 것(읽는 중이 아니면 null) — 먼저 보내면 붙여넣은 글과 차례가 바뀐다.</summary>
    private StringBuilder? _typed;

    /// <summary>붙여넣기 — 글은 넣고 그림·파일은 올린다. 붙여넣을 것이 없으면 false(하지 못해 알렸으면 true).</summary>
    /// <param name="withText">Claude Code 의 그림 붙여넣기 키(Alt+V)는 글을 넣지 않는다.</param>
    /// <param name="key">붙여넣을 것이 없으면 보낼 키.</param>
    public async Task<bool> PasteFromClipboardAsync(bool withText = true, string? key = null)
    {
        if (_typed is not null) return true; // 아직 읽는 중이다 — 키를 누르고 있으면 되풀이된다
        if (DropPlace?.Invoke() is null)
        {
            AppServices.Dialogs.Toast(L.T("Term_NotConnected"));
            return true;
        }

        if (TopLevel.GetTopLevel(this)?.Clipboard is not { } clipboard) return false;

        Copied? copied;
        var typed = _typed = new StringBuilder();
        try
        {
            copied = await ClipboardHelper.ReadAsync(clipboard, withText);
        }
        finally
        {
            _typed = null;
        }

        if (copied is null) return true;

        if (copied.Files.Count > 0) await SendFilesAsync(copied.Files); // 창이 뜨므로 이어 친 것은 버린다
        else if (copied.Text is { Length: > 0 } text) await PasteAsync(text, typed.ToString());
        else
        {
            if (key is not null) Send(key, false);
            Send(typed.ToString(), false);
            return key is not null;
        }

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
        if (paths.Count > 0)
        {
            var text = string.Join(' ', paths.Select(GuestPaths.Quote));
            if (DropPlace?.Invoke() is not null) await PasteAsync(text + " ");
            else if (await AppServices.Dialogs.ConfirmAsync(L.T("Transfer_Title"), // 올리는 사이 끊겼다
                         L.T("Transfer_NotTyped", string.Join('\n', paths)), L.T("GuestFiles_CopyPath")))
                await ClipboardHelper.SetTextAsync(text);
        }

        FocusInput();
    }
}
