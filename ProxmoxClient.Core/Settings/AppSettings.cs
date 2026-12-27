using System.Text.Json.Serialization;
using ProxmoxClient.Core.Api;

namespace ProxmoxClient.Core.Settings;

/// <summary>용량 표시 단위 — 값은 1024 거듭제곱 지수(KB=1 … PB=5), Auto 는 값 크기에 맞춰 선택.</summary>
public enum ByteDisplayUnit
{
    Auto = 0,
    KB = 1,
    MB = 2,
    GB = 3,
    TB = 4,
    PB = 5
}

/// <summary>창의 크기(배율을 뺀 값)와 왼쪽 위(화면 픽셀) — 최대화한 창은 풀었을 때의 것이다.</summary>
public sealed record WindowPlace(double Width, double Height, int X, int Y, bool IsMaximized);

/// <summary>앱 전역 설정 — 불변 record, 외부 입력은 항상 <see cref="Normalize" /> 를 거친다.</summary>
public sealed record AppSettings
{
    public const int MaxRefreshIntervalSeconds = 60;

    /// <summary>고를 수 있는 가장 짧은 간격 — 휴대폰 배치에서는 데이터·배터리를 아끼려고 늘린다.</summary>
    public static int MinRefreshIntervalSeconds { get; set; } = 1;

    /// <summary>저장한 설정이 없을 때의 간격.</summary>
    /// <inheritdoc cref="MinRefreshIntervalSeconds" />
    public static int DefaultRefreshIntervalSeconds { get; set; } = 1;

    /// <summary>시스템 언어를 따르는 값.</summary>
    public const string AutoLanguage = "auto";

    /// <summary>자동 새로고침 간격(초).</summary>
    public int RefreshIntervalSeconds { get; init; } = DefaultRefreshIntervalSeconds;

    /// <summary>앱 시작(연결) 시 자동 새로고침을 켤지.</summary>
    public bool AutoRefreshOnStart { get; init; } = true;

    /// <summary>용량(메모리·디스크·IO) 표시 단위.</summary>
    public ByteDisplayUnit ByteUnit { get; init; } = ByteDisplayUnit.Auto;

    /// <summary>표시 언어 코드("auto" = Windows 표시 언어, 그 외 "ko"·"en" 등 문화권 이름).</summary>
    public string Language { get; init; } = AutoLanguage;

    /// <summary>게스트 목록에 템플릿을 보일지.</summary>
    public bool ShowTemplates { get; init; } = true;

    /// <summary>글자 크기(%) — 화면 크기에 맞춘 크기에 곱한다.</summary>
    public int TextPercent { get; init; } = DefaultTextPercent;

    /// <summary>화면 보호(모바일) — 최근 앱 미리보기를 가리고 화면 캡처·녹화를 막는다(Android FLAG_SECURE).</summary>
    public bool SecureScreen { get; init; }

    /// <summary>메인 창 게스트 화면의 위쪽 상세 영역 높이(손잡이로 조절, px).</summary>
    public double GuestDetailHeight { get; init; } = DefaultGuestDetailHeight;

    /// <summary>메인 창 게스트 상세를 접어 둘지 — 접으면 이름·전원 줄만 남고 목록이 넓어진다.</summary>
    public bool GuestDetailCollapsed { get; init; }

    /// <summary>메인 창 게스트 목록을 정렬하는 열(값 이름, 예: "Name"). 비어 있으면 번호 순.</summary>
    public string GuestSortColumn { get; init; } = string.Empty;

    public bool GuestSortDescending { get; init; }

    /// <summary>메인 창 노드 화면의 왼쪽 노드 목록 너비(손잡이로 조절, px).</summary>
    public double NodeListWidth { get; init; } = DefaultNodeListWidth;

    /// <summary>메인 창 아래에 최근 작업을 펼쳐 둘지와 그 높이(손잡이로 조절, px).</summary>
    public bool TaskPanelOpen { get; init; }

    public double TaskPanelHeight { get; init; } = DefaultTaskPanelHeight;

    /// <summary>마지막으로 닫은 메인 창(PC) — 없으면 처음 크기로 연다.</summary>
    public WindowPlace? MainWindow { get; init; }

    /// <summary>마지막으로 닫은 셸 창과 게스트 화면(VNC·RDP) 창 — 자리는 쓰지 않는다. 열 때마다 메인 창 옆으로 정한다.</summary>
    public WindowPlace? ShellWindow { get; init; }

    public WindowPlace? ScreenWindow { get; init; }

    /// <summary>입력 창의 '고급' 칸을 펼쳐 둘지.</summary>
    public bool ShowAdvancedFields { get; init; }

    /// <summary>지난번에 쓴 2단계 인증 방식 — 다음에 먼저 고른다.</summary>
    public TfaKind? LastTfaKind { get; init; }

    public const int DefaultTextPercent = 100, MinTextPercent = 80, MaxTextPercent = 150, TextPercentStep = 10;
    public const double DefaultGuestDetailHeight = 300;
    public const double DefaultNodeListWidth = 290;
    public const double DefaultTaskPanelHeight = 200;
    public const double MinTaskPanelHeight = 120;

    [JsonIgnore] public TimeSpan RefreshInterval => TimeSpan.FromSeconds(RefreshIntervalSeconds);

    public AppSettings Normalize()
    {
        return this with
        {
            // 너무 짧으면 기본값 — 예전 휴대폰 앱은 쓰지도 않는 1초를 저장해 두었다
            RefreshIntervalSeconds = RefreshIntervalSeconds < MinRefreshIntervalSeconds
                ? DefaultRefreshIntervalSeconds
                : Math.Min(RefreshIntervalSeconds, MaxRefreshIntervalSeconds),
            ByteUnit = Enum.IsDefined(ByteUnit) ? ByteUnit : ByteDisplayUnit.Auto,
            Language = string.IsNullOrWhiteSpace(Language) ? AutoLanguage : Language.Trim(),
            GuestSortColumn = GuestSortColumn ?? string.Empty,
            LastTfaKind = LastTfaKind is { } kind && Enum.IsDefined(kind) ? kind : null,
            TextPercent = TextPercent is >= MinTextPercent and <= MaxTextPercent ? TextPercent : DefaultTextPercent,
            // 잘못 저장된 값(0·음수·지나치게 큼)은 기본값으로
            GuestDetailHeight = GuestDetailHeight is >= 110 and <= 2000 ? GuestDetailHeight : DefaultGuestDetailHeight,
            NodeListWidth = NodeListWidth is >= 180 and <= 2000 ? NodeListWidth : DefaultNodeListWidth,
            TaskPanelHeight = TaskPanelHeight is >= MinTaskPanelHeight and <= 2000 ? TaskPanelHeight : DefaultTaskPanelHeight,
            MainWindow = Usable(MainWindow),
            ShellWindow = Usable(ShellWindow),
            ScreenWindow = Usable(ScreenWindow)
        };

        static WindowPlace? Usable(WindowPlace? place) => place is { Width: >= 200 and <= 20000, Height: >= 200 and <= 20000 } ? place : null;
    }
}

/// <summary>%APPDATA%\ProxmoxClient\app-settings.json 저장소.</summary>
public sealed class AppSettingsStore(string? path = null)
    : JsonSettingsStore<AppSettings>(path ?? DefaultPath, settings => settings.Normalize())
{
    public static string DefaultPath => InAppData("app-settings.json");
}