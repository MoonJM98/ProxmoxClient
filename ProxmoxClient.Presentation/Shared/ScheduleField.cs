using System.Globalization;
using System.Text.RegularExpressions;
using ProxmoxClient.Core.Api;
using ProxmoxClient.Core.Api.Domains;
using static ProxmoxClient.Presentation.Shared.FormHelpers;

namespace ProxmoxClient.Presentation.Shared;

/// <summary>일정 칸 — 자주 쓰는 일정에서 고르거나 직접 적고, 다음에 언제 도는지 칸 아래에 보인다.</summary>
internal static partial class ScheduleField
{
    /// <summary>복제 작업의 일정을 정하지 않으면 서버가 쓰는 값.</summary>
    public const string ReplicationDefault = "*/15";

    private const int Runs = 3;

    private static readonly IReadOnlyList<(string, string)> Common =
    [
        (ReplicationDefault, "Dc2_Every15"), ("*/30", "Dc2_Every30"), ("*/2:00", "Dc2_Every2Hours"), ("21:00", "Dc2_Daily"),
        ("2,22:30", "Dc2_TwiceDaily"), ("mon..fri 00:00", "Dc2_Weekdays"), ("mon..fri */1:00", "Dc2_WeekdaysHourly"),
        ("mon..fri 7..18:00/15", "Dc2_WorkHours"), ("sun 01:00", "Dc2_Sunday"), ("monthly", "Dc2_Monthly"),
        ("sat *-1..7 15:00", "Dc2_FirstSaturday"), ("yearly", "Dc2_Yearly")
    ];

    public static FormField Create(ProxmoxApiClient api, string initial, bool required = true)
    {
        return new FormField
        {
            Key = "schedule", LabelKey = "Table_Schedule", Initial = initial, Required = required, Choices = Common,
            Hint = UiText.T("DcBackup_ScheduleHint"),
            Preview = api.Jobs.IsSupported(nameof(JobsApi.AnalyzeScheduleAsync)) ? text => NextRunsAsync(api, text) : null
        };
    }

    public static string OfReplication(IReadOnlyDictionary<string, string> job)
    {
        return Value(job, "schedule") is { Length: > 0 } schedule ? schedule : ReplicationDefault;
    }

    // ------------------------------------------------------------ 읽기 쉬운 이름

    private static readonly string[] Days = ["sun", "mon", "tue", "wed", "thu", "fri", "sat"]; // DayOfWeek 의 차례

    [GeneratedRegex(@"^\*/(?<step>\d{1,2})(?<hours>:00)?$")]
    private static partial Regex Every();

    [GeneratedRegex(@"^((?<days>[a-z.,]+) )?(?<hours>\d{1,2}(,\d{1,2})*):(?<minute>\d\d)$")]
    private static partial Regex At();

    /// <summary>고르는 칸과 같은 말로 — "sat 02:00" 은 "토요일 02:00", "*/10" 은 "10분마다". 모르는 꼴이면 그대로 둔다.</summary>
    internal static string NameOf(string schedule)
    {
        if (Common.FirstOrDefault(common => common.Item1 == schedule) is { Item2: { } key }) return UiText.T(key);

        if (Every().Match(schedule) is { Success: true } every)
        {
            var step = int.Parse(every.Groups["step"].Value, CultureInfo.InvariantCulture);
            var (cycle, name) = every.Groups["hours"].Success ? (24, "Dc2_EveryHours") : (60, "Dc2_EveryMinutes");
            return step > 1 && cycle % step == 0 ? UiText.T(name, step) : schedule; // 나누어떨어지지 않으면 간격이 고르지 않다
        }

        if (At().Match(schedule) is not { Success: true } at || DaysOf(at.Groups["days"].Value) is not { } days) return schedule;

        var times = at.Groups["hours"].Value.Split(',').Select(hour => $"{hour.PadLeft(2, '0')}:{at.Groups["minute"].Value}");
        return UiText.T("Dc2_ScheduleAt", days, string.Join(", ", times));
    }

    /// <summary>"sat" → "토요일", "mon..fri" → "월~금". 모르는 말이 섞였으면 null.</summary>
    private static string? DaysOf(string days)
    {
        if (days.Length == 0) return UiText.T("Dc2_EveryDay");

        var names = CultureInfo.CurrentUICulture.DateTimeFormat;
        var parts = days.Split(',').Select(part => part.Split("..").Select(day => Array.IndexOf(Days, day)).ToList()).ToList();
        if (parts.Exists(part => part.Count > 2 || part.Contains(-1))) return null;
        if (parts is [[var only]]) return names.GetDayName((DayOfWeek)only);

        return string.Join(", ", parts.Select(part => part.Select(day => names.GetAbbreviatedDayName((DayOfWeek)day)).ToList())
            .Select(part => part.Count == 1 ? part[0] : UiText.T("Dc2_DayRange", part[0], part[1])));
    }

    // ------------------------------------------------------------ 다음 실행

    private static async Task<FieldPreview?> NextRunsAsync(ProxmoxApiClient api, string schedule)
    {
        try
        {
            var runs = await api.Jobs.AnalyzeScheduleAsync(schedule, Runs);
            return runs.Count == 0
                ? new FieldPreview(UiText.T("Dc2_NeverRuns"), IsError: true)
                : new FieldPreview(UiText.T("Dc2_NextRuns", string.Join(" · ", runs.Select(r => When(r["timestamp"])))));
        }
        catch (ProxmoxApiException ex) when (ex.StatusCode == 400)
        {
            return new FieldPreview(UiText.T("Dc2_BadSchedule"), IsError: true);
        }
        catch (Exception ex)
        {
            PresentationLog.Warn($"[일정] 다음 실행을 읽지 못함: {ex.Message}"); // 보내는 데에는 상관없다
            return null;
        }
    }

    /// <summary>12-24 (목) 21:00 — 요일을 적은 일정이 맞는지 알아보게.</summary>
    private static string When(string epoch)
    {
        var time = DateTimeOffset.FromUnixTimeSeconds(long.Parse(epoch, CultureInfo.InvariantCulture)).LocalDateTime;
        return time.ToString(time.Year == DateTime.Now.Year ? "MM-dd (ddd) HH:mm" : "yyyy-MM-dd (ddd) HH:mm", CultureInfo.CurrentUICulture);
    }
}
