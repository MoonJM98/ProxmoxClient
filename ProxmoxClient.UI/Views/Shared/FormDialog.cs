using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using ProxmoxClient.Core.Api;
using ProxmoxClient.Core.Api.Versioning;
using ProxmoxClient.UI.Localization;
using ProxmoxClient.UI.Platform;
using ProxmoxClient.UI.Services;

namespace ProxmoxClient.UI.Views.Shared;

/// <summary>
///     입력 대화상자 — 칸 정의(<see cref="FormField" />)를 받아 화면 위에 띄운다. 돌려주는 것은 값(키 → 문자열), 취소하면 null.
/// </summary>
public sealed class FormDialog : FormSheet
{
    private readonly List<FormInput> _inputs;
    private readonly Func<IReadOnlyDictionary<string, string>, string?>? _validate;
    private readonly Func<IReadOnlyDictionary<string, string>, Task>? _send;
    private readonly AdvancedToggle _advanced = new();
    private readonly List<string> _submits;
    private readonly HashSet<FormInput> _shownFirst;
    private string? _pressed;

    private FormDialog(string title, IReadOnlyList<FormField> fields,
        Func<IReadOnlyDictionary<string, string>, string?>? validate, ApiFeature? target,
        Func<IReadOnlyDictionary<string, string>, Task>? send) : base(title)
    {
        _validate = validate;
        _send = send;
        var shown = Available(fields, target).ToLookup(field => field.Kind == FormFieldKind.Submit);
        _inputs = shown[false].Select(field => new FormInput(field, Values)).ToList();
        _submits = shown[true].Select(field => field.Key).ToList();
        if (_submits.Count > 0) UseSubmits(shown[true].Select(field => (L.T(field.LabelKey), (Action)(() => _pressed = field.Key))));
        AddInputs();
        foreach (var input in _inputs)
        {
            input.Changed += UpdateShown;
            input.Filled += Fill;
        }

        _advanced.IsCheckedChanged += (_, _) => UpdateShown();
        Options.Add(_advanced);
        UpdateShown();
        _shownFirst = _inputs.Where(i => i.IsNeeded).ToHashSet();
    }

    /// <summary>칸을 차례로 놓는다 — 접을 수 있는 구역은 다음 구역 제목까지를 한 묶음으로 넣는다.</summary>
    private void AddInputs()
    {
        var into = Body;
        Expander? fold = null;
        foreach (var input in _inputs)
        {
            if (input.Field.Kind == FormFieldKind.Section)
            {
                fold = null;
                into = Body;
            }

            if (input.Field.CanFold)
            {
                var group = new StackPanel { Spacing = 10 };
                fold = new Expander { Header = L.T(input.Field.LabelKey), Content = group, HorizontalAlignment = HorizontalAlignment.Stretch };
                Body.Add(fold);
                into = group.Children;
                continue;
            }

            into.Add(input);
            if (fold is not null && input.Field.Initial is not ("" or "0")) fold.IsExpanded = true;
        }
    }

    /// <summary>값만 받는다 — 확인하면 닫고 돌려준다. 받은 값을 서버로 보낼 것이면 <see cref="SubmitAsync" /> 를 쓴다.</summary>
    public static Task<IReadOnlyDictionary<string, string>?> ShowAsync(string title, IReadOnlyList<FormField> fields,
        Func<IReadOnlyDictionary<string, string>, string?>? validate = null, ApiFeature? target = null)
    {
        return RunAsync(new FormDialog(title, fields, validate, target, null));
    }

    /// <summary>
    ///     받은 값을 창을 둔 채 보낸다 — 서버를 바꾸는 요청은 무엇이 바뀌는지 보이고 한 번 더 확인한다(<see cref="WriteConfirmation" />).
    /// </summary>
    public static Task<IReadOnlyDictionary<string, string>?> SubmitAsync(string title, IReadOnlyList<FormField> fields,
        Func<IReadOnlyDictionary<string, string>, Task> send,
        Func<IReadOnlyDictionary<string, string>, string?>? validate = null, ApiFeature? target = null)
    {
        return RunAsync(new FormDialog(title, fields, validate, target, send));
    }

    public static IReadOnlyList<FormField> Available(IReadOnlyList<FormField> fields, ApiFeature? target)
    {
        return fields.Where(f => f.Requires is not { IsAvailable: false } && (target?.Accepts(f.Key) ?? true))
            .ToList();
    }

