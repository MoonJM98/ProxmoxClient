using System.Globalization;
using ProxmoxClient.Core.Api;
using ProxmoxClient.Core.Api.Domains;
using ProxmoxClient.Presentation.Shared;
using static ProxmoxClient.Presentation.Shared.ActionHelpers;
using static ProxmoxClient.Presentation.Shared.FormHelpers;
using Row = System.Collections.Generic.IReadOnlyDictionary<string, string>;

namespace ProxmoxClient.Presentation.Node;

/// <summary>
///     노드 디스크 화면 — 웹 UI 처럼 디스크·LVM·LVM-Thin·디렉터리·ZFS 하위 탭.
///     디스크를 지우거나 저장소를 없애는 작업은 대상 이름을 직접 입력해야 실행된다.
/// </summary>
internal static class DiskTabs
{
    private static readonly IReadOnlyList<TableColumn> DiskColumns =
    [
        new() { Key = "_device", HeaderKey = "Table_Device", Width = 110, Full = disk => disk["devpath"] },
        new() { Key = "type", HeaderKey = "Table_Type", Width = 60, Format = DiskChoices.TypeName },
        new() { Key = "_usage", HeaderKey = "Table_Usage", Width = 90, Mobile = MobileColumn.Summary, Full = DiskChoices.Usage },
        new() { Key = "size", HeaderKey = "Table_Size", Width = 90, Format = TableFormats.Bytes, Mobile = MobileColumn.Summary },
        new() { Key = "gpt", HeaderKey = "Table_Gpt", Width = 50, Format = TableFormats.Flag },
        new() { Key = "model", HeaderKey = "Table_Model", Width = 0, Mobile = MobileColumn.Summary },
        new() { Key = "serial", HeaderKey = "Table_Serial", Width = 150 },
        new() { Key = "health", HeaderKey = "Table_State", Width = 80 },
        new()
        {
            Key = "_wear", HeaderKey = "Table_Wearout", Width = 70, Format = TableFormats.Percent, Mobile = MobileColumn.Summary,
            MobileText = disk => IsWornOut(disk) ? UiText.T("Nh_DiskWorn", TableFormats.Percent(disk["_wear"])) : ""
        }
    ];

    private static readonly IReadOnlyList<TableColumn> VolumeGroupColumns =
    [
        new() { Key = "name", HeaderKey = "Table_Name", Width = 0 },
        new() { Key = "size", HeaderKey = "Table_Size", Width = 100, Format = TableFormats.Bytes },
        new() { Key = "free", HeaderKey = "NodeDisks_Free", Width = 100, Format = TableFormats.Bytes },
        UsedShare("Nh_Allocated", "size") with { Width = 80, Format = share => TableFormats.Percent(share) }, // 다 나눠 준 것이 보통이라 막대·색은 두지 않는다
        new() { Key = "lvcount", HeaderKey = "Nh_VolumeCount", Width = 80, HideWhenEmpty = true },
        new() { Key = "_disks", HeaderKey = "Nh_PhysicalVolumes", Width = 200 }
    ];

    private static readonly IReadOnlyList<TableColumn> ThinPoolColumns =
    [
        new() { Key = "lv", HeaderKey = "Table_Name", Width = 0 },
        new() { Key = "vg", HeaderKey = "NodeDisks_VolumeGroup", Width = 110 },
        new() { Key = "lv_size", HeaderKey = "Table_Size", Width = 100, Format = TableFormats.Bytes },
        new() { Key = "used", HeaderKey = "NodeDisks_Used", Width = 100, Format = TableFormats.Bytes },
        UsedShare("Nh_Usage", "lv_size"),
        new() { Key = "metadata_size", HeaderKey = "NodeDisks_Metadata", Width = 100, Format = TableFormats.Bytes },
        new()
        {
            Key = "_metadata", HeaderKey = "Nh_MetadataUsage", Width = 130, Format = TableFormats.Percent, Mobile = MobileColumn.Summary,
            MobileText = pool => Value(pool, "_metadata") is { Length: > 0 } share ? UiText.T("Nh_MetadataOf", TableFormats.Percent(share)) : ""
        }
    ];

