using System.Globalization;
using System.Text.RegularExpressions;
using ProxmoxClient.Core.Api.Versioning;
using ProxmoxClient.Core.Formatting;

namespace ProxmoxClient.Presentation.Shared;

/// <summary>표의 한 열 — 서버 필드 이름, 머리글 리소스 키, 표시 형식.</summary>
public sealed record TableColumn
{
    public required string Key { get; init; }

    public required string HeaderKey { get; init; }

    /// <summary>0 이하이면 남은 폭을 채운다.</summary>
    public double Width { get; init; } = 120;

    /// <summary>내용에 맞춰 넓히는 끝 — 더 길면 말줄임하고 툴팁으로 보인다. 아래 다섯과 함께 WPF 는 보지 않는다.</summary>
    public double MaxWidth { get; init; } = 400;

    /// <summary>값이 든 행이 하나도 없으면 PC 표에서 열을 숨긴다(휴대폰 상세 시트에서는 그 항목에 값이 없으면).</summary>
    public bool HideWhenEmpty { get; init; }

    /// <summary>값의 뜻을 글자 색으로도 보인다(허용은 초록, 차단은 빨강).</summary>
    public bool Colored { get; init; }

    /// <summary>값이 있으면 문제가 있는 행 — 빨갛게 적고, 휴대폰 카드의 상태는 이 열의 이름(오류·잠김)이 된다.</summary>
    public bool IsProblem { get; init; }

    /// <summary>값이 비었을 때 흐리게 적을 글 — 빈칸이 무슨 뜻인지(방화벽 규칙의 포트가 비면 모두).</summary>
    public Func<IReadOnlyDictionary<string, string>, string>? Blank { get; init; }

    /// <summary>PC 표의 체크 칸을 누르면 할 작업 — 이 가운데 그 행에 할 수 있는 것(켜기·끄기).</summary>
    public IReadOnlyList<TableAction>? Press { get; init; }

    /// <summary>원래 문자열을 화면용으로 바꾼다. 없으면 그대로 보인다.</summary>
    public Func<string, string>? Format { get; init; }

    /// <summary>휴대폰 카드 목록에서 이 열이 맡는 자리 — 정하지 않으면 자동(상세 시트에는 늘 모든 열이 나온다).</summary>
    public MobileColumn Mobile { get; init; } = MobileColumn.Auto;

    /// <summary>행마다 값 앞에 둘 아이콘(리소스 키). WPF 는 보지 않는다.</summary>
    public Func<IReadOnlyDictionary<string, string>, string>? Icon { get; init; }

    /// <summary>값 아래에 노란 글로 덧붙일 필드(재시작 후 적용될 값 등) — 비어 있으면 줄이 없다. WPF 는 보지 않는다.</summary>
    public string? NoteKey { get; init; }

    /// <summary>휴대폰 카드에서 <see cref="NoteKey" /> 대신 적을 줄인 글의 필드 — 그 값이 없는 행은 NoteKey 의 글이 나온다.</summary>
    public string? MobileNoteKey { get; init; }

    /// <summary>곧 사라질 값이라 취소선을 그을 행인지. WPF 는 보지 않는다.</summary>
    public Func<IReadOnlyDictionary<string, string>, bool>? IsStruck { get; init; }

    /// <summary>
    ///     휴대폰 카드에서 이 자리의 글을 행 전체로 만든다(빈 글이면 뺀다) — 머리글이 없어 값만으로는 뜻을 모를 때. 표와 상세 시트의
    ///     칸은 그대로다. 상태 자리는 상태 낱말(expired 등)이나 글을 돌려주고, 비우면 원래 상태가 나온다.
    /// </summary>
    public Func<IReadOnlyDictionary<string, string>, string>? MobileText { get; init; }

    /// <summary>줄여 적은 칸의 전체 글(더 알릴 것이 없으면 null) — 툴팁·상세 시트·복사에 쓴다. WPF 는 보지 않는다.</summary>
    public Func<IReadOnlyDictionary<string, string>, string?>? Full { get; init; }
}

/// <summary>
///     휴대폰 카드 목록에서 열이 맡는 자리. 목록은 한눈에 볼 것만(제목·상태·요약 한 줄),
///     카드를 누르면 뜨는 상세 시트에는 모든 열이 나온다.
/// </summary>
public enum MobileColumn
{
    /// <summary>자동: 첫 열(상태 열 제외)이 제목, status/state 열은 상태 칩, 다음 두 열이 요약.</summary>
    Auto,
    Title,
    Status,

    /// <summary>카드에만 다는 상태 칩 — 글은 MobileText(비우면 칩이 없다). PC 표에서는 보통 열이다.</summary>
    Chip,
    Summary,

    /// <summary>목록에는 안 보이고 상세 시트에만.</summary>
    Detail
}

