using System.Globalization;
using ProxmoxClient.Presentation.Shared;
using ProxmoxClient.Core.Models;

namespace ProxmoxClient.Presentation.Guest.Hardware;

/// <summary>
///     VM 디스크 편집기 — 하드 디스크(새로·편집·미사용 연결·가져오기), CD/DVD, EFI, TPM, CloudInit 드라이브.
///     값 형식은 웹 UI(HDEdit·CDEdit·HDEfi·HDTPM·CIDriveEdit)와 같다.
/// </summary>
internal static class DiskEditors
{
    private const string DefaultSizeGib = "32";
    private static readonly string[] DiskBuses = ["ide", "sata", "scsi", "virtio"];
    private static readonly string[] CdBuses = ["ide", "sata", "scsi"];

    private static string V(IReadOnlyDictionary<string, string> values, string key)
    {
        return values.TryGetValue(key, out var v) ? v.Trim() : string.Empty;
    }

    /// <summary>새 볼륨을 담을 저장소 — 웹 UI 처럼 첫 저장소를 골라 둔다.</summary>
    private static FormField StorageField(string labelKey, IReadOnlyList<StorageInfo> storages, string? hint = null)
    {
        var choices = PlaceChoices.ForNewVolume(storages);
        return new FormField
        {
            Key = "storage", LabelKey = labelKey, Kind = FormFieldKind.Choice, Choices = choices,
            Initial = choices.FirstOrDefault().Value ?? string.Empty, Required = true,
            Hint = PlaceChoices.NewVolumeHint(storages, hint)
        };
    }

    private static FormField SlotField(HardwareContext ctx, IEnumerable<string> buses, string preferred)
    {
        var slots = DiskOptions.FreeSlots(ctx, buses);
        var initial = slots.Any(s => s.Value == preferred) ? preferred
            : slots.FirstOrDefault(s => s.Value.StartsWith(DiskOptions.BusOf(preferred), StringComparison.Ordinal))
                .Value ?? slots.FirstOrDefault().Value ?? string.Empty;
        return new FormField
        {
            Key = "slot", LabelKey = "HwEd_BusDevice", Kind = FormFieldKind.Choice, Choices = slots, Initial = initial,
            Required = true, Hint = UiText.T("HwEd_ScsiControllerIs", HardwareRender.ScsiHw(ctx.Get("scsihw")))
        };
    }

    /// <summary>디스크 형식 — 고른 저장소가 받는 것만. 옮길 때는 지금 형식(<paramref name="current" />)을 먼저 둔다.</summary>
    internal static FormField FormatField(IReadOnlyList<StorageInfo> storages, string? current = null)
    {
        return new FormField
        {
            Key = "format", LabelKey = "HwEd_Format", Kind = FormFieldKind.Choice, Advanced = current is null,
            VisibleWhen = values => !IsExistingOnly(storages, values),
            ChoicesFrom = new ChoiceSource("storage",
                id => Task.FromResult(storages.First(s => s.Id == id).FormatChoices(current)))
        };
    }

    private static string FormatToSend(IReadOnlyList<StorageInfo> storages, IReadOnlyDictionary<string, string> values)
    {
        return storages.First(s => s.Id == V(values, "storage")).FormatToSend(V(values, "format"));
    }

    private static bool IsExistingOnly(IReadOnlyList<StorageInfo> storages, IReadOnlyDictionary<string, string> values)
    {
        return storages.Any(s => s.IsExistingOnly && s.Id == V(values, "storage"));
    }

    // ------------------------------------------------------------ 하드 디스크

