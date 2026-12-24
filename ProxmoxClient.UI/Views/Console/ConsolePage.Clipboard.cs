using System.Runtime.InteropServices;
using System.Text;
using Avalonia.Controls;
using Avalonia.Input.Platform;
using ProxmoxClient.Core.Rdp;
using ProxmoxClient.Core.Vnc;
using ProxmoxClient.UI.Localization;
using ProxmoxClient.UI.Platform;
using ProxmoxClient.UI.Services;
using ProxmoxClient.UI.ViewModels;
using ProxmoxClient.UI.Views.Files;

namespace ProxmoxClient.UI.Views.Console;

/// <summary>
///     글 클립보드 — VNC 는 VM 디스플레이의 클립보드가 VNC 일 때만 게스트와 이어진다. 이어져 있지 않으면 까닭을 알리고
///     키 입력으로 넣게 한다. PC 창은 창을 오갈 때 저절로 맞춘다.
/// </summary>
public sealed partial class ConsolePage
{
    /// <summary>이보다 큰 글은 게스트 클립보드로 보내지 않는다 — QEMU 는 1 MiB 를 넘는 글을 받으면 연결을 끊는다.</summary>
    private const int MaxClipboardBytes = 1_000_000;

    /// <summary>게스트에 달라고 한 글을 기다리는 시간.</summary>
    private const int ClipboardWaitMs = 700;

    /// <summary>마지막으로 받은 게스트 클립보드.</summary>
    private string? _guestClipboard;

    private TaskCompletionSource<string>? _clipboardWait;

    private IClipboard? DeviceClipboard => TopLevel.GetTopLevel(this)?.Clipboard;

    /// <summary>클립보드로 하는 일 — 다른 프로그램이 클립보드를 잡고 있으면(Windows) 그만두고 알린다.</summary>
    private static async Task UseClipboardAsync(Func<Task> work)
    {
        try
        {
            await work();
        }
        catch (Exception ex) when (IsClipboardBusy(ex))
        {
            AppServices.Dialogs.Toast(L.T("Rem_ClipboardBusy"));
        }
    }

    private static bool IsClipboardBusy(Exception ex) => ex is ExternalException or TimeoutException;

    /// <summary>게스트 클립보드가 이어져 있지 않은 까닭과 켜는 법 — 이어져 있거나 알 수 없으면 null.</summary>
    private async Task<string?> ClipboardProblemAsync()
    {
        if (_vm is not { } vm) return null;
        if (vm.Vnc is ProxmoxRdpSession rdp)
            return rdp.ClipboardActive ? null : L.T(ProxmoxRdpSession.ClipboardSupported ? "Console_ClipRdpOff" : "Rem_ClipRdpWindows");

        return await vm.Clipboard switch
        {
            ClipboardLink.Off => L.T("Console_ClipNeedsVnc"),
            ClipboardLink.NeedsRestart => L.T("Rem_ClipNeedsRestart"),
            _ => null
        };
    }

    /// <summary>[붙여넣기(게스트로)] — 글은 게스트 클립보드로, 그림·파일은 올린다. 표 계산 앱은 글과 그림을 함께 복사해 두므로 글이 먼저다.</summary>
    private async Task PasteToGuestAsync()
    {
        if (DeviceClipboard is not { } clipboard) return;

        if (await LocalFile.CopiedFilesAsync(clipboard) is { Count: > 0 } files) await UploadAsync(files);
        else if (await clipboard.TryGetTextAsync() is { Length: > 0 } text) await PasteTextAsync(text);
        else if (await LocalFile.CopiedPictureAsync(clipboard) is { Count: > 0 } picture) await UploadAsync(picture);
        else AppServices.Dialogs.Toast(L.T("Console_ClipboardEmpty"));
    }

    /// <summary>클립보드 대신 키 입력으로 넣기로 했다 — 이 콘솔에서는 다시 묻지 않는다.</summary>
    private bool _typesInstead;

