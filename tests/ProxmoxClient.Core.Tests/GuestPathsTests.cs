using ProxmoxClient.Core.Files;

namespace ProxmoxClient.Core.Tests;

/// <summary>터미널에 넣는 경로와 올린 파일의 이름.</summary>
public sealed class GuestPathsTests
{
    [Theory]
    [InlineData("/tmp/paste-20261223-101500.png", "/tmp/paste-20261223-101500.png")]
    [InlineData("/tmp/한글.png", "/tmp/한글.png")]
    [InlineData("/tmp/화면 1.png", "'/tmp/화면 1.png'")]
    [InlineData("/tmp/it's $HOME.txt", @"'/tmp/it'\''s $HOME.txt'")]
    [InlineData("/tmp/a\\b", @"'/tmp/a\b'")] // Linux 에서는 \ 도 이름의 글자다
    [InlineData(@"C:\Users\Public\a.png", @"C:\Users\Public\a.png")]
    [InlineData(@"C:\Users\Public\화면 1.png", "\"C:\\Users\\Public\\화면 1.png\"")]
    public void Quote(string path, string expected)
    {
        Assert.Equal(expected, GuestPaths.Quote(path));
    }

    [Theory]
    [InlineData("a.png", "a.png")]
    [InlineData("b.png", "b-3.png")]
    [InlineData("B.png", "B.png")]
    [InlineData("README", "README-2")]
    [InlineData("a/b\n.txt", "a_b_.txt")]
    [InlineData("\u1100\u1161.txt", "가.txt")] // 맥의 파일 이름은 자모로 풀려 있다
    public void FreeName(string name, string expected)
    {
        var taken = new HashSet<string> { "b.png", "b-2.png", "README" };
        Assert.Equal(expected, GuestPaths.FreeName(name, taken));
    }

    [Theory]
    [InlineData("/tmp", true)]
    [InlineData(@"C:\Users\Public", true)]
    [InlineData("D:/자료", true)]
    [InlineData(@"\\192.168.0.5\공유", true)]
    [InlineData("~", false)]
    [InlineData("tmp", false)]
    [InlineData("C:", false)]
    public void IsFull(string path, bool expected)
    {
        Assert.Equal(expected, GuestPaths.IsFull(path));
    }

    [Theory]
    [InlineData("/C:/Users/kim/a b.png", @"C:\Users\kim\a b.png")]
    [InlineData("/tmp/a.png", "/tmp/a.png")]
    [InlineData(@"C:\a.png", @"C:\a.png")]
    public void Native(string path, string expected)
    {
        Assert.Equal(expected, GuestPaths.Native(path));
    }

    [Fact]
    public void FreeNameWithBrokenLetter()
    {
        Assert.Equal("\ufffd.txt", GuestPaths.FreeName("\ud800.txt", new HashSet<string>()));
    }

    [Fact]
    public void NodeFilesUseItsOwnRoot()
    {
        Assert.Equal("( R=; eval 'cat -- \"$R/etc/hostname\"' )",
            ContainerScripts.With(ContainerFileSystem.NodeItself, "cat -- \"$R/etc/hostname\""));
        Assert.StartsWith("pvc_with 200 ", ContainerScripts.With(200, "true"));
    }
}
