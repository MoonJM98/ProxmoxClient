using System.Globalization;
using ProxmoxClient.Core.Api;
using ProxmoxClient.Core.Api.Versioning;
using ProxmoxClient.Core.Models;
using ProxmoxClient.Presentation.Guest;
using ProxmoxClient.Presentation.Guest.Hardware;
using ProxmoxClient.Presentation.Shared;
using static ProxmoxClient.Presentation.Shared.ActionHelpers;
using static ProxmoxClient.Presentation.Shared.FormHelpers;

namespace ProxmoxClient.Presentation.Storage;

/// <summary>
///     게스트 가져오기(웹 UI 의 Import, 8.1+) — ESXi 저장소의 VM(.vmx)이나 OVA 를 골라 새 VM 으로 만든다. 서버가 읽어 준
///     설정으로 VM 을 만들고, 디스크는 고른 저장소로 복사하며, 네트워크 카드는 고른 브리지에 원래 MAC 으로 붙인다.
/// </summary>
internal static class ImportGuestAction
{
    private const string NeedsExtracting = "ova-needs-extracting";

    private static readonly string[] GuestExtensions = [".vmx", ".ova", ".ovf"];

    public static TableAction Create(ProxmoxApiClient api, string node, string storage)
    {
        return new TableAction
        {
            LabelKey = "Import_Action", IconKey = "IconDownload", NeedsSelection = true, IsDefault = true,
            Requires = new ApiFeature(() => api.Supports(new PveApiVersion(8, 1))),
            // 디스크 이미지(.vmdk 등)는 게스트가 아니다
            AppliesTo = row => GuestExtensions.Any(e => Value(row, "volid").EndsWith(e, StringComparison.OrdinalIgnoreCase)),
            BlockedKey = "Import_NotGuest",
            Run = (row, owner) => RunAsync(api, node, storage, row!["volid"], owner)
        };
    }

    private static async Task<string?> RunAsync(ProxmoxApiClient api, string node, string storage, string volume,
        object? owner)
    {
        var meta = await api.GetImportMetadataAsync(node, storage, volume);
        var nextId = await api.GetNextVmIdAsync() ?? 100;
        var storages = (await StorageInfo.LoadAsync(api, node, "images")).Where(s => !s.IsExistingOnly).ToList();
        var bridges = await BridgeChoices.LoadAsync(api, node);
        if (storages.Count == 0) throw new InvalidOperationException(UiText.T("Import_NoStorage", node));
        if (bridges.Count == 0) throw new InvalidOperationException(UiText.T("Import_NoBridge", node));

        var fields = new List<FormField>
        {
            new() { Key = "vmid", LabelKey = "Table_Id", Required = true, Trim = true, Number = NumberRange.VmId,
                Initial = nextId.ToString(CultureInfo.InvariantCulture) },
            new() { Key = "name", LabelKey = "Table_Name", Trim = true,
                Initial = meta.CreateArgs.TryGetValue("name", out var name) ? name : string.Empty },
            new() { Key = "storage", LabelKey = "Import_TargetStorage", Kind = FormFieldKind.Choice,
                Choices = PlaceChoices.Of(storages), Initial = storages[0].Id, Required = true,
                Hint = UiText.T("Import_Disks", meta.Disks.Count == 0 ? "-" : string.Join("\n", meta.Disks
                    .OrderBy(d => d.Key, StringComparer.Ordinal).Select(d => $"{d.Key}: {Describe(d.Value)}"))) },
            new() { Key = "bridge", LabelKey = "Import_Bridge", Kind = FormFieldKind.Choice, Choices = bridges,
                Initial = bridges[0].Value, Required = true,
                Hint = UiText.T("Import_Nics", meta.Nets.Count) }
        };
        if (meta.Warnings.Any(w => w.Type == NeedsExtracting))
        {
            // 서버는 원본 저장소에서 풀려고 하는데, 디스크 이미지를 담지 않는 저장소면 시작도 못 한다
            var places = storages.Where(s => s.IsFileBased).ToList();
            if (places.Count == 0) throw new InvalidOperationException(UiText.T("Bk_ImportNoWorkingStorage", node));

            fields.Add(new FormField
            {
                Key = "import-working-storage", LabelKey = "Bk_ImportWorkingStorage", Kind = FormFieldKind.Choice, Required = true,
                Choices = PlaceChoices.Of(places), Initial = places.Any(s => s.Id == storage) ? storage : string.Empty,
                Hint = UiText.T("Bk_ImportWorkingStorageHint")
            });
        }

        if (meta.Warnings.Count > 0)
            fields.Insert(0, new FormField
            {
                Key = "warnings", Kind = FormFieldKind.Notice, LabelKey = "Bk_ImportWarnings",
                Hint = string.Join('\n', meta.Warnings.Select(Describe))
            });

        return await SubmitTaskAsync(api, owner, UiText.T("Import_Title", volume), fields, async values =>
            {
                var vmid = int.Parse(values["vmid"], CultureInfo.InvariantCulture);
                await NewGuestId.EnsureFreeAsync(api, vmid);
                var target = storages.First(s => s.Id == values["storage"]);
                var form = ImportPlan.BuildCreateForm(meta, vmid, values["name"], target.Id, values["bridge"], target.FormatToSend(""));
                if (values.TryGetValue("import-working-storage", out var place)) form["import-working-storage"] = place;
                return await api.Guests.CreateAsync(node, ResourceKind.Qemu, form);
            },
            "Import_Done", values => int.TryParse(values["vmid"], out var id) && id >= 100
                ? null
                : UiText.T("Import_BadVmid"));
    }

    private static string Describe(ImportDisk disk)
    {
        return disk.Size is { } size ? $"{disk.Volume} ({TableFormats.BytesText(size)})" : disk.Volume;
    }

    /// <summary>예: ide0: CD 이미지는 가져오지 않습니다… — 모르는 종류는 서버가 준 그대로.</summary>
    private static string Describe(ImportWarning warning)
    {
        var key = "Bk_ImportWarn_" + warning.Type;
        var text = UiText.T(key, warning.Value);
        if (text == key) text = $"{warning.Type} {warning.Value}".Trim();
        return warning.Key.Length > 0 ? $"{warning.Key}: {text}" : text;
    }
}
