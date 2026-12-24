using ProxmoxClient.Core.Api.Versioning;
using ProxmoxClient.Presentation.Guest.Tabs;

namespace ProxmoxClient.Presentation.Shared;

/// <summary>
///     공용 코드가 만드는 화면의 설계도 — 표·글 편집·하위 탭. 각 앱이 자기 컨트롤(WPF TableTab · Avalonia TableTab 등)로
///     만든다(앱마다 ViewSpecs.Build). 생성자 매개변수는 두 앱 컨트롤의 생성자와 같다.
/// </summary>
public abstract class ViewSpec;

/// <summary>서버 목록 하나를 보여 주는 표 — 앱의 TableTab 생성자와 같다.</summary>
public sealed class TableSpec(
    Func<Task<IReadOnlyList<IReadOnlyDictionary<string, string>>>> load,
    IReadOnlyList<TableColumn> columns,
    string hintKey,
    IReadOnlyList<TableAction>? actions = null,
    bool filterable = false,
    Action<IReadOnlyDictionary<string, string>, object?>? open = null) : ViewSpec
{
    public Func<Task<IReadOnlyList<IReadOnlyDictionary<string, string>>>> Load { get; } = load;

    public IReadOnlyList<TableColumn> Columns { get; } = columns;

    public string HintKey { get; } = hintKey;

    public IReadOnlyList<TableAction>? Actions { get; } = actions;

    public bool Filterable { get; } = filterable;

    /// <summary>행을 두 번 누르면 부를 동작 — 둘째 값은 대화상자의 주인(<see cref="TableAction.Run" /> 과 같다).</summary>
    public Action<IReadOnlyDictionary<string, string>, object?>? Open { get; } = open;

    /// <summary>열 수 있는 행인지(없으면 모두) — 못 여는 행은 휴대폰에서 상세 시트가 뜬다. WPF 는 보지 않는다.</summary>
    public Func<IReadOnlyDictionary<string, string>, bool>? CanOpen { get; init; }

    /// <summary>휴대폰에서 카드를 누르면 상세 시트 대신 바로 연다(시트는 길게 눌러). WPF 는 보지 않는다.</summary>
    public bool TapOpens { get; init; }

    /// <summary>
    ///     다른 행에 딸린 행이 있는 표(디스크와 파티션) — 정렬해도 딸린 행은 제 행 바로 아래에 붙어 다닌다.
    ///     행의 이름이 든 필드와, 딸린 행이 그 이름을 적은 필드. WPF 는 보지 않는다.
    /// </summary>
    public (string NameKey, string ParentKey)? Nested { get; init; }

    /// <summary>상태를 지켜보는 표 — 보이는 동안 저절로 새로 읽는다. WPF 는 보지 않는다.</summary>
    public bool IsLive { get; init; }

    /// <summary>표 위의 안내 — 목록과 함께 읽는다. 알릴 것이 없으면 null.</summary>
    public Func<Task<TableBanner?>>? Banner { get; init; }

    /// <summary>
    ///     PC 에서 마우스로 줄을 끌어 옮기기 — 끈 행과, 놓은 자리 바로 뒤의 행(맨 끝이면 null)으로 할 작업을 만든다.
    ///     WPF 는 보지 않는다.
    /// </summary>
    public Func<IReadOnlyDictionary<string, string>, IReadOnlyDictionary<string, string>?, TableAction>? Reorder { get; init; }

    /// <summary>표 위의 칩으로 골라 보기 — 첫째가 처음 값이다. WPF 는 보지 않는다.</summary>
    public IReadOnlyList<RowFilter> RowFilters { get; init; } = [];

    /// <summary>평소에는 감추는 행(설치되지 않은 서비스 등)과, 그것도 보이는 확인란의 이름. WPF 는 보지 않는다.</summary>
    public (string LabelKey, Func<IReadOnlyDictionary<string, string>, bool> Hides)? Hidden { get; init; }
}

/// <summary>목록을 골라 보는 칩 하나 — 남길 행을 정한다.</summary>
public sealed record RowFilter(string LabelKey, Func<IReadOnlyDictionary<string, string>, bool> Keep);

/// <summary>표 위에 두는 안내 한 줄 — 주의할 상태(IsError 면 빨강)와 그 자리에서 할 작업(고른 행 없이 부른다).</summary>
public sealed record TableBanner(string Text, bool IsError = false, params IReadOnlyList<TableAction> Actions)
{
    /// <summary>주의할 것이 아니라 알아 둘 것 — 경고 색과 표시가 없다. WPF 는 보지 않는다.</summary>
    public bool IsInfo { get; init; }
}

/// <summary>글 보기·편집 — 앱의 TextEditTab 생성자와 같다(save 가 없으면 읽기 전용).</summary>
public class TextSpec(
    Func<Task<(string Text, string Digest)>> load,
    Func<string, string, Task>? save,
    string hintKey) : ViewSpec
{
    public Func<Task<(string Text, string Digest)>> Load { get; } = load;

    public Func<string, string, Task>? Save { get; } = save;

    public string HintKey { get; } = hintKey;

    /// <summary>고치는 글의 이름 — 저장하거나 버릴지 물을 때 보인다.</summary>
    public string? TitleKey { get; init; }

    /// <summary>고치는 데 모자란 권한(없으면 null) — [저장]을 끄고 이름을 보인다. WPF 는 보지 않는다.</summary>
    public string? Lacking { get; init; }

    /// <summary>
    ///     로그면 저장할 파일 이름 — Avalonia 는 찾기·저장이 있고 최신 줄(맨 아래)부터 보이는 로그 화면으로 만든다.
    ///     WPF 는 보지 않는다.
    /// </summary>
    public string? LogName { get; init; }

    /// <summary>위에서부터 읽는 긴 글(변경 기록 등) — 로그 화면을 맨 위부터 보인다. WPF 는 보지 않는다.</summary>
    public bool FromTop { get; init; }
}

