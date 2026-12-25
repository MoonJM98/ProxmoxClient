using System.Globalization;
using ProxmoxClient.Core.Api;
using ProxmoxClient.Presentation.Guest.Hardware;
using ProxmoxClient.Presentation.Shared;
using static ProxmoxClient.Presentation.Shared.ActionHelpers;
using static ProxmoxClient.Presentation.Shared.FormHelpers;

namespace ProxmoxClient.Presentation.Storage;

/// <summary>빈 디스크 이미지 만들기 — 저장소에만 만들고 VM 에는 붙이지 않는다(하드웨어에서 기존 디스크로 붙인다).</summary>
internal static class AllocateDiskAction
{
    public static TableAction Create(ProxmoxApiClient api, string node, string storage)
    {
        return new TableAction
        {
            LabelKey = "AllocDisk_Action", IconKey = "IconPlus",
            Run = (_, owner) => SubmitAsync(owner, "AllocDisk_Action",
            [
                new FormField { Key = "vmid", LabelKey = "Table_Guest", Required = true, Trim = true,
                    Hint = UiText.T("AllocDisk_VmidHint"), Number = NumberRange.VmId },
                new FormField { Key = "filename", LabelKey = "AllocDisk_FileName", Required = true, Trim = true,
                    Hint = UiText.T("AllocDisk_FileNameHint") },
                new FormField { Key = "size", LabelKey = "HwEd_DiskSizeGib", Required = true, Initial = "32", Number = DiskEditors.SizeGib },
                new FormField { Key = "format", LabelKey = "StorageContent_Format", Kind = FormFieldKind.Choice,
                    Choices = [("", "StorageField_Default"), ("raw", "raw"), ("qcow2", "qcow2"), ("vmdk", "vmdk")] }
            ], async values =>
            {
                await api.Storage.AllocateDiskAsync(node, storage, int.Parse(values["vmid"],
                    CultureInfo.InvariantCulture), values["filename"], ServerSize(values["size"]), values["format"]);
                return string.Empty;
            }, "AllocDisk_Done", validate: values => int.TryParse(values["vmid"], out var id) && id >= 100
                ? null
                : UiText.T("Import_BadVmid"))
        };
    }

    /// <summary>서버는 정수에 단위를 붙인 크기만 받는다 — GiB 로 나누어떨어지지 않으면 MiB 로 올려 보낸다.</summary>
    private static string ServerSize(string gib)
    {
        var mib = (long)Math.Ceiling(double.Parse(gib, CultureInfo.InvariantCulture) * 1024);
        return mib % 1024 == 0 ? $"{mib / 1024}G" : $"{mib}M";
    }
}
