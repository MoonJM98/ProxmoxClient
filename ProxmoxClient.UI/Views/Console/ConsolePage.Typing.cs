using System.Globalization;
using System.Text;
using ProxmoxClient.Core.Vnc;
using ProxmoxClient.UI.Localization;
using ProxmoxClient.UI.Services;

namespace ProxmoxClient.UI.Views.Console;

/// <summary>글을 키 입력으로 넣기 — 게스트 키보드가 놓치지 않게 사이를 두고, 진행과 [그만]을 보인다.</summary>
public sealed partial class ConsolePage
{
    /// <summary>
    ///     키를 누르거나 뗄 때마다 두는 사이. QEMU 는 VNC 로 받은 키를 하나에 10ms 씩 게스트에 넘기고, 밀린 것이 많으면
    ///     버린다 — 그보다 천천히 보낸다. RDP 서버는 빨리 보내도 놓치지 않는다.
    /// </summary>
    private const int VncKeyGapMs = 12, RdpKeyGapMs = 4;

    /// <summary>이보다 긴 글은 걸리는 시간을 알리고 묻는다. 아주 길면 넣지 않는다(한 시간쯤 걸린다).</summary>
    private const int LongText = 4000, MaxText = 100_000;

    /// <summary>한꺼번에 보내도 되는 키 이벤트 수 — 화면 키보드로 치는 글자.</summary>
    private const int BurstKeys = 60;

    private CancellationTokenSource? _typing;

    /// <summary>넣고 있는 글자들 — 그동안 친 키는 뒤에 붙어 차례로 들어간다.</summary>
    private List<List<(int Xt, int Keysym, bool Down)>> _letters = [];

    /// <summary>한글을 어떻게 넣는지 이 콘솔에서 이미 알렸다.</summary>
    private bool _knowsHangul;

    /// <summary>글을 키 입력으로 넣는 중이다.</summary>
    public bool IsTyping => _typing is not null;

    /// <summary>
    ///     글을 키 입력으로 넣는다. 오래 걸리거나 그대로 들어가지 않을 것이 있으면 먼저 알리고 묻는다. 그만두면 false.
    /// </summary>
    /// <param name="why">클립보드로 보내지 못하는 까닭 — 있으면 대신 이렇게 넣을지 묻는다.</param>
    private async Task<bool> TypeAsync(string text, string? why = null)
    {
        if (_vm is not { IsConnected: true } vm || IsTyping) return false;

        if (text.Length > MaxText)
        {
            await AppServices.Dialogs.AlertAsync(L.T("Console_TypeClipboard"), L.T("Rem_TooLarge", Format.Bytes(Encoding.UTF8.GetByteCount(text))));
            return false;
        }

        var rdp = vm.Protocol == ConsoleProtocol.Rdp;
        var unsent = new List<int>();
        var letters = SoftKeys.TextEvents(text, vm.GuestCapsLock, rdp, unsent, out var hangul);
        List<string> notes = why is null ? [] : [why, L.T("Rem_TypeInstead")];
        if (letters.Count > LongText)
            notes.Add(L.T("Rem_TypeLong", letters.Count.ToString("N0"), Format.Duration(TypingTime(letters))));
        if (hangul && !_knowsHangul) notes.Add(L.T("Rem_TypeHangul"));
        if (unsent.Count > 0) notes.Add(L.T(letters.Count > 0 ? "Rem_TypeSkips" : "Rem_TypeNothing", Names(unsent)));
        var message = string.Join("\n\n", notes);
        if (letters.Count == 0)
        {
            await AppServices.Dialogs.AlertAsync(L.T("Console_TypeClipboard"), message);
            return false;
        }

        var title = L.T(why is null ? "Console_TypeClipboard" : "Console_PasteToGuest");
        if (notes.Count > 0 && !await AppServices.Dialogs.ConfirmAsync(title, message, L.T("Console_TypeClipboard"))) return false;

        _knowsHangul |= hangul;
        await SendPacedAsync(letters);
        return true;
    }

