using System.Text.RegularExpressions;
using ProxmoxClient.Presentation.Datacenter;
using ProxmoxClient.Presentation.Shared;
using ProxmoxClient.Core.Api;
using ProxmoxClient.Core.Models;

namespace ProxmoxClient.Presentation.Guest.Hardware;

/// <summary>
///     장치 연결 편집기 — USB·PCI·Virtiofs(웹 UI USBEdit·PCIEdit·VirtiofsEdit 와 같은 값 형식).
///     장치 목록은 노드 하드웨어(…/hardware/usb|pci)와 데이터센터 리소스 매핑(cluster/mapping/…)에서 읽는다.
/// </summary>
internal static partial class PassthroughEditors
{
    private const int MaxUsbOld = 5;
    private const int MaxUsbNew = 14;
    private const int MaxPci = 16;
    private const int MaxVirtiofs = 10;

    [GeneratedRegex(@"-(\d+)\.(\d+)")]
    private static partial Regex MachineVersion();

    [GeneratedRegex(@"^(0x)?([a-fA-F0-9]{4}):(0x)?([a-fA-F0-9]{4})$")]
    private static partial Regex UsbId();

    [GeneratedRegex(@"^\d+-\d+(\.\d+)*$")]
    private static partial Regex UsbPort();

    [GeneratedRegex("^0x[0-9a-fA-F]{4}$")]
    private static partial Regex PciId();

    private static string V(IReadOnlyDictionary<string, string> values, string key)
    {
        return values.TryGetValue(key, out var v) ? v.Trim() : string.Empty;
    }

    private static IReadOnlyDictionary<string, string> One(string key, string value)
    {
        return new Dictionary<string, string>(StringComparer.Ordinal) { [key] = value };
    }

    /// <summary>표 조회 실패(권한·버전)는 빈 목록으로 — 편집 창은 열리고 직접 입력은 할 수 있다.</summary>
    private static async Task<IReadOnlyList<IReadOnlyDictionary<string, string>>> HostDevicesAsync(
        HardwareContext ctx, string bus)
    {
        try
        {
            return await ctx.Api.Guests.HostDevicesAsync(ctx.Guest.Node, bus);
        }
        catch (ProxmoxApiException ex)
        {
            PresentationLog.Warn($"[하드웨어] {bus} 장치 조회 실패: {ex.Message}");
            return [];
        }
    }

    /// <summary>매핑과, 이 게스트의 노드에서 쓸 수 없는 까닭(쓸 수 있으면 null) — 서버가 매핑(8.0+, dir 은 8.3+)을 모르면 빈 목록.</summary>
    private static async Task<IReadOnlyList<(string Id, string? Problem)>> MappingsAsync(HardwareContext ctx, string kind)
    {
        if (!ctx.Api.Mappings.Kinds.Contains(kind)) return [];
        try
        {
            var node = ctx.Guest.Node;
            var rows = await ctx.Api.Mappings.ListAsync(kind);
            var problems = await ctx.Api.Mappings.ProblemsAsync(kind, node);
            return rows.Select(row => (row["id"], MappingHealth.Nodes(row).Contains(node)
                ? problems.GetValueOrDefault(row["id"])
                : UiText.T("Cm_MappingNoNode", node))).ToList();
        }
        catch (ProxmoxApiException ex)
        {
            PresentationLog.Warn($"[하드웨어] {kind} 매핑 조회 실패: {ex.Message}");
            return [];
        }
    }

    /// <summary>매핑 고르기 — 이 노드에서 쓸 수 없는 것은 목록에 적고, 고르면 까닭을 보인다.</summary>
    private static FormField MappingField(string key, string labelKey, IReadOnlyList<(string Id, string? Problem)> mappings, string initial,
        Func<IReadOnlyDictionary<string, string>, bool>? visible = null, string? hint = null)
    {
        return new FormField
        {
            Key = key, LabelKey = labelKey, Kind = FormFieldKind.Choice, Required = true, Initial = initial, VisibleWhen = visible,
            Choices = mappings.Select(m => (m.Id, m.Problem is null ? m.Id : UiText.T("Cm_MappingUnusable", m.Id))).ToList(),
            LiveHint = values => mappings.FirstOrDefault(m => m.Id == V(values, key)).Problem ?? hint
        };
    }

    // ------------------------------------------------------------ USB

    /// <summary>
    ///     USB 최대 수 — 머신 버전이 없거나 7.1 이상이고, OS 가 Linux 또는 Windows 8 이상이면 14(모두 xHCI), 아니면 5.
    /// </summary>
    internal static int MaxUsb(string ostype, string machine)
    {
        var version = MachineVersion().Match(machine);
        var newMachine = !version.Success
                         || int.Parse(version.Groups[1].Value) * 100 + int.Parse(version.Groups[2].Value) >= 701;
        var winNumber = ostype.StartsWith("win", StringComparison.Ordinal)
                        && int.TryParse(ostype[3..], out var n) ? n : 0;
        return newMachine && (ostype == "l26" || winNumber > 7) ? MaxUsbNew : MaxUsbOld;
    }

