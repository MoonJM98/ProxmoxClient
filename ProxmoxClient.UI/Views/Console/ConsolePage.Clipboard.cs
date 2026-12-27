using System.Text;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using ProxmoxClient.Core.Rdp;
using ProxmoxClient.Core.Vnc;
using ProxmoxClient.UI.Localization;
using ProxmoxClient.UI.Platform;
using ProxmoxClient.UI.Services;
using ProxmoxClient.UI.ViewModels;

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

    /// <summary>게스트에서 복사한 글 — 그 뒤에 이 기기가 글을 보냈거나 게스트가 그림을 복사했으면 비어 있다.</summary>
    private string? _guestClipboard;

    private TaskCompletionSource<string>? _clipboardWait;

    private IClipboard? DeviceClipboard => TopLevel.GetTopLevel(this)?.Clipboard;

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

    /// <summary>디스플레이의 클립보드가 꺼져 있고, 여기서 켤 권한이 있다.</summary>
    private async Task<bool> CanShareClipboardAsync()
    {
        return _vm is { } vm && await vm.Clipboard == ClipboardLink.Off && vm.Session!.Permissions.Has("VM.Config.HWType");
    }

    /// <summary>이어져 있지 않은 까닭을 알린다 — 켤 수 있으면 여기서 켠다.</summary>
    private async Task ExplainClipboardAsync(string problem)
    {
        if (await CanShareClipboardAsync()) await ShareClipboardAsync();
        else await AppServices.Dialogs.AlertAsync(L.T("Con_Clipboard"), problem);
    }

    /// <summary>디스플레이의 클립보드를 VNC 로 — 무엇이 달라지는지 알리고 묻는다.</summary>
    private async Task ShareClipboardAsync()
    {
        var title = L.T("Rem_ClipShare");
        if (_vm is not { } vm || !await AppServices.Dialogs.ConfirmAsync(title, L.T("Rem_ClipShareText"), title)) return;

        try
        {
            using var flow = WriteConfirmation.Begin(title, confirmed: true);
            await vm.ShareClipboardAsync();
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            await AppServices.Dialogs.AlertAsync(title, ErrorText.Describe(ex));
            return;
        }

        const GuestPowerAction reboot = GuestPowerAction.Reboot;
        (string, Func<Task>)[] next = GuestPower.IsAllowed(vm.Session!, vm.Guest, reboot)
            ? [(GuestPowerRules.Label(reboot), () => vm.RunPowerAsync(reboot))]
            : [];
        _note.Show(L.T("Rem_ClipShareSet"), NoteSeconds, next);
    }

    /// <summary>[붙여넣기(게스트로)] — 글은 게스트 클립보드로, 그림·파일은 올린다.</summary>
    private async Task PasteToGuestAsync()
    {
        if (DeviceClipboard is not { } clipboard || await ClipboardHelper.ReadAsync(clipboard) is not { } copied) return;

        if (copied.Files.Count > 0) await UploadAsync(copied.Files);
        else if (copied.Text is { Length: > 0 } text) await PasteTextAsync(text);
        else AppServices.Dialogs.Toast(L.T("Console_ClipboardEmpty"));
    }

    /// <summary>클립보드 대신 키 입력으로 넣기로 했다 — 이 콘솔에서는 까닭을 다시 알리지 않는다.</summary>
    private bool _typesInstead;

    /// <summary>글을 게스트 클립보드로 — 이어져 있지 않으면 까닭을 알리고 키 입력으로 넣을지 묻는다.</summary>
    private async Task PasteTextAsync(string text)
    {
        if (_vm is not { IsConnected: true } vm) return;

        if (await ClipboardProblemAsync() is { } problem)
        {
            await TypeAsync(text, _typesInstead ? null : problem);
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

        if (await SyncsClipboardAsync()) await NewTextAsync(); // PC 에 있던 글이 창을 누를 때 이 글을 덮지 않게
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
        _sent = Lines(text);
        _guestClipboard = _missed = null;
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
        string? text = null;
        if (DeviceClipboard is not { } clipboard || !await ClipboardHelper.UseAsync(async () => text = await clipboard.TryGetTextAsync())) return;

        if (text is { Length: > 0 }) await TypeAsync(text);
        else AppServices.Dialogs.Toast(L.T("Console_ClipboardEmpty"));
    }

    /// <summary>[복사(게스트에서)] — 지금 것을 달라고 하고 잠깐 기다린다(못 받으면 마지막으로 받은 것).</summary>
    private async Task CopyFromGuestAsync()
    {
        if (_vm is not { IsConnected: true } vm) return;

        if (await ClipboardProblemAsync() is { } problem)
        {
            await ExplainClipboardAsync(problem);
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

    /// <summary>글을 이 기기의 클립보드로 — 게스트로 되돌려 보내지 않는다.</summary>
    private Task CopyHereAsync(string text)
    {
        _seen = Lines(text);
        return ClipboardHelper.SetTextAsync(text.ReplaceLineEndings());
    }

    /// <summary>
    ///     게스트에서 글을 복사했다. PC 창은 바로 PC 클립보드에 넣고, 터치 기기는 가져올지 고르게 한다 —
    ///     클립보드를 바꿀 때마다 운영체제가 알리므로(Android 13+) 게스트에서 복사할 때마다 바꾸면 당황스럽다.
    /// </summary>
    private async Task OnGuestClipboardAsync(string text)
    {
        _guestClipboard = text;
        _missed = null;
        if (_clipboardWait is { } wait)
        {
            wait.TrySetResult(text);
            return;
        }

        if (text.Length == 0 || Lines(text) == _sent) return;

        _sent = null;
        if (!PlatformInfo.IsTouch) await SyncFromGuestAsync(text);
        else if (!IsTyping) _note.Show(L.T("Rem_GuestCopied"), NoteSeconds, (L.T("Rem_CopyHere"), () => CopyHereAsync(text)));
    }

    // ------------------------------------------------------------- PC 창의 자동 맞춤

    /// <summary>마지막으로 본 PC 클립보드의 글 — 이것과 달라야 새로 복사한 것이다.</summary>
    private string? _seen;

    /// <summary>게스트에 보낸 글 — 게스트의 클립보드 관리 프로그램이 되돌려 보내기도 한다.</summary>
    private string? _sent;

    /// <summary>이 창을 보지 않는 동안 게스트에서 복사한 글 — 다음에 창을 떠날 때 PC 로 옮긴다.</summary>
    private string? _missed;

    /// <summary>창을 떠난 때 — 떠나기 직전에 복사한 글은 조금 늦게 온다.</summary>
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
        else
        {
            _leftAt = Environment.TickCount64;
            if (_missed is { } text) await SyncFromGuestAsync(text);
        }
    }

    internal async Task SyncToGuestAsync()
    {
        if (await SyncsClipboardAsync() && IsActiveWindow && await NewTextAsync() is { } text &&
            Encoding.UTF8.GetByteCount(text) <= MaxClipboardBytes)
            await SendToGuestAsync(text);
    }

    /// <summary>지난번에 본 뒤로 PC 에서 새로 복사한 글 — 없거나, 비밀번호 관리 프로그램이 복사한 것이면 null.</summary>
    private async Task<string?> NewTextAsync()
    {
        try
        {
            if (DeviceClipboard is not { } clipboard || await clipboard.TryGetTextAsync() is not { Length: > 0 } text ||
                Lines(text) == _seen || await ClipboardHelper.HoldsSecretAsync(clipboard))
                return null;

            _seen = Lines(text);
            return text;
        }
        catch (Exception ex) when (ClipboardHelper.IsBusy(ex))
        {
            Presentation.PresentationLog.Warn($"[콘솔] 클립보드를 읽지 못함: {ex.Message}");
            return null;
        }
    }

    /// <summary>보고 있는 창이나 막 떠난 창의 것만 — 콘솔 창 여럿이 PC 클립보드를 서로 덮지 않게.</summary>
    private async Task SyncFromGuestAsync(string text)
    {
        if (!IsActiveWindow && Environment.TickCount64 - _leftAt > ClipboardWaitMs)
        {
            _missed = text;
            return;
        }

        _missed = null;
        if (!await SyncsClipboardAsync() || DeviceClipboard is not { } clipboard) return;

        try
        {
            await clipboard.SetTextAsync(text.ReplaceLineEndings());
        }
        catch (Exception ex) when (ClipboardHelper.IsBusy(ex))
        {
            Presentation.PresentationLog.Warn($"[콘솔] 클립보드에 넣지 못함: {ex.Message}");
            _missed = text; // 창을 떠날 때 다시
            return;
        }

        _seen = Lines(text);
        HintOnce("Console_ClipFromGuest");
        if (!IsActiveWindow) ConsoleWindows.All.FirstOrDefault(w => w.IsActive)?.SyncClipboard(); // 그사이 옮겨 간 콘솔의 게스트에도
    }

    /// <summary>
    ///     게스트에서 Ctrl+V 를 눌렀는데 PC 에서 복사한 것은 붙지 않는다(그림·파일이거나 이어져 있지 않다) — 키는 그대로 게스트로
    ///     가고, 처음 한 번만 다른 길을 알린다.
    /// </summary>
    private async Task HintPasteAsync()
    {
        if (_vm is not { IsConnected: true } vm || DeviceClipboard is not { } clipboard) return;

        var linked = await ClipboardProblemAsync() is null;
        if (linked && vm.Protocol == ConsoleProtocol.Rdp) return; // 그림도 저절로 나눠 쓴다

        IReadOnlyList<DataFormat> copied = [];
        if (!await ClipboardHelper.UseAsync(async () => copied = await clipboard.GetDataFormatsAsync())) return;

        if (copied.Contains(DataFormat.File) || !copied.Contains(DataFormat.Text) && copied.Contains(DataFormat.Bitmap))
            HintOnce("Rem_PasteFiles", (L.T("Rem_UploadCopied"), UploadCopiedAsync));
        else if (!linked)
            HintOnce("Rem_PasteNotLinked", (L.T("Console_TypeClipboard"), TypeClipboardAsync));
    }
}
