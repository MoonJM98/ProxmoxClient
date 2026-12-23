using ProxmoxClient.Presentation.Shared;
using static ProxmoxClient.Presentation.Shared.FormHelpers;
using Row = System.Collections.Generic.IReadOnlyDictionary<string, string>;

namespace ProxmoxClient.Presentation.Node;

/// <summary>디스크를 고르거나 지울 때 보일 글 — 같은 모델이 여럿이어도 크기와 일련번호로 알아본다. 값은 GET …/disks/list 의 한 줄.</summary>
internal static class DiskChoices
{
    /// <summary>입력 창의 고르는 목록 — 값은 장치 경로.</summary>
    public static IReadOnlyList<(string Value, string Label)> From(IEnumerable<Row> disks)
    {
        return disks.Select(disk => (Value(disk, "devpath"), Label(disk))).ToList();
    }

    /// <summary>"/dev/sdb · 3.64 TiB · WDC WD40EFRX · S/N WD-WCC7K0000001" — 모르는 값은 뺀다.</summary>
    public static string Label(Row disk)
    {
        var serial = Known(disk, "serial");
        return string.Join(" · ", new[]
        {
            Value(disk, "devpath"), TableFormats.Bytes(Value(disk, "size")), Known(disk, "model"), serial.Length > 0 ? "S/N " + serial : ""
        }.Where(part => part.Length > 0));
    }

    /// <summary>되돌릴 수 없는 작업 앞에 보일 것 — 종류 · 용도 · 크기 · 모델 · 일련번호를 한 줄씩.</summary>
    public static string Describe(Row disk)
    {
        return string.Join("\n", new[]
        {
            ("Table_Type", TypeName(Value(disk, "type"))), ("Table_Usage", Usage(disk)), ("Table_Size", TableFormats.Bytes(Value(disk, "size"))),
            ("Table_Model", Known(disk, "model")), ("Table_Serial", Known(disk, "serial"))
        }.Where(line => line.Item2.Length > 0).Select(line => $"{UiText.T(line.Item1)}: {line.Item2}"));
    }

    /// <summary>쓰는 곳 — "LVM · osd.3". 아무도 쓰지 않으면 "사용 안 함".</summary>
    public static string Usage(Row disk)
    {
        var usage = Value(disk, "used") switch
        {
            "" => UiText.T("Nh_DiskUnused"),
            "partitions" => UiText.T("Nh_DiskPartitions"),
            "mounted" => UiText.T("Nh_DiskMounted"),
            var used => used
        };
        return int.TryParse(Value(disk, "osdid"), out var osd) && osd >= 0 ? $"{usage} · osd.{osd}" : usage; // 없으면 -1
    }

    public static string TypeName(string type)
    {
        return type == "nvme" ? "NVMe" : type.ToUpperInvariant();
    }

    /// <summary>고른 디스크(쉼표로 이은 경로)의 크기가 서로 다른가.</summary>
    public static bool HaveDifferentSizes(IEnumerable<Row> disks, string chosen)
    {
        var paths = chosen.Split(',');
        return disks.Where(disk => paths.Contains(Value(disk, "devpath"))).Select(disk => Value(disk, "size")).Distinct().Count() > 1;
    }

    /// <summary>서버는 모르는 값을 "unknown" 으로 준다.</summary>
    public static string Known(Row disk, string key)
    {
        return Value(disk, key) is var value && value != "unknown" ? value : string.Empty;
    }
}
