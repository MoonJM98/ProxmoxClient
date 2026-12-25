using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;

namespace ProxmoxClient.Core.Tests;

/// <summary>아이콘은 이름(글자)으로 찾아 없는 이름을 써도 오류 없이 빈자리가 된다.</summary>
public class IconTests
{
    [Fact]
    public void EveryIconIsDefined()
    {
        var themes = Files("ProxmoxClient.UI", "Themes", "*.axaml").Select(File.ReadAllText).ToList();
        var defined = themes.SelectMany(text => Regex.Matches(text, "x:Key=\"(Icon[A-Za-z]+)\"")).Select(m => m.Groups[1].Value).ToHashSet();
        var used = Files("ProxmoxClient.UI", "", "*.cs").Concat(Files("ProxmoxClient.Presentation", "", "*.cs"))
            .Concat(Files("ProxmoxClient.UI", "Views", "*.axaml")).Select(File.ReadAllText)
            .SelectMany(text => Regex.Matches(text, "(?:\"|Resource |MenuIcon )(Icon[A-Z][A-Za-z]+)")).Select(m => m.Groups[1].Value).ToHashSet();
        Assert.True(used.Count > 40);
        Assert.Empty(used.Except(defined).Except(["IconAssist", "IconTemplate"]));
    }

    private static IEnumerable<string> Files(string project, string folder, string pattern, [CallerFilePath] string file = "")
    {
        return Directory.GetFiles(Path.Combine(Path.GetDirectoryName(file)!, "..", "..", project, folder), pattern, SearchOption.AllDirectories)
            .Where(path => !path.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}"));
    }
}
