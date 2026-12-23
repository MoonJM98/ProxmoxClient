namespace ProxmoxClient.Presentation.Guest.Tabs;

/// <summary>QEMU 모니터 명령의 종류 — 보내기 전에 물을지 정한다.</summary>
internal static class MonitorCommands
{
    /// <summary>보기만 하는 명령(한 줄) — 서버도 이 셋은 추가 권한 없이 받는다. 줄임말(i 등)은 다른 명령이므로 그대로 적은 것만.</summary>
    public static bool IsQuery(string command)
    {
        return Name(command) is "info" or "help" or "?" && !command.Any(char.IsControl);
    }

    /// <summary>VM 이 꺼지거나 다시 시작되는 명령(q 는 quit 의 줄임말).</summary>
    public static bool StopsGuest(string command)
    {
        return Name(command) is "quit" or "q" or "system_reset" or "system_powerdown";
    }

    private static string Name(string command)
    {
        return command.Split(' ')[0];
    }
}