    private static readonly IReadOnlyList<TableColumn> DirectoryColumns =
    [
        new() { Key = "path", HeaderKey = "Table_Path", Width = 0 },
        new() { Key = "device", HeaderKey = "Table_Device", Width = 160 },
        new() { Key = "type", HeaderKey = "NodeDisks_FileSystem", Width = 90 },
        new() { Key = "options", HeaderKey = "NodeDisks_MountOptions", Width = 160 }
    ];

    private static readonly IReadOnlyList<TableColumn> ZfsColumns =
    [
        new() { Key = "name", HeaderKey = "Table_Name", Width = 0 },
        new() { Key = "size", HeaderKey = "Table_Size", Width = 100, Format = TableFormats.Bytes },
        new() { Key = "free", HeaderKey = "NodeDisks_Free", Width = 100, Format = TableFormats.Bytes },
        new() { Key = "alloc", HeaderKey = "NodeDisks_Used", Width = 100, Format = TableFormats.Bytes },
        UsedShare("Nh_Usage", "size"),
        new() { Key = "frag", HeaderKey = "NodeDisks_Fragmentation", Width = 70, Format = percent => percent.Length == 0 ? percent : percent + " %" },
        new() { Key = "dedup", HeaderKey = "NodeDisks_Dedup", Width = 70, Format = ratio => ratio.Length == 0 ? ratio : ratio + "×" },
        new() { Key = "health", HeaderKey = "Table_State", Width = 90, Format = ZfsPoolSpec.StateName }
    ];

    private static readonly IReadOnlyList<TableColumn> SmartColumns =
    [
        new() { Key = "id", HeaderKey = "Table_Id", Width = 50 },
        new() { Key = "name", HeaderKey = "Table_Name", Width = 0, Mobile = MobileColumn.Title },
        new() { Key = "value", HeaderKey = "NodeDisks_SmartValue", Width = 70, Mobile = MobileColumn.Summary },
        new() { Key = "worst", HeaderKey = "NodeDisks_SmartWorst", Width = 70 },
        new() { Key = "threshold", HeaderKey = "NodeDisks_SmartThreshold", Width = 70 },
        new() { Key = "raw", HeaderKey = "NodeDisks_SmartRaw", Width = 140, Mobile = MobileColumn.Summary },
        new() { Key = "fail", HeaderKey = "NodeDisks_SmartFail", Width = 80, Mobile = MobileColumn.Status }
    ];

    private static readonly IReadOnlyList<(string, string)> RaidLevels =
    [
        ("single", "NodeDisks_RaidSingle"), ("mirror", "NodeDisks_RaidMirror"), ("raid10", "RAID10"),
        ("raidz", "RAIDZ"), ("raidz2", "RAIDZ2"), ("raidz3", "RAIDZ3")
    ];

    private static readonly IReadOnlyList<(string, string)> Compressions =
        [("on", "on"), ("lz4", "lz4"), ("zstd", "zstd"), ("gzip", "gzip"), ("off", "off")];

    public static SubTabsSpec Create(ProxmoxApiClient api, string node, bool canEdit)
    {
        return new SubTabsSpec(
        [
            ("NodeDisks_TabDisks", () => new TableSpec(async () => ToDiskRows(await api.Disks.ListAsync(node)),
                DiskColumns, "NodeDisks_Hint", DiskActions(api, node, canEdit)) { Nested = ("devpath", "parent") }),
            ("NodeDisks_TabLvm", () => new TableSpec(async () => (await api.Disks.VolumeGroupsAsync(node)).Select(ToGroupRow).ToList(),
                VolumeGroupColumns, "NodeDisks_LvmHint",
                StorageActions(api, node, "lvm", "name").NeedingModify(canEdit))),
            ("NodeDisks_TabLvmThin", () => new TableSpec(async () => (await api.Disks.ListStorageAsync(node, "lvmthin")).Select(ToThinRow).ToList(),
                ThinPoolColumns, "NodeDisks_LvmThinHint",
                StorageActions(api, node, "lvmthin", "lv").NeedingModify(canEdit))),
            ("NodeDisks_TabDirectory", () => new TableSpec(() => api.Disks.ListStorageAsync(node, "directory"),
                DirectoryColumns, "NodeDisks_DirectoryHint",
                StorageActions(api, node, "directory", "path").NeedingModify(canEdit))),
            ("NodeDisks_TabZfs", () => new TableSpec(
                async () => (await api.Disks.ListStorageAsync(node, "zfs")).Select(pool => WithUsed(pool, Number(pool, "alloc"), "size")).ToList(), ZfsColumns,
                "NodeDisks_ZfsHint", [PoolDetails(api, node), ..StorageActions(api, node, "zfs", "name").NeedingModify(canEdit)]))
        ]);
    }

