using ProxmoxClient.Core.Api;
using ProxmoxClient.UI.Localization;
using ProxmoxClient.UI.Services;

/// <summary>실패의 글 — 흔한 것은 앞줄에 쉬운 말, 서버의 글은 그 아래.</summary>
public static class ErrorTextTests
{
    public static void ServerFailures(Checker c)
    {
        const string gone = "Configuration file 'nodes/pve2/qemu-server/102.conf' does not exist";
        const string disk = "can't lock file '/var/lock/pve-manager/pve-storage-nas' - got timeout";
        foreach (var (code, reason, plain) in new[]
                 {
                     (595, "No route to host", L.T("Error_NodeUnreachable")),
                     (595, "Connection timed out", L.T("Error_NodeUnreachable")),
                     (596, "Connection timed out", L.T("Error_NoAnswer")),
                     (502, "Bad Gateway", L.T("Error_NotReady")),
                     (503, "VM is starting up, please try again later", L.T("Error_NotReady")),
                     (504, "Gateway Time-out", L.T("Error_NoAnswer")),
                     (403, "Permission check failed (/vms/100, VM.PowerMgmt)", L.T("Error_NoPermission")),
                     (500, "VM is locked (backup)", L.T("Error_GuestLocked", L.T("Shell_Lock_backup"))),
                     (500, "CT is locked (snapshot-delete)", L.T("Error_GuestLocked", L.T("Shell_Lock_snapshot-delete"))),
                     (500, "VM is locked (suspended)", L.T("Error_Hibernated")),
                     (500, gone, L.T("Error_GuestGone")),
                     (500, disk, L.T("Error_OtherTask")),
                     (500, "VM 100 qmp command 'query-status' failed - got timeout", L.T("Error_NoAnswer"))
                 })
            c.Equal($"{plain}\n{reason} · HTTP {code}", Describe(code, reason), $"{code} {reason}");

        const string wrong = """{"data":null,"errors":{"timeout":"value must have a minimum value of 0"}}""";
        foreach (var (code, reason, body) in new[]
                 {
                     (500, "no such storage 'nas'", null), (596, "Broken pipe", null), (400, "Parameter verification failed.", wrong)
                 })
            c.Equal(ProxmoxApiException.FromResponse(code, reason, body).Message, Describe(code, reason, body), $"모르는 것은 그대로 — {reason}");
    }

    public static void TaskFailures(Checker c)
    {
        foreach (var (status, plain) in new[]
                 {
                     ("VM quit/powerdown failed - got timeout", L.T("Error_NotShutDown")),
                     ("can't lock file '/var/lock/qemu-server/lock-100.conf' - got timeout", L.T("Error_OtherTask")),
                     ("cfs-lock 'storage-nas' error: got lock request timeout", L.T("Error_OtherTask")),
                     ("VM is locked (migrate)", L.T("Error_GuestLocked", L.T("Shell_Lock_migrate")))
                 })
            c.Equal($"{plain}\n{status}", ErrorText.Explain(status), status);

        foreach (var status in new[] { "job errors", "WARNINGS: 2", "received interrupt" })
            c.Equal(status, ErrorText.Explain(status), $"모르는 것은 그대로 — {status}");
    }

    private static string Describe(int code, string reason, string? body = null)
    {
        return ErrorText.Describe(ProxmoxApiException.FromResponse(code, reason, body));
    }
}
