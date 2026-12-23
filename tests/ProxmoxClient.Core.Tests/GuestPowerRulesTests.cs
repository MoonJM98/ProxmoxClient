using ProxmoxClient.Core.Models;
using ProxmoxClient.Presentation.Guest;
using static ProxmoxClient.Presentation.Guest.GuestPowerAction;

namespace ProxmoxClient.Core.Tests;

/// <summary>게스트 상태마다 걸 수 있는 전원 동작.</summary>
public sealed class GuestPowerRulesTests
{
    [Theory]
    [InlineData("running", Shutdown, Stop, Reboot, Suspend, Hibernate, Reset)]
    [InlineData("stopped", Start)]
    [InlineData("paused", Stop, Resume, Reset)]
    [InlineData("suspended", Stop, Resume, Reset)]
    [InlineData("prelaunch", Stop, Resume, Reset)]
    [InlineData("io-error", Shutdown, Stop, Reboot, Resume, Reset)]
    [InlineData("internal-error", Shutdown, Stop, Reboot, Reset)]
    [InlineData("unknown")]
    [InlineData("")]
    public void Vm(string status, params GuestPowerAction[] expected)
    {
        Assert.Equal(expected, Available(new PveResource { Kind = ResourceKind.Qemu, Status = status }));
    }

    [Theory]
    [InlineData("running", Shutdown, Stop, Reboot)]
    [InlineData("stopped", Start)]
    public void Container(string status, params GuestPowerAction[] expected)
    {
        Assert.Equal(expected, Available(new PveResource { Kind = ResourceKind.Lxc, Status = status }));
    }

    [Fact]
    public void Template()
    {
        Assert.Empty(Available(new PveResource { Kind = ResourceKind.Qemu, Status = "stopped", IsTemplate = true }));
    }

    private static GuestPowerAction[] Available(PveResource guest)
    {
        return [.. Enum.GetValues<GuestPowerAction>().Where(action => GuestPowerRules.IsAvailable(action, guest))];
    }
}
