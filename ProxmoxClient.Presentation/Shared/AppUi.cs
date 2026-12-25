using ProxmoxClient.Core.Api;
using ProxmoxClient.Core.Api.Versioning;
using ProxmoxClient.Core.Models;

namespace ProxmoxClient.Presentation.Shared;

/// <summary>
///     공용 화면 로직이 앱에 맡기는 일 — 입력 대화상자·확인·보기 창. WPF 는 모달 창(주인 = Window),
///     Avalonia 는 화면 위 대화상자·화면 스택(주인 = Control, 쓰지 않을 때가 많다)으로 한다.
///     주인(owner)은 공용 코드가 들여다보지 않고 그대로 넘긴다.
/// </summary>
public interface IAppUi
{
    /// <summary>입력 대화상자 — 확인하면 입력 값, 취소하면 null.</summary>
    /// <param name="target">입력을 보낼 API 요청 — 서버가 모르는 파라미터 칸은 두지 않는다.</param>
    Task<IReadOnlyDictionary<string, string>?> FormAsync(object? owner, string title, IReadOnlyList<FormField> fields,
        Func<IReadOnlyDictionary<string, string>, string?>? validate, ApiFeature? target);

    /// <summary>
    ///     입력을 받아 서버에 보낸다 — 보낸 값, 취소하면 null. Avalonia 는 창을 둔 채 보내고 서버가 받아들인 뒤에 닫는다
    ///     (거절하면 적은 값이 남고 까닭이 보인다). WPF 는 창을 닫은 뒤 보낸다.
    /// </summary>
    /// <param name="send">보내기 — 안에서 더 물어 보고 그만두려면 <see cref="WriteCancelledException" /> 을 던진다.</param>
    async Task<IReadOnlyDictionary<string, string>?> SubmitFormAsync(object? owner, string title,
        IReadOnlyList<FormField> fields, Func<IReadOnlyDictionary<string, string>, Task> send,
        Func<IReadOnlyDictionary<string, string>, string?>? validate, ApiFeature? target)
    {
        if (await FormAsync(owner, title, fields, validate, target) is not { } values) return null;

        using var flow = BeginWrite(title, false);
        try
        {
            await send(values);
            return values;
        }
        catch (WriteCancelledException)
        {
            return null;
        }
    }

    /// <summary>
    ///     입력을 받은 뒤 서버를 바꾸는 동안 — Avalonia 는 쓰기 확인 흐름(이 작업 이름, confirmed 면 이미 물었으니 다시 묻지 않는다),
    ///     WPF 는 없음(null).
    /// </summary>
    IDisposable? BeginWrite(string title, bool confirmed);

    /// <summary>표 등 화면 하나를 띄운다(WPF 모달 창 · Avalonia 새 화면). 결과 문구(없으면 null).</summary>
    string? ShowView(object? owner, string title, ViewSpec content);

    /// <summary>목록을 띄워 하나를 고르게 한다 — 고른 행, 그냥 닫으면 null. WPF 는 고른 뒤에도 창을 직접 닫아야 한다.</summary>
    /// <param name="content">고른 행을 넘길 곳을 받아 목록을 만든다.</param>
    Task<IReadOnlyDictionary<string, string>?> PickAsync(object? owner, string title,
        Func<Action<IReadOnlyDictionary<string, string>>, TableSpec> content)
    {
        IReadOnlyDictionary<string, string>? picked = null;
        ShowView(owner, title, content(row => picked = row));
        return Task.FromResult(picked);
    }

    /// <summary>긴 글을 보기 창으로. 결과 문구(없으면 null).</summary>
    string? ShowText(object? owner, string title, string text);

    /// <summary>새 API 토큰의 비밀 값 — 지금만 볼 수 있다. 닫을 때까지 기다린다. WPF 는 글 창이다.</summary>
    Task ShowTokenSecretAsync(object? owner, string tokenId, string secret)
    {
        ShowText(owner, UiText.T("DcTokens_SecretTitle"), UiText.T("DcTokens_Secret", tokenId, secret));
        return Task.CompletedTask;
    }

    /// <summary>서버가 만든 백업 암호화 키 — 지금만 볼 수 있다. 보관하고 닫을 때까지 기다린다. WPF 는 글 창이다.</summary>
    Task ShowEncryptionKeyAsync(object? owner, string server, string storage, string key)
    {
        ShowText(owner, UiText.T("Rs_KeyTitle"), key);
        return Task.CompletedTask;
    }

    /// <summary>바뀐 내용(diff)을 보기 창으로 — Avalonia 는 더한 줄과 뺀 줄을 색으로 나눈다.</summary>
    string? ShowDiff(object? owner, string title, string diff)
    {
        return ShowText(owner, title, diff);
    }

    /// <summary>글을 클립보드에 복사한다. WPF 는 글 창으로 보인다.</summary>
    Task CopyAsync(object? owner, string title, string text)
    {
        ShowText(owner, title, text);
        return Task.CompletedTask;
    }

    /// <summary>경고 예/아니오 확인 — 예면 true. destructive 면 Avalonia 는 확인 단추를 위험 표시(빨강)로 한다.</summary>
    /// <param name="confirmText">확인 단추의 글(예: 게스트 열기) — WPF 는 보지 않는다.</param>
    Task<bool> ConfirmAsync(object? owner, string text, string title, bool destructive, string? confirmText);