    private static TableAction PoolDetails(ProxmoxApiClient api, string node)
    {
        return new TableAction
        {
            LabelKey = "Nh_Details", IconKey = "IconList", NeedsSelection = true, IsDefault = true,
            Run = (row, owner) =>
            {
                var name = row!["name"];
                return Task.FromResult(AppUi.ShowView(owner, UiText.T("Nd_ZfsTitle", name), new ZfsPoolSpec(() => api.Disks.ZfsPoolAsync(node, name))));
            }
        };
    }

    /// <summary>디스크마다 그 파티션을 번호 순서로 바로 아래에 둔다.</summary>
    internal static IReadOnlyList<Row> ToDiskRows(IReadOnlyList<Row> disks)
    {
        var partitions = disks.Where(DiskChoices.IsPartition).OrderBy(part => part["devpath"].Length).ThenBy(part => part["devpath"], StringComparer.Ordinal)
            .ToLookup(part => part["parent"]);
        return disks.Where(disk => !DiskChoices.IsPartition(disk)).SelectMany(disk =>
        {
            var parts = partitions[disk["devpath"]].ToList();
            // 지울 때 무엇이 함께 사라지는지 보이려고 파티션의 용도를 디스크에도 적어 둔다
            var row = new Dictionary<string, string>(ToDiskRow(disk)) { ["_partitions"] = string.Join(", ", parts.Select(DiskChoices.Usage)) };
            return parts.Select(ToDiskRow).Prepend(row);
        }).ToList();
    }

    /// <summary>모르는 값은 비우고, 쓰는 곳의 이름과 닳은 비율(0~1)을 더한다 — 서버의 wearout 은 남은 수명(%)이고 모르면 N/A 다.</summary>
    internal static Row ToDiskRow(Row disk)
    {
        return new Dictionary<string, string>(disk)
        {
            ["_device"] = DiskChoices.IsPartition(disk) ? $"└ {Value(disk, "devpath").Split('/')[^1]}" : Value(disk, "devpath"),
            ["model"] = DiskChoices.Known(disk, "model"), ["serial"] = DiskChoices.Known(disk, "serial"), ["_usage"] = DiskChoices.Usage(disk),
            ["_wear"] = Number(disk, "wearout") is { } left ? ((100 - Math.Clamp(left, 0, 100)) / 100).ToString(CultureInfo.InvariantCulture) : string.Empty
        };
    }

    /// <summary>쓴 비율 — 휴대폰 카드에는 "사용 310 GiB / 800 GiB (39 %)" 로.</summary>
    /// <param name="sizeKey">전체 크기가 든 필드.</param>
    private static TableColumn UsedShare(string headerKey, string sizeKey)
    {
        return new TableColumn
        {
            Key = "_share", HeaderKey = headerKey, Width = 130, Format = TableFormats.Percent, Mobile = MobileColumn.Summary,
            MobileText = row => Value(row, "_share") is { Length: > 0 } share
                ? UiText.T("Nh_UsedOf", TableFormats.Bytes(row["_used"]), TableFormats.Bytes(row[sizeKey]), TableFormats.Percent(share))
                : TableFormats.Bytes(Value(row, sizeKey))
        };
    }

    internal static Row ToGroupRow(Row group)
    {
        var disks = ProxmoxApiClient.NestedRows(Value(group, "children")).Select(volume => $"{volume["name"]} ({TableFormats.Bytes(volume["size"])})");
        return new Dictionary<string, string>(WithUsed(group, Number(group, "size") - Number(group, "free"), "size"))
        {
            ["_disks"] = string.Join(", ", disks)
        };
    }

    /// <summary>메타데이터가 가득 차도 풀이 멈춘다 — 데이터와 따로 보인다.</summary>
    internal static Row ToThinRow(Row pool)
    {
        return new Dictionary<string, string>(WithUsed(pool, Number(pool, "used"), "lv_size"))
        {
            ["_metadata"] = Share(Number(pool, "metadata_used"), Number(pool, "metadata_size"))
        };
    }

