namespace ProxmoxClient.UI.Platform;

/// <summary>
///     화면 형태 — 같은 뷰모델·화면 코드를 쓰고 배치만 나눈다.
///     Desktop: WPF 와 같은 배치·크기. Tablet: PC 와 같은 배치(표·분할 화면)에 손가락 크기.
///     Mobile(휴대폰): 페이지 스택·카드 목록·손가락 크기.
/// </summary>
public enum FormFactor
{
    Mobile,
    Desktop,
    Tablet
}

public static class PlatformInfo
{
    /// <summary>
    ///     화면 형태 — 각 헤드가 앱을 만들기 전에 정하고, 터치 기기는 쓰는 중에 크기가 달라지면 셸(AppShell)이 바꾼다.
    ///     화면은 만들 때 이 값을 읽으므로 이미 연 화면은 바뀌지 않는다. 그래서 static 에 담아 두지 않는다.
    /// </summary>
    public static FormFactor FormFactor { get; set; } = FormFactor.Mobile;

    /// <summary>
    ///     기기가 알려 주는 화면의 짧은 변(Android) — 키보드가 올라오면 창이 줄어드는 기기가 있어 창 크기로는 알 수 없다.
    ///     null 이면 창 크기로 안다.
    /// </summary>
    public static double? ShortSide { get; set; }

    /// <summary>기기 설정의 글자 크기를 이만큼까지만 따른다 — 더 크면 단추 이름과 표가 잘린다.</summary>
    public const double MaxDeviceText = 1.3;

    /// <summary>
    ///     터치 기기에서 짧은 변이 이만한 화면의 배치 — 560~600 은 지금 것을 두어 경계에서 오락가락하지 않는다.
    ///     글자가 <paramref name="text" /> 배면 그만큼 좁은 화면이다: 작은 태블릿에서 글자를 키우면 옆 메뉴에 밀린 입력 칸이 잘려 휴대폰 배치가 낫다.
    /// </summary>
    public static FormFactor LayoutFor(double shortSide, double text)
    {
        return shortSide switch
        {
            > 0 when shortSide / text < 480 => FormFactor.Mobile,
            >= 600 => FormFactor.Tablet,
            > 0 and < 560 => FormFactor.Mobile,
            _ => FormFactor
        };
    }

    /// <summary>PC 형 배치(DataGrid 표, 왼쪽 탭 + 내용, 메인 창) — 데스크톱과 태블릿.</summary>
    public static bool IsDesktop => FormFactor != FormFactor.Mobile;

    /// <summary>손가락으로 다루는 화면 — 휴대폰과 태블릿(버튼·행·입력칸을 크게).</summary>
    public static bool IsTouch => FormFactor != FormFactor.Desktop;

    /// <summary>이 기기에 맞춰 다르게 말하는 문구의 키 꼬리 — 휴대폰은 누르기·길게 누르기, 맥은 ⌘. 그런 문구가 없으면 원래 것을 쓴다.</summary>
    public static string? TextSuffix => !IsDesktop ? "_Mobile" : OperatingSystem.IsMacOS() ? "_Mac" : null;

    /// <summary>복사·붙여넣기가 ⌘ 인 기기(맥·iPad) — Ctrl+C·V 는 셸의 것이다.</summary>
    public static bool HasCommandKey { get; } = OperatingSystem.IsMacOS() || OperatingSystem.IsIOS();

    /// <summary>단축키 표기 — 맥은 터미널의 Ctrl+Shift 도 다른 화면의 Ctrl 도 ⌘ 다.</summary>
    public static string Shortcut(string keys)
    {
        return OperatingSystem.IsMacOS() ? keys.Replace("Ctrl+Shift+", "⌘").Replace("Ctrl+", "⌘") : keys;
    }

    /// <summary>저장 창에서 고른 파일에만 쓸 수 있는 기기 — 경로를 알아도 그 옆에 다른 파일을 만들 수 없다.</summary>
    public static bool WritesPickedFilesOnly { get; } = OperatingSystem.IsAndroid() || OperatingSystem.IsIOS();

    /// <summary>추천을 끈 칸을 비밀번호 칸으로 여기는 기기(Android) — 키보드가 영문 자판만 내놓는다.</summary>
    public static bool NoSuggestionsMeansPassword { get; } = OperatingSystem.IsAndroid();

    /// <summary>SMB 공유를 열 수 있는지 — Windows 의 SMB 클라이언트를 쓴다.</summary>
    public static bool HasSmbClient { get; } = OperatingSystem.IsWindows();
}