    /// <summary>
    ///     새 하드 디스크 — 저장소:크기(GiB), 예: scsi1=local-lvm:32,iothread=on
    ///     새 볼륨을 만들지 못하는 저장소(iSCSI)를 고르면 크기 대신 그 저장소에 있는 볼륨을 고른다.
    /// </summary>
    public static async Task<HardwareEdit> CreateDiskAsync(HardwareContext ctx)
    {
        var storages = await ctx.StoragesAsync("images");
        var existing = storages.Where(s => s.IsExistingOnly).ToList();
        var preferredBus = DiskOptions.PreferredBus(ctx);
        return new HardwareEdit
        {
            Title = UiText.T("HwAdd_HardDisk"),
            Background = true,
            Fields =
            [
                SlotField(ctx, DiskBuses, $"{preferredBus}0"),
                new FormField
                {
                    Key = "storage", LabelKey = "Table_Storage", Kind = FormFieldKind.Choice, Required = true,
                    Choices = PlaceChoices.Of(storages), Initial = storages.Except(existing).FirstOrDefault()?.Id ?? string.Empty
                },
                new FormField
                {
                    Key = "size", LabelKey = "HwEd_DiskSizeGib", Initial = DefaultSizeGib, Required = true,
                    Check = size => ValidSize(size) ? null : UiText.T("HwEd_DiskSizeRange"),
                    VisibleWhen = values => !IsExistingOnly(storages, values)
                },
                .. existing.Count > 0 ? [ExistingVolumeField(ctx, existing)] : Array.Empty<FormField>(),
                FormatField(storages),
                .. DiskOptions.Fields(PropertyString.Empty, preferredBus, isCreate: true, ctx.Get("scsihw"))
            ],
            Build = values =>
            {
                var slot = V(values, "slot");
                var file = IsExistingOnly(storages, values) ? V(values, "volume") : $"{V(values, "storage")}:{V(values, "size")}";
                var drive = PropertyString.Parse(file, "file").With("format", FormatToSend(storages, values));
                return One(slot, DiskOptions.Apply(drive, values, DiskOptions.BusOf(slot)).Format("file"));
            }
        };
    }

    private static FormField ExistingVolumeField(HardwareContext ctx, IReadOnlyList<StorageInfo> storages)
    {
        return new FormField
        {
            Key = "volume", LabelKey = "Gs_ExistingVolume", Kind = FormFieldKind.Choice, Required = true,
            Hint = UiText.T("Gs_ExistingVolumeHint"), VisibleWhen = values => IsExistingOnly(storages, values),
            ChoicesFrom = new ChoiceSource("storage", async id => storages.All(s => s.Id != id) ? []
                : (await ctx.Api.GetStorageContentAsync(ctx.Guest.Node, id, "images"))
                    .Select(f => (f.Volid, $"{f.Volid} · {TableFormats.BytesText(f.SizeBytes)}")).ToList(), PickFirst: false)
        };
    }

    internal static readonly NumberRange SizeGib = new(0.001, 131072, Decimals: true);

    private static bool ValidSize(string text)
    {
        // 소수점만 — 값이 "저장소:크기" 로 그대로 가므로 1e3 같은 지수 표기는 막는다
        return Tabs.GuestInputChecks.TryParseGiB(text, out var gib) && gib is >= 0.001m and <= 131072m;
    }

    /// <summary>기존 디스크 편집 — 볼륨·크기 등 원래 키는 그대로 두고 옵션만 바꾼다.</summary>
    public static HardwareEdit EditDisk(HardwareContext ctx, string key)
    {
        var drive = PropertyString.Parse(ctx.Get(key), "file");
        var bus = DiskOptions.BusOf(key);
        return new HardwareEdit
        {
            Title = UiText.T("HwEd_EditDisk", key, drive.Get("file")),
            Background = true,
            Fields = DiskOptions.Fields(drive, bus, isCreate: false, ctx.Get("scsihw")),
            Build = values => One(key, DiskOptions.Apply(drive, values, bus).Format("file"))
        };
    }

