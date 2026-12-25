using ProxmoxClient.Presentation.Datacenter;
using ProxmoxClient.Presentation.Guest;
using ProxmoxClient.Presentation.Guest.Tabs;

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
    [InlineData("upper=300,unique=1,enforce=0,new=1", "100 ~ 300 · Dc2_NextIdUnique · new=1")]
    public void NextId(string raw, string shown) => Assert.Equal(shown, Shown(DatacenterOptionEditors.NextId(), raw));

    /// <summary>번호 규칙은 아는 서버에만 — 상한은 범위에 들지 않으므로 하한과 같아도 안 된다.</summary>
    [Theory]
    [InlineData(true, "200", "300", null, "lower=200,upper=300,enforce=1")]
    [InlineData(false, "200", "300", null, "lower=200,upper=300,unique=1")]
    [InlineData(true, "300", "300", "DcOpt_NextIdOrder", null)]
    [InlineData(true, "2000000", "", "DcOpt_NextIdOrder", null)] // 상한을 비우면 1000000
    public void NextIdRules(bool rules, string lower, string upper, string? problem, string? saved)
    {
        const string raw = "lower=100,upper=300,unique=1";
        var editor = DatacenterOptionEditors.NextId(rules);
        var values = editor.Fields(raw, new Dictionary<string, string>()).ToDictionary(field => field.Key, field => field.Initial);
        Assert.Equal(rules, values.ContainsKey("unique"));
        (values["lower"], values["upper"]) = (lower, upper);
        if (rules) (values["unique"], values["enforce"]) = ("0", "1");
        Assert.Equal(problem, editor.Validate!(values));
        if (saved is not null) Assert.Equal(saved, editor.Build(values, raw)["next-id"]);
    }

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

    /// <summary>서버는 초, 화면은 일 — 고치지 않은 기간은 서버의 값 그대로, 하루보다 짧아도 0 으로 보이지 않는다.</summary>
    [Theory]
    [InlineData("", "", "90", "max-lifetime=7776000,require-expiry=1")]
    [InlineData("max-lifetime=100,new=1", "0.01", "0.01", "max-lifetime=100,new=1,require-expiry=1")]
    [InlineData("max-lifetime=100,require-expiry=1", "0.01", "", "require-expiry=1")]
    [InlineData("max-lifetime=86400", "1", "", "")]
    public void TokenPolicy(string raw, string shown, string days, string saved)
    {
        var editor = DatacenterOptionEditors.TokenPolicy();
        var values = editor.Fields(raw, new Dictionary<string, string>()).ToDictionary(field => field.Key, field => field.Initial);
        Assert.Equal(shown, values["max-lifetime"]);
        values["max-lifetime"] = days;
        Assert.Equal(saved, editor.Build(values, raw)["token-policy"]);
    }

    [Fact]
    public void TokenPolicyText() => Assert.Equal("Dc2_TokenMaxDays 90 · Dc2_TokenNeedsPrivsep · new=1",
        Shown(DatacenterOptionEditors.TokenPolicy(), "max-lifetime=7776000,require-privilege-separation=1,require-expiry=0,new=1"));

    [Theory]
    [InlineData("1,burst=20,rate=10/minute", "1 10 minute 20", "enable=1,burst=20,rate=10/minute")]
    [InlineData("", "1 1 second 5", "enable=1,rate=1/second,burst=5")] // 서버 기본값
    [InlineData("enable=0,rate=3/day", "0 3 day 5", "enable=0,rate=3/day")] // 꺼도 나머지는 남는다
    public void LogRateLimit(string raw, string fields, string saved)
    {
        var editor = DatacenterOptionEditors.LogRateLimit();
        var values = editor.Fields(raw, new Dictionary<string, string>()).ToDictionary(field => field.Key, field => field.Initial);
        Assert.Equal(fields, string.Join(' ', values.Values));
        Assert.Equal(saved, editor.Build(values, raw)["log_ratelimit"]);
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
