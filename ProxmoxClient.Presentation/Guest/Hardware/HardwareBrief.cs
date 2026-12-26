using System.Globalization;
using ProxmoxClient.Core.Models;
using ProxmoxClient.Presentation.Shared;

namespace ProxmoxClient.Presentation.Guest.Hardware;

/// <summary>
///     휴대폰 하드웨어 목록의 한 줄 — 서버 글에서 크기·저장소·브리지처럼 알아볼 것만 풀어 적는다. 모르는 꼴이면
///     null(원문을 보인다). WPF 는 보지 않는다.
/// </summary>
internal static class HardwareBrief
{
    public static string? Of(HardwareRow row, IReadOnlyDictionary<string, string> config)
    {
        var raw = config.GetValueOrDefault(row.Key, string.Empty);
        return row.Item switch
        {
            HardwareItem.Memory => Join(Memory("memory"),
                HardwareRender.Long(config, "balloon", 0) > 0 ? UiText.T("Hw_BriefMinimum", Memory("balloon")) : null),
            HardwareItem.Swap => Memory("swap"),
            HardwareItem.Processors => Join(UiText.T("Hw_BriefProcessors",
                HardwareRender.Long(config, "sockets", 1) * HardwareRender.Long(config, "cores", 1),
                HardwareRender.Long(config, "sockets", 1)), CpuLimit()),
            HardwareItem.Cores => Join(raw.Length > 0 ? raw : UiText.T("Ct_Unlimited"), CpuLimit()),
            HardwareItem.RootFs or HardwareItem.MountPoint => Volume(raw, "volume"),
            HardwareItem.Disk or HardwareItem.CloudInit or HardwareItem.Efi or HardwareItem.Tpm => Volume(raw, "file"),
            HardwareItem.Cdrom => Disc(raw),
            HardwareItem.Network => Network(raw),
            _ => null
        };

        string Memory(string key) => TableFormats.BytesText(HardwareRender.Long(config, key, 512) * 1024.0 * 1024);

        string? CpuLimit() => config.GetValueOrDefault("cpulimit") is { } limit and not "0" ? $"{UiText.T("HwEd_CpuLimit")} {limit}" : null;
    }

    /// <summary>크기 · 저장소[ · 마운트 경로] — 호스트의 경로를 그대로 붙인 것은 줄일 것이 없다.</summary>
    private static string? Volume(string raw, string defaultKey)
    {
        var drive = PropertyString.Parse(raw, defaultKey);
        var volume = drive.Get(defaultKey);
        return !volume.StartsWith('/') && volume.IndexOf(':') is > 0 and var colon && Size(drive["size"]) is { } size
            ? Join(size, volume[..colon], drive["mp"])
            : null;
    }

    /// <summary>설정의 크기("32G" · "528K") → "32 GiB".</summary>
    private static string? Size(string? size)
    {
        var unit = size is { Length: > 1 } ? "KMGT".IndexOf(size[^1]) : -1;
        return unit >= 0 && double.TryParse(size![..^1], CultureInfo.InvariantCulture, out var value)
            ? TableFormats.BytesText(value * Math.Pow(1024, unit + 1))
            : null;
    }

    private static string? Disc(string raw)
    {
        var file = PropertyString.Parse(raw, "file").Get("file");
        return file switch
        {
            "none" => UiText.T("HwEd_CdNone"),
            "cdrom" => UiText.T("HwEd_CdPhysical"),
            _ => TableFormats.VolumeName(file) is var name && name != file ? name : null
        };
    }

    /// <summary>브리지 · VLAN · MAC — 첫 항목이 "모델=MAC" 이다.</summary>
    private static string? Network(string raw)
    {
        var net = PropertyString.Parse(raw);
        return net["bridge"] is { } bridge && net.Items[0].Value is var mac && mac.Contains(':')
            ? Join(bridge, net["tag"] is { } tag ? $"VLAN {tag}" : null, mac, net.IsOn("link_down") ? UiText.T("Main2_Lost") : null)
            : null;
    }

    private static string Join(params string?[] parts) => string.Join(" · ", parts.Where(part => !string.IsNullOrEmpty(part)));
}