    /// <summary>
    ///     미사용 디스크 연결 — 새 자리에 그 볼륨을 붙인다. 서버가 unusedN 항목을 알아서 정리하므로
    ///     unusedN 을 지우지 않는다(지우면 디스크 이미지가 삭제된다).
    /// </summary>
    public static HardwareEdit AttachUnused(HardwareContext ctx, string unusedKey)
    {
        var volume = ctx.Get(unusedKey);
        var preferredBus = DiskOptions.PreferredBus(ctx);
        return new HardwareEdit
        {
            Title = UiText.T("HwEd_AttachUnused", volume),
            Background = true,
            Fields =
            [
                SlotField(ctx, DiskBuses, $"{preferredBus}0"),
                .. DiskOptions.Fields(PropertyString.Empty, preferredBus, isCreate: true, ctx.Get("scsihw"))
            ],
            Build = values =>
            {
                var slot = V(values, "slot");
                var drive = PropertyString.Parse(volume, "file");
                return One(slot, DiskOptions.Apply(drive, values, DiskOptions.BusOf(slot)).Format("file"));
            }
        };
    }

    /// <summary>디스크 가져오기(PVE 9) — 가져오기 저장소의 이미지를 대상 저장소로 복사해 붙인다. 예: sata1=local-lvm:0,import-from=…</summary>
    public static async Task<HardwareEdit> ImportDiskAsync(HardwareContext ctx)
    {
        var targets = await ctx.StoragesAsync("images");
        var images = new List<(string, string)>();
        foreach (var storage in await ctx.StoragesAsync("import"))
            images.AddRange((await ctx.Api.GetStorageContentAsync(ctx.Guest.Node, storage.Id, "import"))
                .Where(f => f.Format is "qcow2" or "vmdk" or "raw").Select(f => (f.Volid, f.Volid)));
        var preferredBus = DiskOptions.PreferredBus(ctx);
        return new HardwareEdit
        {
            Title = UiText.T("HwAdd_ImportDisk"),
            Background = true,
            Fields =
            [
                SlotField(ctx, DiskBuses, $"{preferredBus}0"),
                new FormField { Key = "source", LabelKey = "HwEd_ImportImage", Kind = FormFieldKind.Choice,
                    Choices = images, Required = true, Hint = images.Count == 0 ? UiText.T("HwEd_NoImportImages") : null },
                StorageField("HwEd_TargetStorage", targets),
                FormatField(targets),
                .. DiskOptions.Fields(PropertyString.Empty, preferredBus, isCreate: true, ctx.Get("scsihw"))
            ],
            Build = values =>
            {
                var slot = V(values, "slot");
                var drive = PropertyString.Parse($"{V(values, "storage")}:0", "file")
                    .With("import-from", V(values, "source"))
                    .With("format", FormatToSend(targets, values));
                return One(slot, DiskOptions.Apply(drive, values, DiskOptions.BusOf(slot)).Format("file"));
            }
        };
    }

    // ------------------------------------------------------------ CD/DVD

    /// <summary>
    ///     CD/DVD — ISO 이미지 / 실제 드라이브 / 미디어 없음. 새로 만들면 ide2(비었으면)에. 빈 드라이브를 여는 것은 넣기 위해서라
    ///     ISO 를 고르는 것부터 보인다.
    ///     편집할 때 media 외의 원래 키(size 등)는 뒤에 그대로 둔다. 예: ide2=local:iso/debian.iso,media=cdrom
    /// </summary>
    public static async Task<HardwareEdit> CdromAsync(HardwareContext ctx, string? key)
    {
        var isos = await ctx.IsoChoicesAsync();
        var drive = key is null ? PropertyString.Empty : PropertyString.Parse(ctx.Get(key), "file");
        var file = drive.Get("file");
        var iso = file is "cdrom" or "none" ? string.Empty : file;
        var fields = new List<FormField>();
        if (key is null) fields.Add(SlotField(ctx, CdBuses, "ide2"));
        fields.Add(new FormField
        {
            Key = "media", LabelKey = "HwEd_CdMedia", Kind = FormFieldKind.Choice, Initial = file == "cdrom" ? "cdrom" : "iso",
            Choices = [("iso", "HwEd_CdIso"), ("cdrom", "HwEd_CdPhysical"), ("none", "HwEd_CdNone")]
        });
        fields.Add(new FormField
        {
            Key = "iso", LabelKey = "DeviceTable_Iso", Kind = FormFieldKind.Choice, Required = true,
            Choices = [.. isos, .. iso.Length > 0 && isos.All(i => i.Value != iso) ? [(iso, iso)] : Array.Empty<(string, string)>()],
            Initial = iso, VisibleWhen = values => V(values, "media") == "iso"
        });
        return new HardwareEdit
        {
            Title = key is null ? UiText.T("HwAdd_Cdrom") : UiText.T("Hw_Cdrom", key),
            Background = true,
            Fields = fields,
            Build = values =>
            {
                var target = key ?? V(values, "slot");
                var source = V(values, "media") switch { "cdrom" => "cdrom", "none" => "none", _ => V(values, "iso") };
                var rest = drive.Items.Where(kv => kv.Key is not ("file" or "media"));
                var value = PropertyString.Parse($"{source},media=cdrom", "file")
                    .With(rest.Select(kv => new KeyValuePair<string, string?>(kv.Key, kv.Value)));
                return One(target, value.Format("file"));
            }
        };
    }

