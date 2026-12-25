using ProxmoxClient.Core.Models;
using ProxmoxClient.Presentation.Guest;

namespace ProxmoxClient.Core.Tests;

public class SnapshotConfigTests
{
    private static readonly Dictionary<string, string> Then = new()
    {
        ["memory"] = "2048", ["cores"] = "2", ["scsi0"] = "local-lvm:vm-100-disk-0,size=32G", ["onboot"] = "1", ["cipassword"] = "$5$hash",
        ["args"] = "-cpu host", ["digest"] = "old", ["snaptime"] = "1759276800", ["description"] = "점검 전", ["runningcpu"] = "kvm64"
    };

    private static readonly Dictionary<string, string> Now = new()
    {
        ["memory"] = "4096", ["cores"] = "2", ["scsi0"] = "local-lvm:vm-100-disk-0,size=32G", ["scsi1"] = "local-lvm:vm-100-disk-1,size=8G",
        ["cipassword"] = "**********", ["digest"] = "new", ["description"] = "웹 서버"
    };

    private static readonly IReadOnlyList<IReadOnlyDictionary<string, string>> Rows = SnapshotConfig.Rows(Then, Now, ResourceKind.Qemu);

    [Fact]
    public void ChangedRowsComeFirstWithTheValueNow()
    {
        // 문구는 키로 나온다. 뒤에 붙인 디스크는 그때 없었다
        Assert.Equal(["Hw_Memory", "Hw_Disk", "GuestSettingsWindow_03", "args"], Rows.TakeWhile(row => row["now"].Length > 0).Select(row => row["name"]));
        Assert.Equal("Common_None", Rows[1]["then"]);
        Assert.All(Rows.Skip(4), row => Assert.Empty(row["now"]));
    }

    [Fact]
    public void RecordsAndPasswordHashAreLeftOut()
    {
        var text = string.Join('\n', Rows.SelectMany(row => row.Values));

        Assert.DoesNotContain("$5$hash", text);
        Assert.DoesNotContain("1759276800", text);
        Assert.DoesNotContain("점검 전", text);
        Assert.DoesNotContain("runningcpu", text);
    }
}
