using ProxmoxClient.Core.Api;
using ProxmoxClient.Core.Api.Versioning;

namespace ProxmoxClient.Presentation.Shared;

/// <summary>노드·데이터센터 표 버튼들이 함께 쓰는 입력·삭제 흐름. 화면과 무관한 값 도우미는 <see cref="FormHelpers" />.</summary>
public static class ActionHelpers
{
    /// <param name="appliesTo">지울 수 있는 행인지 — 아니면 까닭(blockedKey)을 꺼진 단추에 보인다.</param>
    public static TableAction DeleteAction(
        Func<IReadOnlyDictionary<string, string>, string> confirm,
        Func<IReadOnlyDictionary<string, string>, Task<string>> delete,
        string doneKey, Func<IReadOnlyDictionary<string, string>, bool>? appliesTo = null, string? blockedKey = null)
    {
        return new TableAction
        {
            LabelKey = "Action_Delete", IconKey = "IconTrash", NeedsSelection = true,
            AppliesTo = appliesTo, BlockedKey = blockedKey,
            Confirm = row => confirm(row!),
            Run = async (row, _) =>
            {
                await delete(row!);
                return UiText.T(doneKey);
            }
        };
    }

    /// <summary>입력을 받아 적용하고 완료 문구를 돌려준다(취소면 null).</summary>
    /// <param name="target">입력을 보낼 API 요청 — 서버가 모르는 파라미터 칸은 창에 두지 않는다.</param>
    public static async Task<string?> SubmitAsync(object? owner, string title, IReadOnlyList<FormField> fields,
        Func<IReadOnlyDictionary<string, string>, Task<string>> apply, string doneKey, bool titleIsKey = true,
        Func<IReadOnlyDictionary<string, string>, string?>? validate = null, ApiFeature? target = null)
    {
        var text = titleIsKey ? UiText.T(title) : title;
        return await AppUi.SubmitFormAsync(owner, text, fields, apply, validate, target) is null
            ? null
            : UiText.T(doneKey);
    }

    /// <summary>입력을 받아 서버 작업(UPID)을 시작하고 끝날 때까지 기다린다(<see cref="FormHelpers.RunTaskAsync" />).</summary>
    public static async Task<string?> SubmitTaskAsync(ProxmoxApiClient api, object? owner, string title,
        IReadOnlyList<FormField> fields, Func<IReadOnlyDictionary<string, string>, Task<string>> start,
        string doneKey, Func<IReadOnlyDictionary<string, string>, string?>? validate = null,
        ApiFeature? target = null)
    {
        // 작업이 시작되면 창을 닫고, 끝나기는 창 없이 기다린다
        var upid = string.Empty;
        return await AppUi.SubmitFormAsync(owner, title, fields, async values => upid = await start(values), validate,
            target) is null
            ? null
            : await FormHelpers.RunTaskAsync(api, Task.FromResult(upid), doneKey);
    }
}
