using System.Globalization;
using ProxmoxClient.Core.Api.Versioning;
using ProxmoxClient.Core.Models;

namespace ProxmoxClient.Presentation.Shared;

public enum FormFieldKind
{
    Text,
    Password,
    Bool,
    Choice,

    /// <summary>여러 줄 입력(PEM 인증서 등). 파일에서 불러오기 버튼이 함께 붙는다.</summary>
    Multiline,

    /// <summary>여러 개 고르기(체크 목록). 값은 쉼표로 이어 붙인다.</summary>
    MultiChoice,

    /// <summary>구역 제목(입력 없음) — 웹 UI 편집 창의 탭·구분선처럼 칸 묶음을 나눈다. 결과에 들어가지 않는다.</summary>
    Section,

    /// <summary>주의할 일(입력 없음) — <see cref="FormField.LabelKey" /> 와 <see cref="FormField.Hint" /> 를 눈에 띄게 보인다. 결과에 들어가지 않는다.</summary>
    Notice,

    /// <summary>[확인] 자리에 놓을 단추(마지막이 기본 단추) — 누른 것의 값만 "1" 이다. WPF 는 확인란이다.</summary>
    Submit,

    /// <summary>태그마다 이름과 색 — 값은 데이터센터의 color-map 형식이다. WPF 는 글자 칸이다.</summary>
    TagColors
}

/// <summary>입력 대화상자의 한 칸 — 서버 필드 이름과 입력 방식.</summary>
public sealed class FormField
{
    public required string Key { get; init; }

    public required string LabelKey { get; init; }

    public FormFieldKind Kind { get; init; } = FormFieldKind.Text;

    /// <summary>값을 받는 칸인가 — 구역 제목과 주의할 일은 글뿐이다.</summary>
    public bool IsInput => Kind is not (FormFieldKind.Section or FormFieldKind.Notice);

    /// <summary>
    ///     선택 목록(값, 표시 이름). 표시 이름이 리소스 키가 아니면 그대로 보인다.
    ///     Text 칸에 주면 적거나 고르는 칸이 되고, 표시 이름은 값 옆의 설명이다(WPF 는 적기만 한다).
    /// </summary>
    public IReadOnlyList<(string Value, string Label)>? Choices { get; init; }

    /// <summary>
    ///     다른 칸에 따라 달라지는 선택지(고른 저장소가 받는 형식 등) — 그 칸이 바뀔 때마다 다시 채운다.
    /// </summary>
    public ChoiceSource? ChoicesFrom { get; init; }

    /// <summary>Choice 칸의 선택지가 많아 이름 일부를 적어 찾는다(ISO·템플릿). WPF 는 늘 고르기만 한다.</summary>
    public bool CanFind { get; init; }

    public bool Required { get; init; }

    /// <summary>처음 채워 둘 값. Bool 은 "1"/"0".</summary>
    public string Initial { get; init; } = string.Empty;

    /// <summary>고칠 수 없는 값(<see cref="Initial" />) — [복사]와, 웹 주소면 [열기]를 둔다. WPF 는 글 칸이다.</summary>
    public bool IsReadOnly { get; init; }

    /// <summary>비웠을 때 쓰이는 값 — Text 칸 안에 흐리게 보인다. WPF 는 보지 않는다.</summary>
    public string Placeholder { get; init; } = string.Empty;

    /// <summary>웹 UI 의 "고급" 항목 — 창 아래 "고급" 체크박스를 켜야 보인다.</summary>
    public bool Advanced { get; init; }

    /// <summary>
    ///     접을 수 있는 구역 제목 — 다음 구역 제목까지의 칸을 함께 접고, 채워 둔 값이 없으면 접힌 채 연다. 접혀 있어도 값은 넘긴다.
    ///     WPF 는 늘 펼친다.
    /// </summary>
    public bool CanFold { get; init; }

    /// <summary>칸 아래 작은 안내(이미 번역된 문구). 예: "비우면 기본값(1000)".</summary>
    public string? Hint { get; init; }

    /// <summary>적은 값들에 따라 바뀌는 안내 — <see cref="Hint" /> 대신 보인다. WPF 는 보지 않는다.</summary>
    public Func<IReadOnlyDictionary<string, string>, string?>? LiveHint { get; init; }

