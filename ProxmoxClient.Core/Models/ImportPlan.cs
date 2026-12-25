using System.Globalization;
using System.Text.Json;
using ProxmoxClient.Core.Api;

namespace ProxmoxClient.Core.Models;

/// <summary>
///     가져올 게스트의 정보(GET .../import-metadata) — 새 VM 설정(create-args), 디스크(버스 → 원본), 네트워크
///     카드(net0 → MAC·모델), 알려진 문제(warnings).
/// </summary>
public sealed record ImportMetadata(
    IReadOnlyDictionary<string, string> CreateArgs,
    IReadOnlyDictionary<string, ImportDisk> Disks,
    IReadOnlyDictionary<string, ImportNic> Nets,
    IReadOnlyList<ImportWarning> Warnings)
{
    internal static ImportMetadata Parse(JsonElement data)
    {
        return new ImportMetadata(
            data.Fields("create-args").ToDictionary(p => p.Name, p => ProxmoxApiClient.ToText(p.Value), StringComparer.Ordinal),
            data.Fields("disks").Select(p => (p.Name, Disk: Disk(p.Value))).Where(d => d.Disk is not null)
                .ToDictionary(d => d.Name, d => d.Disk!, StringComparer.Ordinal),
            data.Fields("net").ToDictionary(p => p.Name, p => new ImportNic(p.Value.Text("macaddr"), p.Value.Text("model")), StringComparer.Ordinal),
            data.Items("warnings").Select(w => new ImportWarning(w.Text("type"), w.Text("key"), w.Text("value"))).ToList());
    }

    /// <summary>{volid, size} 또는 볼륨 글자(API 설명서의 모양). 그 밖의 값(옮길 수 없는 efidisk0 = 1)은 없는 것으로 본다.</summary>
    private static ImportDisk? Disk(JsonElement value)
    {
        var volume = value.ValueKind == JsonValueKind.String ? value.GetString()! : value.Text("volid");
        return volume.Length == 0 ? null
            : new ImportDisk(volume, long.TryParse(value.Text("size"), NumberStyles.None, CultureInfo.InvariantCulture, out var size) ? size : null);
    }
}

/// <summary>가져올 디스크 — 원본 볼륨과 크기(서버가 모르면 null).</summary>
public sealed record ImportDisk(string Volume, long? Size);

/// <summary>가져올 네트워크 카드 — 원래 MAC 과 모델(없으면 빈 글).</summary>
public sealed record ImportNic(string MacAddress, string Model);

/// <summary>알려진 문제 — 종류(efi-state-lost …)와 관련 설정(없으면 빈 글).</summary>
public sealed record ImportWarning(string Type, string Key, string Value);

/// <summary>
///     가져오기 정보로 새 VM 만들기 요청을 짠다(웹 UI 가져오기 마법사와 같은 규칙) — 디스크는 대상 저장소에
///     "저장소:0,import-from=원본" 으로 새로 만들며 복사하고, 네트워크 카드는 고른 브리지에 원래 MAC 으로 붙인다.
///     UEFI(ovmf) 게스트는 EFI 변수를 옮길 수 없어 빈 EFI 디스크를 새로 만든다. CPU 종류는 원본에서 알 수 없어 웹 UI 의 기본값을 쓴다.
/// </summary>
public static class ImportPlan
{
    /// <summary>모델을 알 수 없는 네트워크 카드 — ESXi 기본 장치와 같은 vmxnet3.</summary>
    private const string DefaultNicModel = "vmxnet3";

    /// <summary>적지 않으면 서버가 kvm64 로 만드는데, RHEL 9 계열은 그 CPU 로 켜지지 않는다.</summary>
    private const string DefaultCpu = "x86-64-v2-AES";

    /// <param name="format">디스크 형식 — 적지 않으면 원본 형식(vmdk)을 따라가 스냅숏을 찍을 수 없다. 형식이 하나뿐인 저장소면 빈 글.</param>
    public static Dictionary<string, string> BuildCreateForm(ImportMetadata meta, int vmid, string name,
        string targetStorage, string bridge, string format = "")
    {
        var suffix = format.Length > 0 ? $",format={format}" : string.Empty;
        var form = new Dictionary<string, string>(meta.CreateArgs, StringComparer.Ordinal)
        {
            ["vmid"] = vmid.ToString(CultureInfo.InvariantCulture)
        };
        if (!string.IsNullOrWhiteSpace(name)) form["name"] = name.Trim();
        form.TryAdd("cpu", DefaultCpu);

        foreach (var (key, disk) in meta.Disks)
            form[key] = $"{targetStorage}:0,import-from={disk.Volume}{suffix}";

        if (form.TryGetValue("bios", out var bios) && bios == "ovmf" && !form.ContainsKey("efidisk0"))
            form["efidisk0"] = $"{targetStorage}:1,efitype=4m{suffix}";

        foreach (var (key, nic) in meta.Nets)
        {
            var model = nic.Model.Length == 0 ? DefaultNicModel : nic.Model;
            var device = nic.MacAddress.Length == 0 ? model : $"{model}={nic.MacAddress}";
            form[key] = $"{device},bridge={bridge}";
        }

        return form;
    }
}
