using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Platform;
using Avalonia.Input;
using Avalonia.Input.TextInput;
using Avalonia.Interactivity;

namespace ProxmoxClient.UI.Views.Controls;

/// <summary>
///     화면 키보드(Android·iOS)로 치는 글 — 입력 칸 대신 맡아 달라진 만큼만 셸·게스트로 넘긴다.
///     키보드는 조합하는 동안 앞 글자를 자꾸 바꾸므로(ㅎ → 하 → 한) 칸에 그대로 맡기면 단계마다 나가 글자가 깨진다.
///     더 이어질 수 있는 마지막 글자(한글·가나·한자)는 들고 있다가 다음 글자나 키가 올 때 넘긴다.
///     키보드는 자기가 바꾼 글과 커서가 그대로인지 살피다가 다르면 조합을 끊으므로, 친 글은 새로 시작할 때까지 지우지 않는다.
/// </summary>
public sealed class SoftText : TextInputMethodClient
{
    /// <summary>한 번에 이보다 길게 들어온 글은 붙여넣기로 본다.</summary>
    public const int PasteThreshold = 32;

    /// <summary>친 글을 이만큼까지만 기억한다.</summary>
    private const int MaxLength = 1000;

    private readonly TextBox _input;
    private IInputPane? _pane;

    /// <summary>키보드에 앞글로 보여 주는 빈칸 수 — 앞에 글이 없으면 지우기를 알리지 않는 키보드가 있다.</summary>
    private int _front;

    // 새로 시작한 뒤 친 글과 그 가운데 이미 넘긴 앞부분. 나머지는 들고 있는 글이다
    private string _text = string.Empty;
    private string _sent = string.Empty;
    private string _preedit = string.Empty;

    private TextSelection _selection;
    private bool _selected; // 키보드가 자리를 골랐다 — 이미 비운 자리여도 이어 오는 Delete 는 셸의 키가 아니다
    private bool _removed;
    private int _unknown;
    private int _shown;

    /// <param name="input">포커스를 받는 보이지 않는 칸. 글은 여기 남지 않는다.</param>
    public SoftText(TextBox input)
    {
        _input = input;
        input.AddHandler(InputElement.TextInputMethodClientRequestedEvent, OnClientRequested);
        input.AddHandler(InputElement.TextInputEvent, OnText, RoutingStrategies.Tunnel);
        input.AddHandler(InputElement.KeyDownEvent, OnKey, RoutingStrategies.Tunnel);
        input.LostFocus += (_, _) => Finish();
        input.AttachedToVisualTree += (_, _) => Watch(TopLevel.GetTopLevel(input)?.InputPane);
        input.DetachedFromVisualTree += (_, _) => Watch(null);
    }

    /// <summary>고정한 Ctrl·Alt 가 있다 — 그동안 치는 것은 글이 아니라 키이므로 들고 있지 않는다.</summary>
    public Func<bool>? AsKeys { get; init; }

    /// <summary>조합 중인 글(커서 자리에 그린다).</summary>
    public string Composing { get; private set; } = string.Empty;

    public event Action? ComposingChanged;

    /// <summary>새로 들어온 글.</summary>
    public event Action<string>? Typed;

    /// <summary>앞에 넘긴 글의 끝에서 한 글자를 지웠다.</summary>
    public event Action? Erased;

    /// <summary>들고 있던 글을 꺼내고 새로 시작한다 — 받는 쪽은 다른 글·키를 보내기 전에 부른다.</summary>
    public string Take()
    {
        var held = _text[_sent.Length..];
        if (_text.Length > 0) Restart();
        return held;
    }

    /// <summary>들고 있던 글을 넘긴다.</summary>
    public void Finish()
    {
        if (Take() is { Length: > 0 } held) Typed?.Invoke(held);
    }

    // ------------------------------------------------------------ 키보드가 바꾸는 것

    private void OnText(object? sender, TextInputEventArgs e)
    {
        e.Handled = true;
        RemoveSelected();
        _unknown = 0; // 앞글의 빈칸을 글로 바꾼 것은 지우기가 아니다(새로 시작하기 전의 조합 자리를 아직 기억하는 키보드)
        _text = _text.Insert(_selection.Start - _front, e.Text ?? string.Empty);
        Send();
    }

    private void OnKey(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Delete && _selected)
        {
            RemoveSelected(); // 키보드가 글을 지우거나 바꿀 때는 그 자리를 고르고 Delete 를 누른다
        }
        else if (e.Key == Key.Back && e.KeyModifiers == KeyModifiers.None && _shown > 0)
        {
            if (!_selected) _selection = new TextSelection(_shown - (_text.Length > 0 && char.IsLowSurrogate(_text[^1]) ? 2 : 1), _shown);
            RemoveSelected();
            Send();
        }
        else
        {
            if (_text.Length == 0) Restart(); // Enter 를 친 키보드는 커서가 한 칸 나아간 줄 안다
            return;
        }