    private static async Task<IReadOnlyDictionary<string, string>?> RunAsync(FormDialog dialog)
    {
        return await dialog.RunAsync() ? dialog.Values() : null;
    }

    protected override bool HasDraft => _inputs.Exists(input => input.HasDraft);

    protected override bool Check()
    {
        var wrong = _inputs.Where(input => !input.Check()).ToList();
        if (wrong.Count > 0)
        {
            Reveal(wrong[0]);
            return false;
        }

        Error.Text = _validate?.Invoke(Values());
        if (string.IsNullOrEmpty(Error.Text)) return true;

        _advanced.IsChecked = true; // 접어 둔 고급 칸 때문일 수 있다
        return false;
    }

    protected override async Task SendAsync()
    {
        if (_send is null) return;

        var values = Values();
        // 확인 흐름은 AsyncLocal 이라 보내기와 같은 메서드에서 시작한다. 이름을 적어 확인한 창은 다시 묻지 않는다
        using var flow = WriteConfirmation.Begin(Title, _inputs.Exists(i => i.IsNeeded && i.Field.IsConfirmation), method =>
        {
            var editing = method == "PUT";
            // 고칠 때 다른 것을 골라 사라진 칸도 보인다
            var asked = _inputs.Where(i => i.IsNeeded || editing && _shownFirst.Contains(i)).ToList();
            return FormChanges.Lines([.. asked.Select(i => i.Field)], values, changedOnly: editing,
                hidden: [.. asked.Where(i => !i.IsNeeded).Select(i => i.Field)]);
        });
        await _send(values);
    }

    /// <summary>칸별 까닭은 그 칸 아래에, 나머지는 창 아래에.</summary>
    protected override void ShowRefusal(ProxmoxApiException ex)
    {
        var wrong = _inputs.Where(i => i.IsNeeded && ex.FieldErrors.ContainsKey(i.Field.Key)).ToList();
        foreach (var input in wrong) input.Problem = ex.FieldErrors[input.Field.Key];

        if (wrong.Count == 0 || wrong.Count < ex.FieldErrors.Count) base.ShowRefusal(ex);
        else Error.Text = L.T("FormDialog_FixFields");
        if (wrong.Count > 0) Reveal(wrong[0]);
    }

    private Dictionary<string, string> Values()
    {
        return _inputs.Where(i => i.Field.IsInput).Select(i => (i.Field.Key, i.Value))
            .Concat(_submits.Select(key => (key, key == _pressed ? "1" : "0")))
            .ToDictionary(StringComparer.Ordinal);
    }

    private void Fill(IReadOnlyDictionary<string, string> values)
    {
        foreach (var input in _inputs)
            if (values.TryGetValue(input.Field.Key, out var value)) input.Fill(value);
    }

    /// <summary>지금 값에 필요한 칸만 보인다 — 한 칸이 사라지면 그 칸을 보는 다른 칸도 달라지므로 멎을 때까지.</summary>
    private void UpdateShown()
    {
        for (var pass = 0; pass <= _inputs.Count; pass++)
        {
            foreach (var input in _inputs) input.Follow(Values()); // 새로 보이는 칸의 값도 안내에 들어간다
            var values = Values();
            if (_inputs.Count(i => i.UpdateNeeded(values)) == 0) break;
        }

        _advanced.IsVisible = _inputs.Exists(i => i.IsNeeded && i.Field.Advanced);
        foreach (var input in _inputs)
            input.IsVisible = input.IsNeeded && (!input.Field.Advanced || _advanced.IsChecked == true);
        CanSend = !_inputs.Exists(i => i.IsNeeded && i.Field.IsBlocking);
        if (_submits.Count > 0) return;

        // 이름을 적어 확인하는 일은 되돌릴 수 없다 — 단추에 하는 일을 적고 붉게
        var confirm = _inputs.Find(i => i.IsNeeded && i.Field.IsConfirmation)?.Field;
        Submit.Content = L.T(confirm?.SubmitKey ?? "Common_Ok");
        Submit.Classes.Set("destructive", confirm is not null);
    }

    private void Reveal(FormInput input)
    {
        if (input.Field.Advanced) _advanced.IsChecked = true;
        if (input.FindLogicalAncestorOfType<Expander>() is { } fold) fold.IsExpanded = true;
        Dispatcher.UIThread.Post(() =>
        {
            input.BringIntoView();
            if (!PlatformInfo.IsTouch) input.FocusEditor(); // 손가락 화면은 키보드가 까닭을 가린다
        });
    }
}
