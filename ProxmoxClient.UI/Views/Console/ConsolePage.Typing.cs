using System.Globalization;
using System.Text;
using Avalonia.Input;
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
    ///     글을 키 입력으로 넣는다. 셸에서 바로 실행되거나, 오래 걸리거나, 그대로 들어가지 않을 것이 있으면 먼저 알리고
    ///     묻는다. 끝까지 넣었으면 true.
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
        var enters = text.ReplaceLineEndings("\n").Count(c => c == '\n');
        List<string> notes = why is null ? [] : [why, L.T("Rem_TypeInstead")];
        if (enters > 0) notes.Add(L.T("Rem_TypeLines", enters.ToString("N0")));
        if (text.Contains('\t')) notes.Add(L.T("Rem_TypeTabs"));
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
        if (notes.Count > 0 && !await AppServices.Dialogs.ShowAsync(new DialogRequest(title, message)
            {
                ConfirmText = L.T("Console_TypeClipboard"), Details = enters > 0 ? text : null,
                ActionText = L.T("Rem_ClipShare"), Action = why is not null && await CanShareClipboardAsync() ? ShareClipboardAsync : null
            }))
            return false;

        _knowsHangul |= hangul;
        _typesInstead |= why is not null;
        return await SendPacedAsync(letters);
    }

    private TimeSpan TypingTime(List<List<(int Xt, int Keysym, bool Down)>> letters)
    {
        return TimeSpan.FromMilliseconds(letters.Sum(l => l.Count) * KeyGapMs);
    }

    private int KeyGapMs => _vm?.Protocol == ConsoleProtocol.Rdp ? RdpKeyGapMs : VncKeyGapMs;

    /// <summary>
    ///     글자들을 사이를 두고 보낸다. 이미 넣는 중이면 그 뒤에 이어서. 그만두면 글자 하나를 다 눌렀다 뗀 뒤에 멈추고,
    ///     그 뒤에 친 키가 눌린 채면 뗀다. 끝까지 보냈으면 true.
    /// </summary>
    private async Task<bool> SendPacedAsync(List<List<(int Xt, int Keysym, bool Down)>> letters)
    {
        if (_vm is not { IsConnected: true } vm) return false;
        if (IsTyping)
        {
            _letters.AddRange(letters);
            return false;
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
                    if (vm.Vnc != session || !vm.IsConnected) return false;
                }

                if (visible && sent % 5 == 0) _note.Report(Progress(), 100.0 * sent / letters.Count);
            }

            if (sent < letters.Count)
            {
                foreach (var (xt, keysym) in pressed) vm.SendScanKey(xt, keysym, false);
                // 한글을 넣던 중이면 게스트 입력기를 영문으로 되돌린다
                if (letters.Take(sent).Sum(l => l.Count(key => key is (SoftKeys.XtHangul, _, true))) % 2 != 0)
                    foreach (var down in new[] { true, false }) vm.SendScanKey(SoftKeys.XtHangul, KeySyms.Hangul, down);
            }

            return sent == letters.Count;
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

    /// <summary>누른 키를 게스트로 — 글을 넣는 동안은 섞이지 않게 그 뒤에 붙인다. 진행이 보이면 Esc 는 그만두는 키다.</summary>
    private void SendKey(int xt, int keysym, bool down)
    {
        if (!IsTyping) _vm?.SendScanKey(xt, keysym, down);
        else if (keysym != KeySyms.Escape || !_note.ShowsProgress) _letters.Add([(xt, keysym, down)]);
        else if (down) _typing!.Cancel();
    }

    /// <summary>
    ///     게스트의 CapsLock·NumLock 이 이 기기와 다르면 먼저 눌러 맞춘다 — 다른 창에서 바꾸고 오면 대소문자가 뒤집히고 키패드가
    ///     화살표가 된다. 이 기기의 상태는 지금 누른 키가 내는 글자로 안다.
    /// </summary>
    private void MatchLocks(KeyEventArgs e)
    {
        if (_vm is not { GuestLeds: { } guest, AwaitsLeds: false } vm) return;

        if (e.PhysicalKey is not (PhysicalKey.CapsLock or PhysicalKey.NumLock)) // 직접 눌렀으면 그 키가 바꾼다
        {
            if (WrongLock(e, guest) is not { } key) return;

            foreach (var down in new[] { true, false }) SendKey(PhysicalKeys.ToXt(key), 0, down);
        }

        vm.AwaitsLeds = true; // 그동안 또 누르면 도로 바뀐다
    }

    /// <summary>이 키가 게스트에서 다른 글자가 되게 하는 잠금 키. Ctrl·Alt 와 함께 누른 단축키는 상관없다.</summary>
    private static PhysicalKey? WrongLock(KeyEventArgs e, KeyboardLeds guest)
    {
        var shift = e.KeyModifiers == KeyModifiers.Shift;
        if (!shift && e.KeyModifiers != KeyModifiers.None) return null;

        if (e.KeySymbol is [var letter] && char.IsAsciiLetter(letter))
            return char.IsAsciiLetterUpper(letter) != (shift != guest.CapsLock) ? PhysicalKey.CapsLock : null;

        var onKeypad = e.PhysicalKey is >= PhysicalKey.NumPad0 and <= PhysicalKey.NumPad9 or PhysicalKey.NumPadDecimal;
        var isNumber = e.KeySymbol is not null; // 아니면 화살표·Home 같은 키로 누른 것이다
        return onKeypad && !shift && isNumber != guest.NumLock ? PhysicalKey.NumLock : null;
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
