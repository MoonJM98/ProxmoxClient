using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.TextInput;

namespace UiSnapshot.Checks;

/// <summary>
///     Android 의 화면 키보드 흉내 — 기기에서 Avalonia 가 입력 칸에 하는 일을 같은 순서로 한다
///     (바꿀 자리를 고르고, Delete 를 누르고, 글을 넣고, 커서를 끝으로). 커서가 짐작한 자리에 없으면 조합을 끊는 것도 같다.
/// </summary>
internal sealed class AndroidKeyboard
{
    private readonly CheckContext _c;
    private readonly TextInputMethodClient _client;
    private TextSelection? _composing;
    private int _cursor; // 키보드가 짐작하는 자리
    private int _told = -1; // 앞서 들은 자리 — 같은 자리를 다시 알리면 Android 가 키보드에 전하지 않는다

    public AndroidKeyboard(CheckContext c, TextBox input)
    {
        _c = c;
        var ask = new TextInputMethodClientRequestedEventArgs { RoutedEvent = InputElement.TextInputMethodClientRequestedEvent };
        input.RaiseEvent(ask);
        _client = ask.Client!;
    }

    /// <summary>키보드가 보는 글.</summary>
    public string Text => _client.SurroundingText;

    /// <summary>조합하는 글을 단계마다 바꾼다(setComposingText).</summary>
    public void Compose(params string[] steps)
    {
        foreach (var step in steps)
        {
            var start = Replace(step);
            _composing = Within(start, start + step.Length);
            Listen();
        }
    }

    /// <summary>다 된 글(commitText).</summary>
    public void Commit(string text)
    {
        Replace(text);
        _composing = null;
    }

    /// <summary>한글 한 글자를 다 치고 이어서 다음 글자를 친다 — "ㅎ하한", "ㄱ그글".</summary>
    public void Hangul(params string[] letters)
    {
        foreach (var letter in letters)
        {
            foreach (var step in letter) Compose(step.ToString());
            Commit(letter[^1..]);
        }
    }

    /// <summary>앞 글자를 지운다(deleteSurroundingText).</summary>
    public void Delete()
    {
        var at = _client.Selection.End;
        _client.Selection = new TextSelection(at, at);
        var start = Math.Max(0, at - 1);
        Remove(start, at);
        _client.Selection = new TextSelection(start, start);
        _cursor = Math.Max(0, _cursor - 1);
        _c.Pump(80);
        Listen();
    }

    public void Key(Key key)
    {
        _c.Window.KeyPress(key, RawInputModifiers.None, PhysicalKey.None, null);
        _c.Window.KeyRelease(key, RawInputModifiers.None, PhysicalKey.None, null);
        _composing = null;
        _cursor = key == Avalonia.Input.Key.Back ? Math.Max(0, _cursor - 1) : _cursor + 1; // 지우기 아니면 Enter
        _c.Pump(80);
        Listen();
    }

    private int Replace(string text)
    {
        Listen();
        var (start, end) = _composing ?? _client.Selection;
        if (end > start) Remove(start, end);
        _c.Window.KeyTextInput(text);
        _client.Selection = new TextSelection(start + text.Length, start + text.Length);
        _cursor += text.Length - (end - start);
        _composing = null;
        _c.Pump(80);
        return start;
    }

    private void Listen()
    {
        var cursor = _client.Selection.End;
        if (cursor == _told) return;

        _told = cursor;
        if (cursor == _cursor) return;

        _cursor = cursor;
        _composing = null;
    }

    private void Remove(int start, int end)
    {
        _client.Selection = new TextSelection(start, end);
        _c.Window.KeyPress(Avalonia.Input.Key.Delete, RawInputModifiers.None, PhysicalKey.None, null);
    }

    private TextSelection Within(int start, int end)
    {
        return new TextSelection(Math.Min(start, Text.Length), Math.Min(end, Text.Length));
    }
}
