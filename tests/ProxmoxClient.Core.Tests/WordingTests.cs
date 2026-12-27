using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace ProxmoxClient.Core.Tests;

/// <summary>같은 것은 어느 화면에서나 같은 말로 부른다.</summary>
public class WordingTests
{
    private static readonly (string Avoid, string Use)[] Korean =
    [
        ("스토리지", "저장소"), ("새로 고침", "새로고침"), ("스냅샷", "스냅숏"), ("롤백", "되돌리기"), ("마이그레이션", "이전"), ("가상 네트워크", "VNet"),
        ("자원", "리소스"), ("다운로드", "내려받기"), ("업로드", "올리기"), ("일시 정지", "일시정지"), ("일시 중지", "일시정지"), ("아니오", "아니요"),
        ("아이디", "사용자 이름"), ("사용자명", "사용자 이름"), ("디렉토리", "디렉터리"), ("브릿지", "브리지"),
        ("마운트 포인트", "마운트 지점"), ("컨테이너 템플릿", "CT 템플릿"), ("링크 열기", "주소 열기")
    ];

    private static readonly (string Avoid, string Use)[] English =
        [("virtual network", "VNet"), ("log in ", "sign in"), ("log out", "sign out"), ("network card", "network device"),
        ("container template", "CT template")];

    /// <summary>{0} 이 대상이 아닌 제목 — 더할 것의 종류, 이름만 보이는 창, 개수.</summary>
    private static readonly string[] WithoutTarget =
    [
        "DcStorage_AddTitle", "DcMetrics_AddTypeTitle", "DcNotify_AddTypeTitle", "DcRealms_AddTypeTitle",
        "NodeWindow_Title", "StorageWindow_Title", "Wz_DiskTitle", "Wz_MountTitle", "Phone_ProblemsTitle"
    ];

    [Fact]
    public void OneWordForOneThing()
    {
        var wrong = Texts().SelectMany(text => (text.IsEnglish ? English : Korean)
            .Where(word => text.Value.Contains(word.Avoid, StringComparison.OrdinalIgnoreCase))
            .Select(word => $"{text.Name}: {word.Avoid} → {word.Use}"));
        Assert.Empty(wrong);
    }

    [Fact]
    public void TitlesAreFeatureThenTarget()
    {
        var wrong = Texts().Where(text => text.Name.EndsWith("Title") && !WithoutTarget.Contains(text.Name) && text.Value.Contains('{'))
            .Where(text => !Regex.IsMatch(text.Value, @" · [^{]*\{"))
            .Select(text => $"{text.Name}: {text.Value} → 기능 · 대상");
        Assert.Empty(wrong);
    }

    private static IEnumerable<(bool IsEnglish, string Name, string Value)> Texts() => new[] { "ProxmoxClient.UI", "ProxmoxClient.Core" }
        .SelectMany(project => Directory.GetFiles(Path.Combine(Root(), project, "Localization"), "*.resx"))
        .SelectMany(file => XDocument.Load(file).Descendants("data")
            .Select(data => (file.EndsWith(".en.resx"), data.Attribute("name")!.Value, data.Element("value")!.Value)));

    private static string Root([CallerFilePath] string file = "") => Path.Combine(Path.GetDirectoryName(file)!, "..", "..");
}
