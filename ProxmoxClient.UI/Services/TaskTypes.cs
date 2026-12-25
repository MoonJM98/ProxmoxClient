using ProxmoxClient.Core.Models;
using ProxmoxClient.UI.Localization;

namespace ProxmoxClient.UI.Services;

/// <summary>작업 종류(qmstart 등)를 읽기 쉬운 이름으로.</summary>
public static class TaskTypes
{
    public static string Describe(PveTask task)
    {
        var name = Name(task.Type);
        return string.IsNullOrEmpty(task.Id) ? name : $"{name} · {GuestNames.Label(task.Id)}";
    }

    /// <summary>끝나기를 기다릴 작업인가 — 열어 둔 콘솔도 서버에는 도는 작업으로 나온다.</summary>
    public static bool IsWork(PveTask task)
    {
        return task.IsRunning && task.Type is not ("vncproxy" or "vncshell" or "termproxy" or "spiceproxy" or "spiceshell");
    }

    public static string Name(string type)
    {
        var key = "TaskType_" + type;
        var text = L.T(key);
        return text == key ? type : text;
    }
}