    private TimeSpan TypingTime(List<List<(int Xt, int Keysym, bool Down)>> letters)
    {
        return TimeSpan.FromMilliseconds(letters.Sum(l => l.Count) * KeyGapMs);
    }

    private int KeyGapMs => _vm?.Protocol == ConsoleProtocol.Rdp ? RdpKeyGapMs : VncKeyGapMs;

    /// <summary>
    ///     글자들을 사이를 두고 보낸다. 이미 넣는 중이면 그 뒤에 이어서. 그만두면 글자 하나를 다 눌렀다 뗀 뒤에 멈추고,
    ///     그 뒤에 친 키가 눌린 채면 뗀다.
    /// </summary>
    private async Task SendPacedAsync(List<List<(int Xt, int Keysym, bool Down)>> letters)
    {
        if (_vm is not { IsConnected: true } vm) return;
        if (IsTyping)
        {
            _letters.AddRange(letters);
            return;
        }

        // 누르고 있던 키와 섞이지 않게
        _surface.ReleaseAllKeys();
        ReleaseModifiers();
        var session = vm.Vnc;
        var (gap, sent) = (KeyGapMs, 0);
        var visible = TypingTime(letters) > TimeSpan.FromSeconds(1);
        var pressed = new HashSet<(int Xt, int Keysym)>();
        using var typing = _typing = new CancellationTokenSource();
        _letters = letters;
        try
        {
            if (visible) _note.ShowProgress(Progress(), typing.Cancel);
            var due = Environment.TickCount64;
            for (; sent < letters.Count && !typing.IsCancellationRequested; sent++)
            {
                foreach (var (xt, keysym, down) in letters[sent])
                {
                    vm.SendScanKey(xt, keysym, down);
                    if (down) pressed.Add((xt, keysym));
                    else pressed.Remove((xt, keysym));
                    due = Math.Max(due + gap, Environment.TickCount64 - 2 * gap); // 화면이 멈췄던 동안 밀린 키를 한꺼번에 쏟지 않는다
                    if (due - Environment.TickCount64 is var wait and > 0) await Task.Delay((int)wait);
                    if (vm.Vnc != session || !vm.IsConnected) return;
                }

                if (visible && sent % 5 == 0) _note.Report(Progress(), 100.0 * sent / letters.Count);
            }

            if (sent < letters.Count)
                foreach (var (xt, keysym) in pressed) vm.SendScanKey(xt, keysym, false);
        }
        finally
        {
            _typing = null;
            if (visible) _note.Close();
            if (sent < letters.Count && !vm.IsRemoved)
                AppServices.Dialogs.Toast(L.T("Rem_TypeStopped", sent.ToString("N0"), letters.Count.ToString("N0")));
        }

        string Progress() => L.T("Rem_Typing", sent.ToString("N0"), letters.Count.ToString("N0"));
    }

    /// <summary>누른 키를 게스트로 — 글을 넣는 동안은 섞이지 않게 그 뒤에 붙이고, Esc 는 그만두는 키로 쓴다.</summary>
    private void SendKey(int xt, int keysym, bool down)
    {
        if (!IsTyping) _vm?.SendScanKey(xt, keysym, down);
        else if (keysym != KeySyms.Escape) _letters.Add([(xt, keysym, down)]);
        else if (down) _typing!.Cancel();
    }

    /// <summary>글자 이름 몇 개 — 보이지 않는 글자는 번호로.</summary>
    private static string Names(IEnumerable<int> letters)
    {
        const int max = 8;
        var names = letters.Distinct().Select(code => Name(new Rune(code))).ToList();
        return string.Join(" ", names.Take(max)) + (names.Count > max ? " …" : string.Empty);

        static string Name(Rune rune) =>
            Rune.IsControl(rune) || Rune.IsWhiteSpace(rune) ||
            Rune.GetUnicodeCategory(rune) is UnicodeCategory.Format or UnicodeCategory.NonSpacingMark
                ? $"U+{rune.Value:X4}"
                : rune.ToString();
    }
}