    /// <summary>글을 게스트 클립보드로 — 이어져 있지 않으면 까닭을 알리고 키 입력으로 넣을지 묻는다.</summary>
    private async Task PasteTextAsync(string text)
    {
        if (_vm is not { IsConnected: true } vm) return;

        if (await ClipboardProblemAsync() is { } problem)
        {
            _typesInstead = await TypeAsync(text, _typesInstead ? null : problem) || _typesInstead;
            return;
        }

        if (vm.Protocol == ConsoleProtocol.Rdp)
        {
            await TypeAsync(text); // RDP 는 이 PC 의 클립보드를 저절로 나눠 쓴다 — 끌어다 놓은 글은 클립보드에 없다
            return;
        }

        if (Encoding.UTF8.GetByteCount(text) is var size and > MaxClipboardBytes)
        {
            await AppServices.Dialogs.AlertAsync(L.T("Console_PasteToGuest"), L.T("Rem_TooLarge", Format.Bytes(size)));
            return;
        }

        await SendToGuestAsync(text);
        var linked = await vm.Clipboard == ClipboardLink.Linked;
        var message = L.T(linked ? "Console_PastedToGuest" : "Rem_SentUnknown");
        List<(string, Func<Task>)> next = [];
        if (PlatformInfo.IsTouch) next.Add((L.T("Rem_PressPaste"), PressPasteAsync));
        if (!linked) next.Add((L.T("Console_TypeClipboard"), () => TypeAsync(text)));
        if (next.Count > 0) _note.Show(message, NoteSeconds, [.. next]);
        else AppServices.Dialogs.Toast(message);
    }

    private async Task SendToGuestAsync(string text)
    {
        _synced = Lines(text);
        await _vm!.SendClipboardAsync(text);
    }

    private Task PressPasteAsync()
    {
        PressTogether([CtrlKey, (0x2F, 'v')]);
        return Task.CompletedTask;
    }

    /// <summary>[키 입력으로 넣기] — 게스트 클립보드가 이어져 있지 않아도(로그인 화면 등) 들어간다.</summary>
    private async Task TypeClipboardAsync()
    {
        if (DeviceClipboard is { } clipboard && await clipboard.TryGetTextAsync() is { Length: > 0 } text) await TypeAsync(text);
        else AppServices.Dialogs.Toast(L.T("Console_ClipboardEmpty"));
    }

    /// <summary>[복사(게스트에서)] — 지금 것을 달라고 하고 잠깐 기다린다(못 받으면 마지막으로 받은 것).</summary>
    private async Task CopyFromGuestAsync()
    {
        if (_vm is not { IsConnected: true } vm) return;

        if (await ClipboardProblemAsync() is { } problem)
        {
            await AppServices.Dialogs.AlertAsync(L.T("Con_Clipboard"), problem);
            return;
        }

        var wait = _clipboardWait = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        await vm.Vnc.RequestClipboardAsync();
        await Task.WhenAny(wait.Task, Task.Delay(ClipboardWaitMs));
        _clipboardWait = null;
        var text = wait.Task.IsCompletedSuccessfully ? wait.Task.Result : _guestClipboard;
        if (string.IsNullOrEmpty(text)) AppServices.Dialogs.Toast(L.T("Console_GuestClipboardEmpty"));
        else await CopyHereAsync(text);
    }

    /// <summary>게스트에서 온 글을 이 기기의 클립보드로.</summary>
    private Task CopyHereAsync(string text)
    {
        _synced = Lines(text);
        return ClipboardHelper.SetTextAsync(text.ReplaceLineEndings());
    }

    /// <summary>
    ///     게스트에서 글을 복사했다. PC 창은 바로 PC 클립보드에 넣고, 터치 기기는 가져올지 고르게 한다 —
    ///     클립보드를 바꿀 때마다 운영체제가 알리므로(Android 13+) 게스트에서 복사할 때마다 바꾸면 당황스럽다.
    /// </summary>
    private async Task OnGuestClipboardAsync(string text)
    {
        _guestClipboard = text;
        if (_clipboardWait is { } wait)
        {
            wait.TrySetResult(text);
            return;
        }

        if (text.Length == 0 || Lines(text) == _synced) return;

        if (!PlatformInfo.IsTouch) await SyncFromGuestAsync(text);
        else if (!IsTyping) _note.Show(L.T("Rem_GuestCopied"), NoteSeconds, (L.T("Rem_CopyHere"), () => UseClipboardAsync(() => CopyHereAsync(text))));
    }