/// <summary>표 위에 놓이는 작업 버튼.</summary>
public sealed record TableAction
{
    public required string LabelKey { get; init; }

    /// <summary>고른 행에 따라 달라지는 이름(null 이면 <see cref="LabelKey" />) — 미사용 디스크의 [편집]은 [붙이기]. WPF 는 보지 않는다.</summary>
    public Func<IReadOnlyDictionary<string, string>, string?>? LabelFor { get; init; }

    public required string IconKey { get; init; }

    /// <summary>
    ///     선택한 행(없으면 null)과 대화상자의 주인(WPF Window · Avalonia Control — <see cref="AppUi" /> 에 넘기기만 한다)을
    ///     받아 실행한다. 결과 문구를 돌려주며, 사용자가 취소했으면 null 이다.
    /// </summary>
    public required Func<IReadOnlyDictionary<string, string>?, object?, Task<string?>> Run { get; init; }

    public bool NeedsSelection { get; init; }

    /// <summary>고른 행에 할 수 있는 작업인지(없으면 늘) — 안 되면 단추를 끈다.</summary>
    public Func<IReadOnlyDictionary<string, string>, bool>? AppliesTo { get; init; }

    /// <summary>고르지 않고 하는 작업을 지금 할 수 있는지(없으면 늘) — 빈 자리가 없는 추가 등.</summary>
    public Func<bool>? Enabled { get; init; }

    /// <summary><see cref="AppliesTo" />·<see cref="Enabled" /> 가 아니라고 한 까닭(리소스 키) — 꺼진 단추의 툴팁으로 보인다.</summary>
    public string? BlockedKey { get; init; }

    /// <summary>이 작업에 필요한데 없는 권한의 이름(모두 있으면 null) — 단추를 끄고 이름을 보인다. 고른 행이 없으면 null 을 받는다.</summary>
    public Func<IReadOnlyDictionary<string, string>?, string?>? Lacks { get; init; }

    /// <summary>되돌리기 어려운 작업 — 빨간 글자로 다른 단추와 떼어 둔다. 삭제·제거는 정하지 않아도 그렇다.</summary>
    public bool IsDanger
    {
        get => field || IconKey == "IconTrash" || LabelKey.Contains("Delete", StringComparison.Ordinal) ||
               LabelKey.Contains("Remove", StringComparison.Ordinal);
        init;
    }

    /// <summary>행을 두 번 누르면 할 작업. 정한 것이 없으면 [편집]이다. WPF 는 보지 않는다.</summary>
    public bool IsDefault { get; init; }

    /// <summary>실행 전에 물어볼 문구를 선택한 행으로 만든다. 없으면 바로 실행한다.</summary>
    public Func<IReadOnlyDictionary<string, string>?, string>? Confirm { get; init; }

    /// <summary>이 버튼이 쓰는 API 기능 — 서버가 못 쓰면 버튼을 두지 않는다(표·옵션 화면이 알아서 뺀다).</summary>
    public ApiFeature? Requires { get; init; }

    /// <summary>
    ///     작업 버튼 줄(각 앱의 ActionBar·TableTab)에서 같은 키끼리 드롭다운 버튼 하나(라벨 = 이 키)에 모은다.
    ///     자주 쓰지 않는 작업으로 버튼 줄이 길어지지 않게 한다. null 이면 제 버튼을 갖는다.
    /// </summary>
    public string? MenuKey { get; init; }

    /// <summary>모은 버튼의 아이콘(없으면 ⋯) — WPF 앱은 보지 않는다.</summary>
    public string? MenuIconKey { get; init; }

    /// <summary>글자 없이 아이콘만 두고 이름은 툴팁으로(위로·아래로처럼 아이콘만으로 뜻이 분명한 버튼).</summary>
    public bool IconOnly { get; init; }
}

/// <summary>표에 보여 줄 한 행 — 없는 필드는 빈칸, 형식은 미리 적용해 둔다.</summary>
public sealed class TableRow
{
    private readonly Dictionary<string, string> _display;

    public TableRow(IReadOnlyDictionary<string, string> source, IReadOnlyList<TableColumn> columns)
    {
        Source = source;
        _display = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var column in columns)
        {
            var raw = source.TryGetValue(column.Key, out var value) ? value : string.Empty;
            _display[column.Key] = column.Format is { } format ? format(raw) : raw;
        }
    }

    public IReadOnlyDictionary<string, string> Source { get; }

    public string this[string key] => _display.TryGetValue(key, out var value) ? value : string.Empty;

    /// <summary>화면 낭독기가 목록에서 읽는 글자.</summary>
    public override string ToString() => string.Join(", ", _display.Values.Where(value => value.Length > 0));
}

