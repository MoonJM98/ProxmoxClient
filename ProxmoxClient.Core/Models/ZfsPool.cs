using System.Globalization;
using System.Text.Json;

namespace ProxmoxClient.Core.Models;

/// <summary>ZFS 풀 하나의 자세한 상태(zpool status) — 겹겹이 든 장치는 위에서부터 깊이와 함께 편다.</summary>
/// <param name="Scan">마지막이나 지금 하는 점검(스크럽·리실버).</param>
/// <param name="Status">무엇이 문제인지 — 정상이면 비어 있다.</param>
/// <param name="Action">권장 조치 — 정상이면 비어 있다.</param>
/// <param name="Errors">데이터 오류("No known data errors").</param>
public sealed record ZfsPool(string State, string Scan, string Status, string Action, string Errors, IReadOnlyList<ZfsDevice> Devices)
{
    public bool HasDataErrors => Errors is not ("" or "No known data errors");

    public static ZfsPool Parse(JsonElement pool)
    {
        var devices = new List<ZfsDevice>();
        AddDevices(pool, 0);
        return new ZfsPool(Text(pool, "state"), Text(pool, "scan"), Text(pool, "status"), Text(pool, "action"), Text(pool, "errors"), devices);

        void AddDevices(JsonElement parent, int depth)
        {
            if (!parent.TryGetProperty("children", out var children)) return;

            foreach (var device in children.EnumerateArray())
            {
                double[] errors = device.TryGetProperty("read", out _) ? [Number(device, "read"), Number(device, "write"), Number(device, "cksum")] : [];
                devices.Add(new ZfsDevice(Text(device, "name"), depth, Text(device, "state"), errors, Text(device, "msg")));
                AddDevices(device, depth + 1);
            }
        }
    }

    private static string Text(JsonElement element, string name)
    {
        return element.TryGetProperty(name, out var value) ? value.ToString() : string.Empty;
    }

    private static double Number(JsonElement element, string name)
    {
        return double.TryParse(Text(element, name), NumberStyles.Float, CultureInfo.InvariantCulture, out var number) ? number : 0;
    }
}

/// <summary>풀을 이루는 것 하나 — 풀 자신(깊이 0), 묶음(mirror-0), 디스크, 여분 디스크.</summary>
/// <param name="State">ONLINE · DEGRADED · FAULTED … — 묶음 제목(spares·logs)이면 비어 있다.</param>
/// <param name="Errors">읽기·쓰기·체크섬 오류 수 — 여분 디스크처럼 서버가 세지 않으면 비어 있다.</param>
public sealed record ZfsDevice(string Name, int Depth, string State, IReadOnlyList<double> Errors, string Message)
{
    public bool HasProblem => Errors.Any(count => count > 0) || State is not ("" or "ONLINE" or "AVAIL" or "INUSE");
}
