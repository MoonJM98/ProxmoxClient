using ProxmoxClient.Presentation.Shared;

namespace ProxmoxClient.Core.Tests;

/// <summary>입력 창 — 확인 창에 보일 바뀐 칸과 숫자 범위.</summary>
public sealed class FormTests
{
    private static readonly FormField[] Fields =
    [
        new() { Key = "name", LabelKey = "Name", Initial = "web" },
        new() { Key = "memory", LabelKey = "Memory", Initial = " 2048 " },
        new() { Key = "mode", LabelKey = "Mode", Kind = FormFieldKind.Choice, Initial = "a", Choices = [("a", "Alpha"), ("b", "Beta")] },
        new() { Key = "on", LabelKey = "On", Kind = FormFieldKind.Bool },
        new() { Key = "password", LabelKey = "Password", Kind = FormFieldKind.Password },
        new() { Key = "confirm", LabelKey = "Again", Kind = FormFieldKind.Password },
        new() { Key = "_section", LabelKey = "Section", Kind = FormFieldKind.Section }
    ];

    private static Dictionary<string, string> Values(params (string Key, string Value)[] changed)
    {
        var values = new Dictionary<string, string>
        {
            ["name"] = "web", ["memory"] = "2048", ["mode"] = "a", ["on"] = "0", ["password"] = "", ["confirm"] = ""
        };
        foreach (var (key, value) in changed) values[key] = value;
        return values;
    }

    [Fact]
    public void ChangedFieldsOnly()
    {
        Assert.Empty(FormChanges.Lines(Fields, Values(), changedOnly: true));
        Assert.Equal(["Memory: 2048 → 4096", "Mode: Alpha → Beta"],
            FormChanges.Lines(Fields, Values(("memory", "4096"), ("mode", "b")), changedOnly: true));
    }

    [Fact]
    public void OrderCountsOnlyWhereItMatters()
    {
        FormField[] Lists(bool ordered) =>
            [new() { Key = "boot", LabelKey = "Boot", Kind = FormFieldKind.MultiChoice, IsOrdered = ordered, Initial = "scsi0,net0" }];
        var moved = new Dictionary<string, string> { ["boot"] = "net0,scsi0" };
        Assert.Equal(["Boot: scsi0, net0 → net0, scsi0"], FormChanges.Lines(Lists(ordered: true), moved, changedOnly: true));
        Assert.Empty(FormChanges.Lines(Lists(ordered: false), moved, changedOnly: true));
    }

    [Fact]
    public void EveryFilledField()
    {
        var lines = FormChanges.Lines(Fields, Values(("on", "1")), changedOnly: false);
        Assert.Equal(["Name", "Memory", "Mode", "On"], lines.Select(l => l.Split(':')[0]));
    }

    [Fact]
    public void PasswordIsHidden()
    {
        var lines = FormChanges.Lines(Fields, Values(("password", "S3cret"), ("confirm", "S3cret")), changedOnly: true);
        Assert.StartsWith("Password: ", Assert.Single(lines));
        Assert.DoesNotContain("S3cret", lines[0]);
    }

    [Theory]
    [InlineData("", true)]
    [InlineData("1", true)]
    [InlineData("10", true)]
    [InlineData("0", false)]
    [InlineData("11", false)]
    [InlineData("1.5", false)]
    [InlineData("abc", false)]
    public void NumberInRange(string text, bool ok)
    {
        Assert.Equal(ok, new NumberRange(1, 10).Problem(text) is null);
    }

    [Fact]
    public void DecimalsInRange()
    {
        Assert.Null(new NumberRange(0, 128, 0.1, Decimals: true).Problem("1.5"));
        Assert.NotNull(new NumberRange(0, 128, 0.1, Decimals: true).Problem("129"));
    }
}