    // ------------------------------------------------------------- PC 창의 자동 맞춤

    /// <summary>마지막으로 양쪽을 맞춘 글 — 같은 글을 되돌려 보내지 않는다.</summary>
    private string? _synced;

    /// <summary>창을 떠난 때 — 그때 달라고 한 글은 이미 다른 창을 보고 있어도 받는다.</summary>
    private long _leftAt = -ClipboardWaitMs;

    private bool IsActiveWindow => TopLevel.GetTopLevel(this) is Window { IsActive: true };

    private static string Lines(string text) => text.ReplaceLineEndings("\n");

    private async Task<bool> SyncsClipboardAsync()
    {
        return _inWindow && _settings.AutoClipboardSync && _vm is { IsConnected: true, Protocol: ConsoleProtocol.Vnc } vm
               && await vm.Clipboard == ClipboardLink.Linked;
    }

    /// <summary>창이 앞으로 왔거나(PC 에서 복사한 글을 게스트로) 뒤로 갔다(게스트에서 복사한 글을 PC 로).</summary>
    internal async void OnWindowActive(bool active)
    {
        if (active)
        {
            await LoadSettingsAsync(); // 다른 창에서 자동 맞춤을 껐을 수 있다
            await SyncToGuestAsync();
        }
        else if (await SyncsClipboardAsync())
        {
            _leftAt = Environment.TickCount64;
            await _vm!.Vnc.RequestClipboardAsync(); // 답은 OnGuestClipboardAsync 로 온다
        }
    }

    private async Task SyncToGuestAsync()
    {
        if (!await SyncsClipboardAsync() || !IsActiveWindow || DeviceClipboard is not { } clipboard) return;

        try
        {
            if (await clipboard.TryGetTextAsync() is { Length: > 0 } text && Lines(text) != _synced &&
                Encoding.UTF8.GetByteCount(text) <= MaxClipboardBytes)
                await SendToGuestAsync(text);
        }
        catch (Exception ex) when (IsClipboardBusy(ex))
        {
            Presentation.PresentationLog.Warn($"[콘솔] 클립보드를 읽지 못함: {ex.Message}");
        }
    }

    /// <summary>보고 있는 창이나 막 떠난 창의 것만 — 콘솔 창 여럿이 PC 클립보드를 서로 덮지 않게.</summary>
    private async Task SyncFromGuestAsync(string text)
    {
        if (!IsActiveWindow && Environment.TickCount64 - _leftAt > ClipboardWaitMs || !await SyncsClipboardAsync()) return;
        if (DeviceClipboard is not { } clipboard) return;

        try
        {
            await clipboard.SetTextAsync(text.ReplaceLineEndings());
        }
        catch (Exception ex) when (IsClipboardBusy(ex))
        {
            Presentation.PresentationLog.Warn($"[콘솔] 클립보드에 넣지 못함: {ex.Message}");
            return;
        }

        _synced = Lines(text);
        HintOnce("Console_ClipFromGuest");
    }

    /// <summary>
    ///     게스트에서 Ctrl+V 를 눌렀는데 PC 클립보드와 이어져 있지 않다 — 키는 그대로 게스트로 가고, 처음 한 번만 다른 길을 알린다.
    /// </summary>
    private async Task HintPasteAsync()
    {
        if (_vm is { IsConnected: true } && await ClipboardProblemAsync() is not null)
            HintOnce("Rem_PasteNotLinked", (L.T("Console_TypeClipboard"), () => UseClipboardAsync(TypeClipboardAsync)));
    }
}