    /// <summary>적다가 멈추면 그 값의 뜻을 서버에 물어 칸 아래에 보인다. null 이면 <see cref="Hint" /> 를 둔다. WPF 는 묻지 않는다.</summary>
    public Func<string, Task<FieldPreview?>>? Preview { get; init; }

    /// <summary>지금 값이 잘못됐다고 서버가 알린 까닭 — 고치기 전까지 칸 아래에 붉게 보인다. WPF 는 보이지 않는다.</summary>
    public string? Problem { get; set; }

    /// <summary>Multiline 칸에 "파일에서 불러오기" 버튼을 붙일지(인증서·키 입력용). 메모 같은 칸은 끈다.</summary>
    public bool CanLoadFile { get; init; } = true;

    /// <summary>불러온 글을 적어 둔 글 뒤에 잇는다(여러 개를 적는 SSH 키). 아니면 바꾼다. WPF 는 늘 바꾼다.</summary>
    public bool AppendsFile { get; init; }

    /// <summary>Multiline 칸에 보일 줄 수. WPF 는 늘 같은 높이다.</summary>
    public int Rows { get; init; } = 5;

    /// <summary>이 칸이 쓰는 API 기능 — 서버가 못 쓰면 입력 창이 칸을 두지 않는다.</summary>
    public ApiFeature? Requires { get; init; }

    /// <summary>
    ///     서버에서 찾아볼 값(웹 UI 의 scan 목록) — 있으면 Text 칸이 목록을 펼칠 수 있는 입력 칸이 되고, 펼칠 때마다
    ///     지금까지 입력한 값으로 불러온다(예: 서버 주소를 적은 뒤 NFS 경로 목록). 결과는 (값, 설명).
    /// </summary>
    public Func<IReadOnlyDictionary<string, string>, Task<IReadOnlyList<(string Value, string Description)>>>?
        Suggest { get; init; }

    /// <summary>적은 값으로 하는 일의 단추 — 답으로 다른 칸을 채우고 설명을 칸 아래에 보인다. WPF 에는 없다.</summary>
    public FormLookup? Lookup { get; init; }

    /// <summary>이 칸을 바꾸면 함께 바꿀 다른 칸의 값 — 지금 값들로 정한다. WPF 는 바꾸지 않는다.</summary>
    public Func<IReadOnlyDictionary<string, string>, IReadOnlyDictionary<string, string>>? FillOthers { get; init; }

    /// <summary>고른 것을 다른 칸에 적어 주기만 하는 칸 — WPF 는 적어 주지 못하므로 두지 않는다.</summary>
    public bool OnlyFills { get; init; }

    /// <summary>입력 앞뒤 공백을 자를지(기본). SSH 키처럼 원문 그대로 보내야 하는 칸은 끈다.</summary>
    public bool Trim { get; init; } = true;

    /// <summary>
    ///     숫자만 받는 Text 칸 — 휴대폰은 숫자 자판이 뜨고, 범위를 벗어나면 칸 아래에 알리고 보내지 않는다.
    ///     비워도 되는 칸이면 빈 값은 그대로 받는다.
    /// </summary>
    public NumberRange? Number { get; init; }

    /// <summary>적은 값의 형식 검사 — 문제(이미 번역된 글)를 돌려주면 칸 아래에 보이고 보내지 않는다. 빈 값은 보지 않는다.</summary>
    public Func<string, string?>? Check { get; init; }

    /// <summary>
    ///     지금 값들로 볼 때 필요한 칸인가 — 아니면 숨기고 빈 값(Bool 은 "0")으로 넘긴다. 필수·범위도 보지 않는다.
    /// </summary>
    public Func<IReadOnlyDictionary<string, string>, bool>? VisibleWhen { get; init; }

    /// <summary>Notice 의 글을 지금 값들로 정한다 — null 이면 숨긴다. 보내기 전 확인에도 넣는다(WPF 는 창에만).</summary>
    public Func<IReadOnlyDictionary<string, string>, string?>? NoticeText { get; init; }

    /// <summary>지금 보낼 수 없는 까닭을 알리는 Notice — 보이는 동안 보내지 않는다.</summary>
    public bool IsBlocking { get; init; }

    /// <summary>
    ///     고를 게스트들 — MultiChoice 칸을 검색·상태 거르기가 있는 목록으로 그린다. 값은 번호이고 <see cref="Choices" /> 도 채운다(WPF 가 쓴다).
    /// </summary>
    public IReadOnlyList<PveResource>? Guests { get; init; }

