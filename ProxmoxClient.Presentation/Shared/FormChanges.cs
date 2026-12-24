using ProxmoxClient.Presentation.Guest;

namespace ProxmoxClient.Presentation.Shared;

/// <summary>입력 창에서 무엇을 적었는지 — 보내기 전 확인 창에 보일 줄.</summary>
public static class FormChanges
{
    private const int MaxLength = 60;
    private const int MaxNames = 10;

    /// <param name="changedOnly">고칠 때 — 바뀐 칸만. 아니면(새로 만들 때) 적힌 칸 모두.</param>
    /// <param name="hidden">다른 것을 골라 사라진 칸 — 적혀 있던 값은 이제 해당하지 않는다(서버에서 지우거나, 남아도 쓰지 않는다).</param>
    public static IReadOnlyList<string> Lines(IReadOnlyList<FormField> fields,
        IReadOnlyDictionary<string, string> values, bool changedOnly, IReadOnlyCollection<FormField>? hidden = null)
    {
        var lines = new List<string>();
        foreach (var field in fields)
        {
            if (field.NoticeText?.Invoke(values) is { } notice) lines.Add(notice);
            if (!field.IsInput || field.Key == FormHelpers.ConfirmKey) continue;

            var value = values.GetValueOrDefault(field.Key, string.Empty);
            var isSet = field is { Kind: FormFieldKind.MultiChoice, IsOrdered: false } or { HasPriorities: true };
            var changed = isSet ? !SameItems(value, Before(field)) : value != Before(field);
            var blank = value.Length == 0 || field.Kind == FormFieldKind.Bool && value == "0";
            if (changed || !changedOnly && !blank)
                lines.Add($"{UiText.T(field.LabelKey)}: {(hidden?.Contains(field) == true ? Gone(field) : Describe(field, value, changed))}");
        }

        return lines;
    }

    /// <summary>처음 값 — 앞뒤 공백처럼 창이 다듬는 차이는 바뀐 것으로 보지 않는다.</summary>
    private static string Before(FormField field)
    {
        return field.Kind == FormFieldKind.Bool ? field.Initial == "1" ? "1" : "0"
            : field.Trim ? field.Initial.Trim() : field.Initial;
    }

    /// <summary>여러 개 고르기는 고른 차례가 뜻이 없다(<see cref="FormField.IsOrdered" /> 이면 있다).</summary>
    private static bool SameItems(string left, string right)
    {
        return Items(left).SetEquals(Items(right));

        static HashSet<string> Items(string list) =>
            [.. list.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)];
    }

    private static string Gone(FormField field)
    {
        var gone = UiText.T("FormChange_Gone");
        return IsPrivate(field) ? gone : $"{Text(field, Before(field))} → {gone}";
    }

    /// <summary>비밀번호·키와 긴 글은 값을 보이지 않는다.</summary>
    private static bool IsPrivate(FormField field) => field.Kind is FormFieldKind.Password or FormFieldKind.Multiline;

    private static string Describe(FormField field, string value, bool changed)
    {
        if (IsPrivate(field))
            return UiText.T(value.Length == 0 ? "FormChange_Empty" : field.Initial.Length > 0 ? "FormChange_Changed" : "FormChange_Entered");

        var before = Before(field);
        if (field.Kind == FormFieldKind.TagColors) return TagColors.Changes(before, value);

        return changed && before.Length > 0 && field.Kind != FormFieldKind.Bool
            ? $"{Text(field, before)} → {Text(field, value)}"
            : Text(field, value);
    }

    private static string Text(FormField field, string value)
    {
        if (field.Kind == FormFieldKind.Bool) return UiText.T(value == "1" ? "FormChange_On" : "FormChange_Off");
        if (value.Length == 0 && field.Kind != FormFieldKind.Choice) return UiText.T("FormChange_Empty");
        if (field.HasPriorities) return PriorityList.Describe(value);

        var text = field.Kind == FormFieldKind.MultiChoice ? Names(field, value.Split(',')) : Name(field, value);
        return text.Length > MaxLength && field.Kind != FormFieldKind.MultiChoice ? text[..MaxLength] + "…" : text;
    }

    private static string Names(FormField field, IReadOnlyList<string> values)
    {
        var names = string.Join(", ", values.Take(MaxNames).Select(v => Name(field, v)));
        return values.Count > MaxNames ? UiText.T("FormChange_More", names, values.Count) : names;
    }

    private static string Name(FormField field, string value)
    {
        var label = field.Choices?.FirstOrDefault(c => c.Value == value).Label;
        return label is { Length: > 0 } ? UiText.T(label) : value.Length > 0 ? value : UiText.T("FormChange_Empty");
    }
}