    private static Row WithUsed(Row row, double? used, string sizeKey)
    {
        return new Dictionary<string, string>(row)
        {
            ["_used"] = used?.ToString(CultureInfo.InvariantCulture) ?? string.Empty, ["_share"] = Share(used, Number(row, sizeKey))
        };
    }

    /// <summary>쓴 비율(0~1) — 크기를 모르거나 0 이면 빈칸.</summary>
    private static string Share(double? used, double? size)
    {
        return size > 0 && used is not null ? (used / size).Value.ToString(CultureInfo.InvariantCulture) : string.Empty;
    }

    private static double? Number(Row row, string key)
    {
        return double.TryParse(Value(row, key), NumberStyles.Float, CultureInfo.InvariantCulture, out var number) ? number : null;
    }

    /// <summary>수명이 10% 도 남지 않았다.</summary>
    private static bool IsWornOut(Row disk)
    {
        return Number(disk, "_wear") >= 0.9;
    }

    private static IReadOnlyList<TableAction> DiskActions(ProxmoxApiClient api, string node, bool canEdit)
    {
        var smart = new TableAction
        {
            LabelKey = "NodeDisks_Smart", IconKey = "IconList", NeedsSelection = true, IsDefault = true,
            AppliesTo = disk => !DiskChoices.IsPartition(disk), BlockedKey = "Nd_SmartOfDisk",
            Run = (row, owner) => ShowSmartAsync(api, node, row!["devpath"], owner)
        };
        return
        [
            smart,
            new TableAction
            {
                LabelKey = "NodeDisks_InitGpt", IconKey = "IconPlus", NeedsSelection = true,
                AppliesTo = disk => Value(disk, "used").Length == 0 && !DiskChoices.IsPartition(disk), BlockedKey = "Nh_DiskInUse",
                Confirm = row => UiText.T("NodeDisks_InitGptConfirm", row!["devpath"], node) + "\n\n" + DiskChoices.Describe(row),
                Run = async (row, _) => await RunTaskAsync(api,
                    api.Disks.InitGptAsync(node, row!["devpath"]), "NodeDisks_InitGptDone")
            }.NeedingModify(canEdit),
            new TableAction
            {
                LabelKey = "NodeDisks_Wipe", IconKey = AppUi.DestructiveIcon("IconEraser"), NeedsSelection = true,
                Lacks = _ => api.IsRoot ? null : "root@pam", // 서버는 root@pam 만 받는다
                Run = (row, owner) =>
                {
                    var device = row!["devpath"];
                    return SubmitTaskAsync(api, owner, UiText.T("NodeDisks_WipeTitle", device, node),
                        [
                            new FormField { Key = "_disk", LabelKey = device, Kind = FormFieldKind.Section, Hint = DiskChoices.Describe(row) },
                            TypeToConfirmField("NodeDisks_Wipe", device)
                        ],
                        _ => api.Disks.WipeAsync(node, device),
                        "NodeDisks_WipeDone", TypedMatches(device));
                }
            }
        ];
    }

    private static async Task<string?> ShowSmartAsync(ProxmoxApiClient api, string node, string device,
        object? owner)
    {
        // ATA 는 속성표, NVMe 등은 smartctl 원문만 준다 — 원문은 칸이 맞지 않으므로 고정폭 글꼴 그대로 보여 준다
        var attributes = await api.Disks.SmartAttributesAsync(node, device);
        ViewSpec content = attributes.Count > 0
            ? new TableSpec(() => api.Disks.SmartAttributesAsync(node, device), SmartColumns, "NodeDisks_SmartHint")
            : new TextSpec(async () => (await api.Disks.SmartTextAsync(node, device), string.Empty),
                null, "NodeDisks_SmartHint");
        return AppUi.ShowView(owner, UiText.T("NodeDisks_SmartTitle", device), content);
    }