/// <summary>자주 쓰는 열 형식.</summary>
public static partial class TableFormats
{
    /// <summary>바이트 수 → 표시 글 — 앱마다 형식이 다르다(WPF: 설정 단위의 <see cref="ByteFormatter" />, Avalonia: 자기 형식).</summary>
    public static Func<double, string> BytesText { get; set; } = ByteFormatter.Format;

    public static string Bytes(string raw)
    {
        return double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out var bytes)
            ? BytesText(bytes)
            : raw;
    }

    /// <summary>유닉스 시각(초) → 현지 날짜·시간. 0 은 '없음'(만료 없음·아직 안 함)이라 빈칸.</summary>
    public static string EpochDate(string raw)
    {
        return Epoch(raw, TimeFormatter.Full);
    }

    /// <summary>초가 뜻이 없는 시각(만료일 등).</summary>
    public static string EpochMinutes(string raw)
    {
        return Epoch(raw, TimeFormatter.Minutes);
    }

    /// <summary>다음 실행 시각 — 이미 지났으면 차례를 기다리는 중이다.</summary>
    public static string NextRun(string raw)
    {
        return Epoch(raw, time => time < DateTime.UtcNow ? UiText.T("Tables_RunsSoon") : TimeFormatter.Minutes(time));
    }

    /// <summary>시각 → 표에 넣을 서버 값(유닉스 초). 없으면 빈칸.</summary>
    public static string Epoch(DateTime? time)
    {
        return time is { } at && at != default
            ? new DateTimeOffset(DateTime.SpecifyKind(at, DateTimeKind.Utc)).ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture)
            : string.Empty;
    }

    private static string Epoch(string raw, Func<DateTime, string> show)
    {
        return raw == "0" ? string.Empty
            : long.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var seconds)
                ? show(DateTimeOffset.FromUnixTimeSeconds(seconds).UtcDateTime)
                : raw;
    }

    /// <summary>볼륨 ID(저장소:종류/파일) → 파일 이름 — 저장소와 종류는 화면이 이미 보여 준다. 복사·툴팁은 전체 ID 다.</summary>
    public static string VolumeName(string volid)
    {
        return VolumeId().Match(volid) is { Success: true } match ? match.Groups[1].Value : volid;
    }

    /// <summary>local:backup/vzdump-….zst, nas:iso/x.iso — URL·IPv6 는 해당하지 않는다.</summary>
    [GeneratedRegex(@"^[A-Za-z][\w.-]*:[a-z]+/(?:.*/)?([^/]+)$")]
    private static partial Regex VolumeId();

    /// <summary>0~1 비율 → "12.3 %" (값이 없으면 빈칸). PC 표는 막대도 그린다.</summary>
    public static string Percent(string raw)
    {
        return double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out var ratio)
            ? (ratio * 100).ToString("0.0", CultureInfo.CurrentCulture) + " %"
            : string.Empty;
    }

    /// <summary>가동 시간(초) → "3일 04:05:06" / "04:05:06" (0 이하면 빈칸).</summary>
    public static string Uptime(string raw)
    {
        return long.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var seconds) && seconds > 0
            ? FormatUptime(seconds)
            : string.Empty;
    }

    public static string FormatUptime(long seconds)
    {
        var t = TimeSpan.FromSeconds(seconds);
        return t.Days > 0
            ? UiText.T("Uptime_WithDays", t.Days, t.Hours, t.Minutes, t.Seconds)
            : $"{t.Hours:D2}:{t.Minutes:D2}:{t.Seconds:D2}";
    }

    /// <summary>
    ///     켜짐 표시 값 — 표는 이 값이 든 칸에 체크 아이콘을 그린다(<see cref="IsCheck" />). 글자는 복사·필터용.
    /// </summary>
    public const string CheckValue = "1";

    /// <summary>1/0 → 체크/빈칸.</summary>
    public static string Flag(string raw)
    {
        return raw is "1" or "true" ? CheckValue : string.Empty;
    }

    /// <summary>1/0 을 반대로 — "disable" 같은 필드를 '사용' 열로 보일 때.</summary>
    public static string InverseFlag(string raw)
    {
        return raw is "1" or "true" ? string.Empty : CheckValue;
    }

    /// <summary>값이 없으면 켜짐(서버 기본값이 켜짐인 enable 같은 필드) — 0/false 만 빈칸.</summary>
    public static string EnabledFlag(string raw)
    {
        return raw is "0" or "false" ? string.Empty : CheckValue;
    }

    /// <summary>체크 아이콘으로 그릴 열인지 — 위 세 형식 중 하나.</summary>
    public static bool IsCheck(Func<string, string>? format)
    {
        return format is not null && format.Method.DeclaringType == typeof(TableFormats)
                                  && format.Method.Name is nameof(Flag) or nameof(InverseFlag) or nameof(EnabledFlag);
    }
}