    /// <summary>알림 — 읽고 닫는다. WPF 는 글 보기 창이다.</summary>
    Task AlertAsync(object? owner, string text, string title)
    {
        ShowText(owner, title, text);
        return Task.CompletedTask;
    }

    /// <summary>기다리는 동안 하는 일을 보인다 — Dispose 하면 사라진다. WPF 는 보이지 않는다.</summary>
    IDisposable? ShowBusy(string text)
    {
        return null;
    }

    /// <summary>서버 작업이 끝날 때까지 기다린다 — Avalonia 는 결과를 알리는 쪽(TaskTracker)과 함께 기다린다.</summary>
    Task<PveTask> WaitTaskAsync(ProxmoxApiClient api, string upid)
    {
        return api.WaitTaskAsync(upid);
    }

    /// <summary>
    ///     작업 로그를 띄우고 닫을 때까지 기다린다 — 사용자가 뒤로 와서 하던 일을 이어도 되면 true(연결이 끊겨 닫혔으면 false).
    ///     WPF 는 작업이 끝난 뒤 글로 보인다.
    /// </summary>
    async Task<bool> ShowTaskLogAsync(object? owner, ProxmoxApiClient api, string upid)
    {
        var task = await WaitTaskAsync(api, upid);
        var lines = await api.Tasks.LogAsync(task.Node, upid, 500);
        ShowText(owner, task.Status, string.Join('\n', lines.Select(line => line.GetValueOrDefault("t"))));
        return true;
    }

    /// <summary>
    ///     되돌릴 수 없는 작업 버튼의 아이콘 — Avalonia 는 휴지통(확인 창이 위험 표시가 된다), WPF 는 작업에 맞는 아이콘 그대로.
    /// </summary>
    string DestructiveIcon(string icon);
}

/// <summary>앱이 시작할 때 넣는 <see cref="IAppUi" /> 와, 공용 코드가 부르는 짧은 이름들.</summary>
public static class AppUi
{
    private static IAppUi? _current;

    public static IAppUi Current
    {
        get => _current ?? throw new InvalidOperationException("AppUi.Current 를 앱 시작 때 넣어야 한다");
        set => _current = value;
    }

    public static Task<IReadOnlyDictionary<string, string>?> FormAsync(object? owner, string title,
        IReadOnlyList<FormField> fields, Func<IReadOnlyDictionary<string, string>, string?>? validate = null,
        ApiFeature? target = null)
    {
        return Current.FormAsync(owner, title, fields, validate, target);
    }

    /// <summary>입력을 받아 서버에 보낸다 — 보낸 값, 취소하면 null.</summary>
    public static Task<IReadOnlyDictionary<string, string>?> SubmitFormAsync(object? owner, string title,
        IReadOnlyList<FormField> fields, Func<IReadOnlyDictionary<string, string>, Task> send,
        Func<IReadOnlyDictionary<string, string>, string?>? validate = null, ApiFeature? target = null)
    {
        return Current.SubmitFormAsync(owner, title, fields, send, validate, target);
    }

    public static IDisposable? BeginWrite(string title, bool confirmed = false)
    {
        return Current.BeginWrite(title, confirmed);
    }

    public static string? ShowView(object? owner, string title, ViewSpec content)
    {
        return Current.ShowView(owner, title, content);
    }

    public static Task<IReadOnlyDictionary<string, string>?> PickAsync(object? owner, string title,
        Func<Action<IReadOnlyDictionary<string, string>>, TableSpec> content)
    {
        return Current.PickAsync(owner, title, content);
    }

    public static string? ShowText(object? owner, string title, string text)
    {
        return Current.ShowText(owner, title, text);
    }

    public static string? ShowDiff(object? owner, string title, string diff)
    {
        return Current.ShowDiff(owner, title, diff);
    }

    /// <summary>글을 클립보드에 복사한다.</summary>
    public static Task CopyAsync(object? owner, string title, string text)
    {
        return Current.CopyAsync(owner, title, text);
    }

    public static Task ShowTokenSecretAsync(object? owner, string tokenId, string secret)
    {
        return Current.ShowTokenSecretAsync(owner, tokenId, secret);
    }

    public static Task ShowEncryptionKeyAsync(object? owner, string server, string storage, string key)
    {
        return Current.ShowEncryptionKeyAsync(owner, server, storage, key);
    }

    public static Task<bool> ConfirmAsync(object? owner, string text, string title, bool destructive = false,
        string? confirmText = null)
    {
        return Current.ConfirmAsync(owner, text, title, destructive, confirmText);
    }

    public static Task AlertAsync(object? owner, string text, string title)
    {
        return Current.AlertAsync(owner, text, title);
    }

    public static IDisposable? ShowBusy(string text)
    {
        return Current.ShowBusy(text);
    }

    public static Task<bool> ShowTaskLogAsync(object? owner, ProxmoxApiClient api, string upid)
    {
        return Current.ShowTaskLogAsync(owner, api, upid);
    }

    public static string DestructiveIcon(string icon)
    {
        return Current.DestructiveIcon(icon);
    }
}