/// <summary>Ceph 상태(ceph status JSON) — Avalonia 는 상태·경고·용량으로 풀어 보이고, WPF 는 글 그대로 보인다.</summary>
public sealed class CephStatusSpec(Func<Task<string>> loadJson, string hintKey)
    : TextSpec(async () => (await loadJson(), string.Empty), null, hintKey)
{
    public Func<Task<string>> LoadJson { get; } = loadJson;

    /// <summary>모든 데몬의 버전(cluster/ceph/metadata). WPF 는 보지 않는다.</summary>
    public Func<Task<string>>? LoadVersions { get; init; }

    /// <summary>경고 하나에 할 수 있는 작업(음소거 등) — 행은 code·message·muted. WPF 는 보지 않는다.</summary>
    public IReadOnlyList<TableAction> CheckActions { get; init; } = [];
}

/// <summary>이름과 값의 묶음 — Avalonia 는 카드로, WPF 는 글로 보인다.</summary>
public sealed class CardsSpec(Func<Task<IReadOnlyList<InfoCard>>> loadCards)
    : TextSpec(async () => (InfoCard.Text(await loadCards()), string.Empty), null, string.Empty)
{
    public Func<Task<IReadOnlyList<InfoCard>>> LoadCards { get; } = loadCards;

    /// <summary>서버가 준 원본을 보는 단추 — 없으면 두지 않는다.</summary>
    public Func<Task<string>>? Raw { get; init; }
}

/// <summary>카드 하나 — 제목과 (이름의 리소스 키, 값)들. 값이 빈 줄은 보이지 않는다.</summary>
public sealed record InfoCard(string TitleKey, IReadOnlyList<(string LabelKey, string Value)> Lines)
{
    /// <summary>누르면 브라우저로 여는 줄(이름의 키) — 약관·웹사이트처럼 사람이 읽는 주소만. WPF 는 보지 않는다.</summary>
    public IReadOnlyList<string> Links { get; init; } = [];

    internal static string Text(IReadOnlyList<InfoCard> cards)
    {
        return string.Join("\n\n", cards.Select(card => string.Join('\n', card.Lines.Where(line => line.Value.Length > 0)
            .Select(line => $"{UiText.T(line.LabelKey)}: {line.Value}").Prepend(UiText.T(card.TitleKey)))));
    }
}

/// <summary>탐색 창 왼쪽 목록의 한 항목(앱의 NavTab) — 이름·아이콘, 처음 고를 때 만드는 내용, 쓰는 API 기능.</summary>
public sealed record NavTabSpec(string Id, string LabelKey, string IconKey, Func<ViewSpec> Create,
    ApiFeature? Requires = null);

/// <summary>하위 탭 하나 — 이름·내용, 그리고 쓰는 API 기능(서버가 못 쓰면 탭을 뺀다).</summary>
public sealed record SubTabSpec(string LabelKey, Func<ViewSpec> Create, ApiFeature? Requires = null);

/// <summary>하위 탭 묶음 — 앱의 SubTabsView 생성자와 같다.</summary>
public class SubTabsSpec : ViewSpec
{
    public SubTabsSpec(IReadOnlyList<SubTabSpec> tabs)
    {
        Tabs = tabs;
    }

    public SubTabsSpec(IReadOnlyList<(string LabelKey, Func<ViewSpec> Create)> tabs)
    {
        Tabs = tabs.Select(t => new SubTabSpec(t.LabelKey, t.Create)).ToList();
    }

    public IReadOnlyList<SubTabSpec> Tabs { get; }
}

/// <summary>함께 보는 화면들 — PC 는 위아래로 나란히, 휴대폰(과 WPF)은 하위 탭으로.</summary>
public sealed class StackedSpec(IReadOnlyList<(string LabelKey, Func<ViewSpec> Create)> parts) : SubTabsSpec(parts);

/// <summary>
///     옵션 목록(이름 · 값, 한 줄을 눌러 고친다) — 앱의 OptionsTab 생성자(지금 값만 읽는 쪽)와 같다.
///     target 이 주어지면 서버가 모르는 옵션은 목록에 두지 않는다.
/// </summary>
public sealed class OptionsSpec(
    IReadOnlyList<GuestOption> options,
    Func<Task<IReadOnlyDictionary<string, string>>> load,
    Func<IReadOnlyDictionary<string, string>, Task> save,
    ApiFeature? target = null) : ViewSpec
{
    public IReadOnlyList<GuestOption> Options { get; } = options;

    public Func<Task<IReadOnlyDictionary<string, string>>> Load { get; } = load;

    public Func<IReadOnlyDictionary<string, string>, Task> Save { get; } = save;

    public ApiFeature? Target { get; } = target;

    /// <summary>고치는 데 모자란 권한(없으면 null) — [편집]을 끄고 이름을 보인다. WPF 는 보지 않는다.</summary>
    public string? Lacking { get; init; }
}

/// <summary>
///     처음 보일 때 내용을 읽어 채우는 화면(예: 서버 버전에 따라 탭이 다른 HA) — 이미 채웠으면 다시 읽지 않는다.
/// </summary>
public sealed class DeferredSpec(Func<Task<ViewSpec>> create) : ViewSpec
{
    public Func<Task<ViewSpec>> Create { get; } = create;
}

/// <summary>앱이 직접 만든 컨트롤(WPF UIElement · Avalonia Control)을 그대로 넣는다 — 공용 설계도로 그릴 수 없는 화면.</summary>
public sealed class NativeView(Func<object> create) : ViewSpec
{
    public Func<object> Create { get; } = create;
}
