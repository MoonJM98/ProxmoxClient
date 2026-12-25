using ProxmoxClient.Core.Api;
using ProxmoxClient.Core.Models;
using static ProxmoxClient.Presentation.Shared.FormHelpers;

namespace ProxmoxClient.Presentation.Datacenter;

/// <summary>
///     PCI 매핑을 노드의 실제 장치와 견준 결과. 장치 ID·하위 장치 ID·IOMMU 그룹이 하나라도 빠지거나 다르면 서버는
///     저장은 받아 두고 게스트를 켤 때 거절한다 — 빠진 값은 채우고, 그래도 맞지 않는 것은 저장하기 전에 알린다.
/// </summary>
/// <param name="Map">빠진 값을 채운 줄들.</param>
/// <param name="Wrong">실제와 맞지 않는 것 — 이대로면 게스트가 켜지지 않는다.</param>
/// <param name="Unknown">노드가 꺼져 있는 등 확인하지 못한 것.</param>
internal sealed record PciMapCheck(string Map, IReadOnlyList<string> Wrong, IReadOnlyList<string> Unknown)
{
    /// <param name="before">고치기 전의 줄들 — 그대로 둔 줄은 확인하지 못해도 알리지 않는다.</param>
    public static async Task<PciMapCheck> RunAsync(ProxmoxApiClient api, string map, string before, bool mdev)
    {
        List<string> lines = [], wrong = [], unknown = [];
        foreach (var line in Lines(map))
        {
            var item = PropertyString.Parse(line);
            var (node, path) = (item.Get("node"), item.Get("path"));
            try
            {
                // 노드나 경로를 빠뜨린 줄은 서버가 형식 오류로 알린다
                if (node.Length > 0 && path.Length > 0)
                    item = Complete(item, await api.Guests.HostDevicesAsync(node, "pci", allClasses: true), mdev, wrong);
            }
            catch (ProxmoxApiException ex)
            {
                if (!Lines(before).Contains(line)) unknown.Add(UiText.T("Dc2_PciUnknown", node, ex.Message));
            }

            lines.Add(item.ToString());
        }

        return new PciMapCheck(string.Join('\n', lines), wrong, unknown);
    }

    private static string[] Lines(string map)
    {
        return map.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
    }

    /// <summary>빠진 값을 채우고, 적힌 값이 실제와 다르면 <paramref name="wrong" /> 에 적는다.</summary>
    internal static PropertyString Complete(PropertyString item, IReadOnlyList<IReadOnlyDictionary<string, string>> devices,
        bool mdev, List<string> wrong)
    {
        var path = item.Get("path");
        var place = $"{item.Get("node")} {path}";
        // 여러 장치면 첫 장치, 기능 번호가 없으면(장치 전체) 첫 기능의 값을 쓴다
        var first = path.Split(';')[0];
        if (first.Count(c => c == ':') == 1) first = "0000:" + first;
        if (!first.Contains('.')) first += ".0";
        var device = devices.FirstOrDefault(d => Value(d, "id").Equals(first, StringComparison.OrdinalIgnoreCase));
        if (device is null)
        {
            wrong.Add(UiText.T("Dc2_PciMissing", place));
            return item;
        }

        foreach (var (key, labelKey, actual) in new[]
                 {
                     ("id", "Dc2_PciId", Pair(device, "vendor", "device")),
                     ("subsystem-id", "Dc2_PciSubsystem", Pair(device, "subsystem_vendor", "subsystem_device")),
                     ("iommugroup", "Dc2_PciIommu", Value(device, "iommugroup") is "-1" ? "" : Value(device, "iommugroup"))
                 })
        {
            var written = item.Get(key);
            if (written.Length == 0) item = item.With(key, actual);
            else if (!written.Equals(actual, StringComparison.OrdinalIgnoreCase))
                wrong.Add(UiText.T("Dc2_PciDiffers", place, UiText.T(labelKey), written, actual.Length > 0 ? actual : "-"));
        }

        if (mdev != (Value(device, "mdev") == "1")) wrong.Add(UiText.T(mdev ? "Dc2_PciNoMdev" : "Dc2_PciNeedsMdev", place));
        return item;
    }

    /// <summary>"0x10de" · "0x1c82" → "10de:1c82". 둘 중 하나라도 없으면 빈 값.</summary>
    private static string Pair(IReadOnlyDictionary<string, string> device, string vendorKey, string deviceKey)
    {
        var (vendor, model) = (Hex(vendorKey), Hex(deviceKey));
        return vendor.Length > 0 && model.Length > 0 ? $"{vendor}:{model}" : string.Empty;

        string Hex(string key) => Value(device, key).Replace("0x", string.Empty, StringComparison.OrdinalIgnoreCase);
    }
}