    /// <summary>USB — SPICE 포트 / 매핑된 장치 / 제조사:제품 ID / 포트. USB3 는 포트가 5개인 구형 조합에서만 고른다.</summary>
    public static async Task<HardwareEdit> UsbAsync(HardwareContext ctx, string? key)
    {
        var max = MaxUsb(ctx.Get("ostype"), ctx.Get("machine"));
        var target = key ?? ctx.FreeSlot("usb", max);
        var usb = key is null ? PropertyString.Empty : PropertyString.Parse(ctx.Get(key), "host");
        var host = usb.Get("host");
        var mode = key is null || host == "spice" ? "spice"
            : usb.Has("mapping") ? "mapped"
            : UsbPort().IsMatch(host) ? "port" : "device";
        var devices = UsbChoices(await HostDevicesAsync(ctx, "usb"));
        var fields = new List<FormField>
        {
            new() { Key = "mode", LabelKey = "HwEd_UsbMode", Kind = FormFieldKind.Choice, Initial = mode,
                Choices = [("spice", "HwEd_UsbSpice"), ("mapped", "HwEd_UsbMapped"),
                    .. ctx.Api.IsRoot ? [("device", "HwEd_UsbDevice"), ("port", "HwEd_UsbPort")] : Array.Empty<(string, string)>()],
                Hint = RootOnlyHint(ctx) },
            MappingField("mapping", "HwEd_MappedDevice", await MappingsAsync(ctx, "usb"), usb.Get("mapping"), Mode("mapped")),
            new() { Key = "device", LabelKey = "HwEd_UsbDeviceId", Kind = FormFieldKind.Choice, Required = true, VisibleWhen = Mode("device"),
                Choices = [.. devices, .. mode == "device" && devices.All(d => d.Item1 != NormalizeUsbId(host))
                    ? [(NormalizeUsbId(host), NormalizeUsbId(host))]
                    : Array.Empty<(string, string)>()],
                Initial = mode == "device" ? NormalizeUsbId(host) : "" },
            new() { Key = "port", LabelKey = "HwEd_UsbPortPath", Initial = mode == "port" ? host : "", Required = true,
                Hint = UiText.T("HwEd_UsbPortHint"), VisibleWhen = Mode("port"),
                Check = port => UsbPort().IsMatch(port) ? null : UiText.T("HwEd_UsbPortInvalid") }
        };
        if (max == MaxUsbOld)
            fields.Add(new FormField { Key = "usb3", LabelKey = "HwEd_Usb3", Kind = FormFieldKind.Bool,
                Initial = key is null || usb.IsOn("usb3") ? "1" : "0" });
        return new HardwareEdit
        {
            Title = key is null ? UiText.T("HwAdd_Usb") : UiText.T("Hw_Usb", key),
            Fields = fields,
            Validate = _ => target is null ? UiText.T("HwEd_NoFreeSlot", "usb") : null,
            Build = values => One(target!, FormatUsb(values, max == MaxUsbOld))
        };
    }

    /// <summary>다른 계정에는 고를 수 없는 방식을 빼고 까닭을 알린다.</summary>
    private static string? RootOnlyHint(HardwareContext ctx) => ctx.Api.IsRoot ? null : UiText.T("Gs_RawDeviceRoot");

    /// <summary>꽂혀 있는 장치 — 허브는 뺀다.</summary>
    internal static List<(string Value, string Label)> UsbChoices(IEnumerable<IReadOnlyDictionary<string, string>> devices)
    {
        return devices.Where(d => FormHelpers.Value(d, "usbpath").Length > 0 && FormHelpers.Value(d, "prodid").Length > 0
                                  && FormHelpers.Value(d, "class") != "9")
            .Select(UsbChoice).ToList();
    }

    private static (string, string) UsbChoice(IReadOnlyDictionary<string, string> d)
    {
        var id = NormalizeUsbId($"{FormHelpers.Value(d, "vendid")}:{FormHelpers.Value(d, "prodid")}");
        var name = $"{FormHelpers.Value(d, "manufacturer")} {FormHelpers.Value(d, "product")}".Trim();
        return (id, name.Length > 0 ? $"{id} - {name}" : id);
    }

    private static string NormalizeUsbId(string value)
    {
        var m = UsbId().Match(value);
        return m.Success ? $"{m.Groups[2].Value}:{m.Groups[4].Value}".ToLowerInvariant() : value;
    }

    /// <summary>고른 연결 방식의 칸만 보인다.</summary>
    private static Func<IReadOnlyDictionary<string, string>, bool> Mode(string mode)
    {
        return values => V(values, "mode") == mode;
    }

    internal static string FormatUsb(IReadOnlyDictionary<string, string> values, bool allowUsb3)
    {
        var value = V(values, "mode") switch
        {
            "mapped" => $"mapping={V(values, "mapping")}",
            "device" => $"host={NormalizeUsbId(V(values, "device"))}",
            "port" => $"host={V(values, "port")}",
            _ => "spice"
        };
        return allowUsb3 && V(values, "usb3") == "1" ? value + ",usb3=1" : value;
    }
}
