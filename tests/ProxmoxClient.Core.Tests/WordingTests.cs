using System.Runtime.CompilerServices;
using System.Xml.Linq;

namespace ProxmoxClient.Core.Tests;

/// <summary>같은 것은 어느 화면에서나 같은 말로 부른다.</summary>
public class WordingTests
{
    private static readonly (string Avoid, string Use)[] Korean =
    [
        ("스토리지", "저장소"), ("새로 고침", "새로고침"), ("스냅샷", "스냅숏"), ("롤백", "되돌리기"), ("마이그레이션", "이전"), ("가상 네트워크", "VNet"),
        ("자원", "리소스"), ("다운로드", "내려받기"), ("업로드", "올리기"), ("일시 정지", "일시정지"), ("일시 중지", "일시정지"), ("아니오", "아니요"),
        ("아이디", "사용자 이름"), ("사용자명", "사용자 이름"), ("디렉토리", "디렉터리"), ("브릿지", "브리지")
    ];

    private static readonly (string Avoid, string Use)[] English =
        [("virtual network", "VNet"), ("log in ", "sign in"), ("log out", "sign out"), ("network card", "network device")];

    [Fact]
    public void OneWordForOneThing()
    {
        var wrong = new[] { "ProxmoxClient.UI", "ProxmoxClient.Core" }
            .SelectMany(project => Directory.GetFiles(Path.Combine(Root(), project, "Localization"), "*.resx"))
            .SelectMany(file => XDocument.Load(file).Descendants("data").SelectMany(data => (file.EndsWith(".en.resx") ? English : Korean)
                .Where(word => data.Element("value")!.Value.Contains(word.Avoid, StringComparison.OrdinalIgnoreCase))
                .Select(word => $"{data.Attribute("name")!.Value}: {word.Avoid} → {word.Use}")));
        Assert.Empty(wrong);
    }

    private static string Root([CallerFilePath] string file = "") => Path.Combine(Path.GetDirectoryName(file)!, "..", "..");
}