    /// <summary>노드를 고르는 칸의 이름 — 그 노드의 게스트(<see cref="Guests" />)만 보인다. 이미 고른 것은 다른 노드에 있어도 남는다.</summary>
    public string? NodeKey { get; init; }

    /// <summary>MultiChoice 의 순서가 뜻이 있다 — 줄마다 위·아래 단추를 두고 값을 그 순서로 잇는다. WPF 는 선택지 순서로 잇는다.</summary>
    public bool IsOrdered { get; init; }

    /// <summary>Choice 의 항목마다 붙이는 설명(값 → 글) — 펼치면 이름 아래에, 고르면 칸 아래에 보인다. WPF 는 보지 않는다.</summary>
    public Func<string, string>? ChoiceNote { get; init; }

    /// <summary>
    ///     <see cref="Choices" /> 에서 고르고 우선순위도 적는 Text 칸 — 값은 <see cref="PriorityList" /> 형식이다. WPF 는 그 글을 적는다.
    /// </summary>
    public bool HasPriorities { get; init; }

    /// <summary>지금 값들로 볼 때 우선순위가 쓰이는가 — 아니면 숨기고 이름만 넘긴다.</summary>
    public Func<IReadOnlyDictionary<string, string>, bool>? PrioritiesWhen { get; init; }

    /// <summary>대상 이름을 그대로 적어 확인하는 칸이나 읽고 확인하는 경고(Notice) — 이 칸이 있는 창은 보낼 때 다시 묻지 않는다.</summary>
    public bool IsConfirmation { get; init; }

    /// <summary>이 칸이 있을 때 [확인] 대신 보일 단추의 이름 — 확인 칸(<see cref="IsConfirmation" />)이면 붉은 단추다. WPF 는 [확인] 그대로다.</summary>
    public string? SubmitKey { get => field ?? (IsConfirmation ? "Action_Delete" : null); init; }
}

/// <summary>
///     선택지를 정하는 다른 칸(<paramref name="Key" />)과, 그 칸의 값으로 선택지를 읽는 함수. 첫 항목이 처음 값이다 —
///     엉뚱한 것이 골라지면 안 되는 칸은 <paramref name="PickFirst" /> 를 끈다.
/// </summary>
public sealed record ChoiceSource(
    string Key, Func<string, Task<IReadOnlyList<(string Value, string Label)>>> Load, bool PickFirst = true);

/// <summary>칸 아래의 미리 보기 — 문제면 붉은 글이지만 보내는 것은 막지 않는다.</summary>
public sealed record FieldPreview(string Text, bool IsError = false);

/// <summary>칸 옆의 단추 — 이름과, 지금 값들로 하는 일.</summary>
public sealed record FormLookup(string LabelKey, Func<IReadOnlyDictionary<string, string>, Task<LookupAnswer>> Ask);

/// <summary>단추가 준 답 — 칸 아래에 보일 글(없으면 원래 안내)과 다른 칸에 채울 값.</summary>
public sealed record LookupAnswer(string? Note, IReadOnlyDictionary<string, string> Fill, bool IsWarning = false);

/// <summary>숫자 칸의 범위 — 간격은 PC 에서 위·아래 키로 바꾸는 양.</summary>
public sealed record NumberRange(double Min, double Max = double.PositiveInfinity, double Step = 1, bool Decimals = false)
{
    public static readonly NumberRange Port = new(1, 65535);
    public static readonly NumberRange VmId = new(100, 999_999_999);
    public static readonly NumberRange Vlan = new(1, 4094);

    /// <summary>칸 아래에 보일 문제. 맞으면(빈 값 포함) null.</summary>
    public string? Problem(string text)
    {
        if (text.Length == 0) return null;

        var ok = double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var value)
                 && value >= Min && value <= Max && (Decimals || value == Math.Floor(value));
        if (ok) return null;

        return double.IsPositiveInfinity(Max)
            ? UiText.T("FormDialog_NumberMin", Text(Min))
            : UiText.T("FormDialog_NumberRange", Text(Min), Text(Max));
    }

    private static string Text(double value)
    {
        return value.ToString(CultureInfo.InvariantCulture);
    }
}
