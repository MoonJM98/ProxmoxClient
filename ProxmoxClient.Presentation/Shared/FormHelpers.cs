using ProxmoxClient.Core.Api;
using ProxmoxClient.Core.Models;

namespace ProxmoxClient.Presentation.Shared;

/// <summary>서버 작업이 실패로 끝났다 — 작업을 지켜보는 앱(Avalonia)은 그 까닭을 이미 알렸다.</summary>
public sealed class TaskFailedException(string status) : InvalidOperationException(status);

/// <summary>입력 값·서버 작업 도우미 — 두 앱의 ActionHelpers 가운데 대화상자와 무관한 부분.</summary>
public static class FormHelpers
{
    /// <summary>서버 작업을 시작하고 끝날 때까지 기다린다 — 끝나면 결과 문구, 실패하면 서버가 적은 까닭을 예외로 알린다.</summary>
    public static async Task<string> RunTaskAsync(ProxmoxApiClient api, Task<string> start, string doneKey)
    {
        var upid = await start;
        if (upid.Length == 0) return UiText.T(doneKey);

        var task = await AppUi.Current.WaitTaskAsync(api, upid);
        return task.Succeeded ? DoneText(task, UiText.T(doneKey)) : throw new TaskFailedException(task.Status);
    }

    /// <summary>마친 작업의 결과 문구 — 경고가 있었으면 그 수를 덧붙인다.</summary>
    public static string DoneText(PveTask task, string done)
    {
        return task.Warnings.Length == 0 ? done : UiText.T("Task_DoneWithWarnings", done, task.Warnings);
    }

    /// <summary>확인하려고 한 번 더 적는 칸(대상 이름·비밀번호 다시)의 키.</summary>
    public const string ConfirmKey = "confirm";

    /// <summary>
    ///     되돌릴 수 없는 작업용 확인 칸 — 대상 이름을 그대로 입력해야 확인이 눌린다.
    /// </summary>
    /// <param name="submitKey">단추에 적을 하는 일.</param>
    /// <param name="expected">적어야 하는 이름 — 칸 위에 보인다.</param>
    public static FormField TypeToConfirmField(string submitKey = "Action_Delete", string? expected = null)
    {
        return new FormField
        {
            Key = ConfirmKey, LabelKey = expected is null ? "Action_TypeToConfirm" : UiText.T("St_TypeToConfirm", expected),
            Required = true, IsConfirmation = true, SubmitKey = submitKey
        };
    }

    public static Func<IReadOnlyDictionary<string, string>, string?> TypedMatches(string expected)
    {
        return values => values.TryGetValue(ConfirmKey, out var typed) && typed == expected
            ? null
            : UiText.T("Action_TypeToConfirmMismatch", expected);
    }

    /// <summary>비워 둔 선택 입력은 보내지 않는다 — 서버가 빈 값을 형식 오류로 거절하는 필드가 있다.</summary>
    public static Dictionary<string, string> NonEmpty(IReadOnlyDictionary<string, string> values)
    {
        return values.Where(kv => kv.Value.Length > 0)
            .ToDictionary(kv => kv.Key, kv => kv.Value, StringComparer.Ordinal);
    }

    /// <summary>
    ///     수정용 폼 — 값이 있는 칸은 그대로 보내고, 비운 칸은 "delete" 목록에 넣어 서버 설정에서 지운다.
    /// </summary>
    public static Dictionary<string, string> UpdateForm(IReadOnlyDictionary<string, string> values)
    {
        var form = NonEmpty(values);
        var cleared = values.Where(kv => kv.Value.Length == 0).Select(kv => kv.Key).ToList();
        if (cleared.Count > 0) form["delete"] = string.Join(",", cleared);
        return form;
    }

    /// <summary>행의 값 — 서버가 기본값인 필드는 아예 보내지 않으므로 없으면 빈칸.</summary>
    public static string Value(IReadOnlyDictionary<string, string> row, string key)
    {
        return row.TryGetValue(key, out var value) ? value : string.Empty;
    }

    /// <summary>여럿이면 앞의 몇 개만 — "100 web, 101 db…".</summary>
    public static string Names(IReadOnlyList<string> names, int shown = 5)
    {
        return string.Join(", ", names.Take(shown)) + (names.Count > shown ? "…" : "");
    }

    public static string Seg(string value)
    {
        return ProxmoxApiClient.PathSegment(value);
    }
}