        e.Handled = true;
    }

    /// <summary>고른 자리를 지운다. 바꿀 글이 바로 뒤에 올 수 있으므로 아직 넘기지는 않는다.</summary>
    private void RemoveSelected()
    {
        _selected = false;
        var (start, end) = _selection;
        if (start == end) return;

        _removed = true;
        _text = _text.Remove(Math.Max(0, start - _front), Math.Max(0, end - Math.Max(start, _front)));
        if (start < _front)
        {
            _unknown += Math.Min(end, _front) - start; // 새로 시작하기 전에 넘긴 글의 끝
            _front = start;
        }

        _selection = new TextSelection(start, start);
    }

    /// <summary>앞에 넘긴 글과 달라진 만큼 — 바뀐 뒤쪽을 지우고 새 글을 넘긴다.</summary>
    private void Send()
    {
        var (text, sent) = (_text, _sent);
        var same = sent.AsSpan().CommonPrefixLength(text);
        if (same > 0 && char.IsHighSurrogate(text[same - 1])) same--;
        var erased = _unknown + sent[same..].EnumerateRunes().Count();
        var fresh = text[same..];
        var key = AsKeys?.Invoke() == true;
        var held = !key && Composes(fresh) ? 1 : 0;

        // 받는 쪽이 보내면서 Take 를 불러도 겹치지 않게 비워 둔다
        (_text, _sent, _unknown, _removed) = (string.Empty, string.Empty, 0, false);
        for (; erased > 0; erased--) Erased?.Invoke();
        if (fresh.Length > held) Typed?.Invoke(fresh[..^held]);

        if (key || _front + text.Length == 0 || held == 0 && text.Length > MaxLength) Restart();
        else Remember(text, text[..^held]);
    }

    /// <summary>
    ///     글을 비운다 — 커서가 뜻밖의 자리로 가야 키보드가 알아채고 조합을 끊는다. 앞서 알린 자리와 같으면 Android 가 전하지 않고,
    ///     그 앞뒤는 키보드가 짐작하던 자리일 수 있다(한 글자를 지웠거나 넣었다).
    /// </summary>
    private void Restart()
    {
        _front = _shown > 2 ? 1 : _shown + 2;
        Remember(string.Empty, string.Empty);
    }

    private void Remember(string text, string sent)
    {
        (_text, _sent) = (text, sent);
        _shown = _front + text.Length;
        _selection = new TextSelection(_shown, _shown);
        RaiseSurroundingTextChanged();
        RaiseSelectionChanged();
        ShowComposing();
    }

    private void ShowComposing()
    {
        var composing = _text[_sent.Length..] + _preedit;
        if (composing == Composing) return;

        Composing = composing;
        ComposingChanged?.Invoke();
    }

    /// <summary>마지막 글자가 더 이어질 수 있는 글 — 한글·가나·한자나 이모지의 앞 반쪽으로 끝난다. 붙여넣은 글은 한 번에 넘긴다.</summary>
    private static bool Composes(string text)
    {
        return text.Length is > 0 and <= PasteThreshold && !text.Contains('\n') &&
               (text[^1] >= '\u1100' && char.IsLetter(text[^1]) || char.IsHighSurrogate(text[^1]));
    }

    // ------------------------------------------------------------ 키보드에 알려 주는 것

    /// <summary>키보드가 이 칸에 붙는다 — 아직 뜨지 않은 키보드는 커서 자리를 듣지 못하고 맨 앞으로 안다.</summary>
    private void OnClientRequested(object? sender, TextInputMethodClientRequestedEventArgs e)
    {
        Finish();
        _front = _pane is null or { State: InputPaneState.Open } ? 1 : 0;
        Remember(string.Empty, string.Empty);
        e.Client = this;
    }

    private void Watch(IInputPane? pane)
    {
        if (_pane is not null) _pane.StateChanged -= OnPaneChanged;
        _pane = pane;
        if (_pane is not null) _pane.StateChanged += OnPaneChanged;
    }

    private void OnPaneChanged(object? sender, InputPaneStateEventArgs e)
    {
        if (e.NewState == InputPaneState.Open && _input.IsFocused && _shown == 0) Restart();
    }

    public override Visual TextViewVisual => _input;

    public override bool SupportsPreedit => true;

    public override bool SupportsSurroundingText => true;

    public override string SurroundingText => new string(' ', _front) + _text;

    public override Rect CursorRectangle => new(_input.Bounds.Size);

    public override TextSelection Selection
    {
        get => _selection;
        set
        {
            if (_removed) Send(); // 바꿀 글이 오지 않았다 — 지우기만 했다
            var end = _front + _text.Length;
            _selected = value.Start != value.End;
            _selection = _selected
                ? new TextSelection(Math.Clamp(value.Start, 0, end), Math.Clamp(value.End, 0, end))
                : new TextSelection(end, end);
        }
    }

    /// <summary>iOS 의 일본어·중국어 — 고르는 동안의 글을 따로 알려 주고, 다 되면 글로 넣는다.</summary>
    public override void SetPreeditText(string? preeditText)
    {
        Finish();
        _preedit = preeditText ?? string.Empty;
        ShowComposing();
    }

    public override void ExecuteContextMenuAction(ContextMenuAction action)
    {
        if (action == ContextMenuAction.Paste) _input.Paste();
    }
}