    /// <summary>
    ///     LVM·LVM-Thin·디렉터리·ZFS 공통 — 만들기와 없애기. nameKey 는 행에서 이름을 꺼낼 필드
    ///     (디렉터리는 경로의 마지막 부분이 이름).
    /// </summary>
    private static IReadOnlyList<TableAction> StorageActions(ProxmoxApiClient api, string node, string kind,
        string nameKey)
    {
        return
        [
            new TableAction
            {
                LabelKey = "NodeDisks_Create", IconKey = "IconPlus",
                Run = (_, owner) => CreateAsync(api, node, kind, owner)
            },
            new TableAction
            {
                LabelKey = "Action_Delete", IconKey = "IconTrash", NeedsSelection = true,
                Requires = api.Disks.Feature(nameof(DisksApi.DeleteStorageAsync)),
                Run = (row, owner) =>
                {
                    var name = Value(row!, nameKey);
                    if (kind == "directory") name = name.TrimEnd('/').Split('/')[^1];

                    return SubmitTaskAsync(api, owner, UiText.T("NodeDisks_DeleteTitle", name, node),
                    [
                        new FormField
                        {
                            Key = "cleanup-config", LabelKey = "NodeDisks_CleanupConfig", Kind = FormFieldKind.Bool,
                            Initial = "1"
                        },
                        new FormField
                        {
                            Key = "cleanup-disks", LabelKey = "NodeDisks_CleanupDisks", Kind = FormFieldKind.Bool
                        },
                        TypeToConfirmField(expected: name)
                    ], values => api.Disks.DeleteStorageAsync(node, kind, name, values["cleanup-config"] == "1",
                        values["cleanup-disks"] == "1", kind == "lvmthin" ? Value(row!, "vg") : null),
                        "NodeDisks_Deleted", TypedMatches(name));
                }
            }
        ];
    }

    private static async Task<string?> CreateAsync(ProxmoxApiClient api, string node, string kind,
        object? owner)
    {
        var disks = await api.Disks.ListAsync(node, unusedOnly: true);
        var unused = DiskChoices.From(disks);

        var fields = new List<FormField> { new() { Key = "name", LabelKey = "Table_Name", Required = true } };
        if (kind == "zfs")
        {
            fields.Add(new FormField
            {
                Key = "devices", LabelKey = "NodeDisks_Devices", Kind = FormFieldKind.MultiChoice, Choices = unused,
                Required = true
            });
            fields.Add(new FormField
            {
                Key = "raidlevel", LabelKey = "NodeDisks_RaidLevel", Kind = FormFieldKind.Choice, Choices = RaidLevels,
                Initial = "single"
            });
            fields.Add(new FormField
            {
                Key = "_sizes", LabelKey = "Nh_DiskSizesDiffer", Kind = FormFieldKind.Notice, Hint = UiText.T("Nh_DiskSizesDifferHint"),
                VisibleWhen = form => form["raidlevel"] != "single" && DiskChoices.HaveDifferentSizes(disks, form["devices"])
            });
            fields.Add(new FormField
            {
                Key = "compression", LabelKey = "NodeDisks_Compression", Kind = FormFieldKind.Choice,
                Choices = Compressions, Initial = "on"
            });
            fields.Add(new FormField { Key = "ashift", LabelKey = "NodeDisks_Ashift", Initial = "12",
                Number = new NumberRange(9, 16) });
        }
        else
        {
            fields.Add(new FormField
            {
                Key = "device", LabelKey = "Table_Device", Kind = FormFieldKind.Choice, Choices = unused,
                Required = true
            });
            if (kind == "directory")
                fields.Add(new FormField
                {
                    Key = "filesystem", LabelKey = "NodeDisks_FileSystem", Kind = FormFieldKind.Choice,
                    Choices = [("ext4", "ext4"), ("xfs", "xfs")], Initial = "ext4"
                });
        }

        fields.Add(new FormField
        {
            Key = "add_storage", LabelKey = "NodeDisks_AddStorage", Kind = FormFieldKind.Bool, Initial = "1"
        });

        return await SubmitTaskAsync(api, owner,
            UiText.T("NodeDisks_CreateTitle", UiText.T(KindLabelKey(kind)), node), fields,
            values => api.Disks.CreateStorageAsync(node, kind, NonEmpty(values)), "NodeDisks_Created");
    }

    private static string KindLabelKey(string kind)
    {
        return kind switch
        {
            "lvm" => "NodeDisks_TabLvm",
            "lvmthin" => "NodeDisks_TabLvmThin",
            "directory" => "NodeDisks_TabDirectory",
            _ => "NodeDisks_TabZfs"
        };
    }
}
