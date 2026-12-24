using ProxmoxClient.Presentation.Datacenter;
using ProxmoxClient.Presentation.Guest;
using ProxmoxClient.Presentation.Guest.Tabs;
using Xunit;

namespace ProxmoxClient.Core.Tests;

public class DatacenterOptionTests
{
    [Theory]
    [InlineData("type=insecure,network=10.1.0.0/24", "Lk_NotEncrypted · 10.1.0.0/24")]
    [InlineData("secure", "Lk_Encrypted")]
    [InlineData("type=other,new=1", "other · new=1")] // 모르는 값과 하위 설정은 적힌 그대로
    public void Migration(string raw, string shown) => Assert.Equal(shown, Shown(DatacenterOptionEditors.MigrationLike("migration", "x"), raw));

    [Theory]
    [InlineData("lower=200,upper=300", "200 ~ 300")]
    [InlineData("lower=200", "200 ~ 1000000")]
    [InlineData("upper=300,unique=1", "100 ~ 300 · unique=1")]
    public void NextId(string raw, string shown) => Assert.Equal(shown, Shown(DatacenterOptionEditors.NextId(), raw));

    [Theory]
    [InlineData("ha=static,ha-rebalance-on-start=1", "Lk_CrsStatic · DcOpt_CrsRebalance")]
    [InlineData("ha=dynamic,ha-rebalance-on-start=0", "Lk_CrsDynamic")]
    public void Crs(string raw, string shown) => Assert.Equal(shown, Shown(DatacenterOptionEditors.Crs(), raw));

    [Fact]
    public void OtherOptions()
    {
        Assert.Equal("Lk_HaMigrate", Shown(DatacenterOptionEditors.Ha(), "shutdown_policy=migrate"));
        Assert.Equal("DcOpt_Bw_migration 97.66 MiB/s · DcOpt_Bw_clone 50 MiB/s", Shown(DatacenterOptionEditors.Bwlimit(), "migration=100000,clone=51200"));
        Assert.Equal("DcOpt_AllowList · ops, dev", Shown(DatacenterOptionEditors.UserTagAccess(), "user-allow=list,user-allow-list=ops;dev"));
        Assert.Equal("DcOpt_TagShape: DcOpt_ShapeCircle · DcOpt_TagCase · DcOpt_TagColors: prod, dev",
            Shown(DatacenterOptionEditors.TagStyle(), "shape=circle,case-sensitive=1,color-map=prod:FF0000;dev:FFEB3B:000000"));
        Assert.Equal("PVE · pve.example.com", Shown(DatacenterOptionEditors.WebAuthn(), "rp=PVE,id=pve.example.com"));
    }

    [Theory]
    [InlineData("prod:FF0000;dev:ffeb3b:000000", null)]
    [InlineData(":FF0000", "Lk_TagNoName")]
    [InlineData("a b:FF0000", "Guest2_TagInvalid")]
    [InlineData("prod:FF0000;prod:00FF00", "Lk_TagTwice")]
    [InlineData("prod:FF00", "Lk_TagBadColor")]
    [InlineData("prod:FF0000:12", "Lk_TagBadColor")]
    public void TagColorProblems(string map, string? problem) => Assert.Equal(problem, TagColors.Problem(map));

    [Fact]
    public void TagColorChanges()
    {
        const string before = "prod:6A1B9A:FFFFFF;dev:FFEB3B;old:112233";
        Assert.Equal(before, TagColors.Format(TagColors.Parse(before)));
        Assert.Equal("dev #FFEB3B → #00FF00, web #4F8CFF, Lk_TagRemoved", TagColors.Changes(before, "prod:6A1B9A:FFFFFF;dev:00FF00;web:4F8CFF"));
    }

    private static string Shown(OptionEditor editor, string raw) => editor.Display!(raw);
}