    // ------------------------------------------------------------ EFI · TPM · CloudInit

    /// <summary>EFI 디스크 — efidisk0=저장소:1,efitype=4m,pre-enrolled-keys=1[,format=…] (크기 1 은 서버가 정한다).</summary>
    public static async Task<HardwareEdit> EfiAsync(HardwareContext ctx)
    {
        var storages = await ctx.StoragesAsync("images");
        return new HardwareEdit
        {
            Title = UiText.T("HwAdd_Efi"),
            Background = true,
            Fields =
            [
                StorageField("HwEd_EfiStorage", storages,
                    ctx.Get("bios") == "ovmf" ? null : UiText.T("HwEd_EfiNeedsOvmf")),
                FormatField(storages),
                new FormField { Key = "keys", LabelKey = "HwEd_PreEnroll", Kind = FormFieldKind.Bool, Initial = "1",
                    Hint = UiText.T("HwEd_PreEnrollHint") }
            ],
            Build = values => One("efidisk0", PropertyString.Parse($"{V(values, "storage")}:1", "file").With("efitype", "4m")
                .With("pre-enrolled-keys", V(values, "keys") == "1" ? "1" : null)
                .With("format", FormatToSend(storages, values)).Format("file"))
        };
    }

    /// <summary>TPM 상태 — tpmstate0=저장소:1,version=v2.0 (버전은 늘 보낸다).</summary>
    public static async Task<HardwareEdit> TpmAsync(HardwareContext ctx)
    {
        var storages = await ctx.StoragesAsync("images");
        return new HardwareEdit
        {
            Title = UiText.T("HwAdd_Tpm"),
            Fields =
            [
                StorageField("HwEd_TpmStorage", storages),
                new FormField { Key = "version", LabelKey = "HwEd_TpmVersion", Kind = FormFieldKind.Choice,
                    Choices = [("v2.0", "v2.0"), ("v1.2", "v1.2")], Initial = "v2.0" }
            ],
            Build = values => One("tpmstate0", $"{V(values, "storage")}:1,version={V(values, "version")}")
        };
    }

    /// <summary>CloudInit 드라이브 — ide2(비었으면)=저장소:cloudinit[,format=qcow2].</summary>
    public static async Task<HardwareEdit> CloudInitAsync(HardwareContext ctx)
    {
        var storages = await ctx.StoragesAsync("images");
        return new HardwareEdit
        {
            Title = UiText.T("HwAdd_CloudInit"),
            Fields =
            [
                SlotField(ctx, CdBuses, "ide2"),
                StorageField("Table_Storage", storages),
                FormatField(storages)
            ],
            Build = values => One(V(values, "slot"), PropertyString.Parse($"{V(values, "storage")}:cloudinit", "file")
                .With("format", FormatToSend(storages, values)).Format("file"))
        };
    }

    private static IReadOnlyDictionary<string, string> One(string key, string value)
    {
        return new Dictionary<string, string>(StringComparer.Ordinal) { [key] = value };
    }
}
