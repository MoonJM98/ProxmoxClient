using System.Text.RegularExpressions;
using ProxmoxClient.Presentation.Shared;
using static ProxmoxClient.Presentation.Shared.FormHelpers;
using Row = System.Collections.Generic.IReadOnlyDictionary<string, string>;

namespace ProxmoxClient.Presentation.Node;

/// <summary>노드 네트워크 입력 창의 값 — 새 이름을 정하고, 서버가 거절하거나 적용할 때에야 탈이 날 값을 미리 알린다.</summary>
internal static partial class NetworkForm
{
    /// <summary>범위를 정하지 않은 브리지에 서버가 적는 값.</summary>
    public const string AllVlans = "2-4094";

    /// <summary>비어 있는 첫 번호의 이름. VLAN 은 "장치.번호" 라 첫 브리지의 10번부터 본다.</summary>
    public static string NextName(string type, IReadOnlyList<Row> devices)
    {
        var bridge = devices.FirstOrDefault(d => Value(d, "type") == "bridge") is { } first ? first["iface"] : "vmbr0";
        var (prefix, start) = type switch { "bond" => ("bond", 0), "vlan" => ($"{bridge}.", 10), _ => ("vmbr", 0) };
        while (Exists(devices, $"{prefix}{start}")) start++;
        return $"{prefix}{start}";
    }

    /// <summary>이미 있거나 서버가 그 유형으로 알아보지 못할 이름이면 까닭.</summary>
    public static string? NameProblem(string type, string name, IReadOnlyList<Row> devices)
    {
        if (Exists(devices, name)) return UiText.T("Lk_NetTaken", name);
        if (type == "bond" && !BondName().IsMatch(name)) return UiText.T("Lk_NetBondName");

        // 리눅스는 15자까지 받는다. 브리지에 VLAN 태그를 쓰면 서버가 "vmbr0v4094" 처럼 붙인 이름을 더 만든다
        var longest = type == "bridge" ? 10 : 15;
        return name.Length <= longest && DeviceName().IsMatch(name) ? null : UiText.T("Lk_NetName", longest);
    }

    /// <summary>이름이 "장치.번호" 면 서버가 원본 장치와 번호를 모두 이름에서 정한다.</summary>
    public static bool NeedsVlanDevice(string name) => !name.Contains('.');

    /// <summary>"vlan번호" 면 번호만 이름에서 정한다.</summary>
    public static bool NeedsVlanId(string name) => NeedsVlanDevice(name) && !VlanName().IsMatch(name);

    /// <summary>주소도 없고 다른 장치에 묶이지도 않은 네트워크 장치.</summary>
    public static IEnumerable<string> Free(IReadOnlyList<Row> devices)
    {
        var used = devices.SelectMany(d => NetworkInterfaces.PortKeys.SelectMany(key => List(Value(d, key)))).ToHashSet();
        return devices.Where(d => Value(d, "type") == "eth" && Value(d, "cidr").Length == 0 && !used.Contains(d["iface"])).Select(d => d["iface"]);
    }

    /// <summary>VLAN 번호나 범위(30-40)가 아닌 첫 항목을 알린다.</summary>
    public static string? VlansProblem(string text)
    {
        var wrong = List(text).FirstOrDefault(item => !(item.Split('-') is { Length: 1 or 2 } ends &&
            int.TryParse(ends[0], out var from) && int.TryParse(ends[^1], out var to) && from >= 2 && from <= to && to <= 4094));
        return wrong is null ? null : UiText.T("Lk_NetVidsBad", wrong);
    }

    /// <summary>띄어쓰기나 쉼표로 나눠 적은 목록.</summary>
    public static IReadOnlyList<string> List(string text)
    {
        return text.Split([' ', ',', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
    }

    private static bool Exists(IReadOnlyList<Row> devices, string name)
    {
        return devices.Any(d => Value(d, "iface") == name);
    }

    [GeneratedRegex(@"^bond[0-9]{1,4}$")]
    private static partial Regex BondName();

    [GeneratedRegex("^vlan[0-9]+$")]
    private static partial Regex VlanName();

    [GeneratedRegex(@"^[a-zA-Z][a-zA-Z0-9_]+(\.[0-9]+)?$")]
    private static partial Regex DeviceName();
}
