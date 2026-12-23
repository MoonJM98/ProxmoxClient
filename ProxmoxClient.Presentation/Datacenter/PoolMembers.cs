using ProxmoxClient.Presentation.Shared;
using ProxmoxClient.Core.Api;
using ProxmoxClient.Core.Api.Domains;
using ProxmoxClient.Core.Models;
using static ProxmoxClient.Presentation.Shared.ActionHelpers;
using static ProxmoxClient.Presentation.Shared.FormHelpers;

namespace ProxmoxClient.Presentation.Datacenter;

/// <summary>풀 구성원(게스트·저장소·VNet) — 풀 단위 권한은 여기 넣은 구성원에게 적용된다.</summary>
internal static class PoolMembers
{
    private const string OneTag = "one";

    private static readonly IReadOnlyList<TableColumn> Columns =
        SearchTab.Columns.Where(column => column.Key is not ("tags" or "pool" or "nodecpu" or "nodemem")).ToList();

    /// <param name="canEdit">false 면 구성원 목록만 보인다(Pool.Allocate 가 없는 사용자).</param>
    /// <param name="open">두 번 눌렀을 때 그 게스트·저장소를 여는 동작.</param>
    public static TableSpec Create(ProxmoxApiClient api, string pool, bool canEdit = true,
        Action<IReadOnlyDictionary<string, string>, object?>? open = null)
    {
        return new TableSpec(async () => ToRows(await api.Pools.MembersAsync(pool)), Columns,
            "DcPools_MembersHint", canEdit ? Actions(api, pool) : null, open: open)
        {
            IsLive = true,
            CanOpen = SearchTab.CanOpen
        };
    }

    /// <summary>검색 화면과 같은 줄 — 저장소는 어느 노드의 것이든 하나로 들고, VNet 의 이름은 text 로 온다.</summary>
    internal static IReadOnlyList<IReadOnlyDictionary<string, string>> ToRows(IReadOnlyList<IReadOnlyDictionary<string, string>> members)
    {
        return SearchTab.ToSearchRows(members).Select(member => Value(member, "type") switch
        {
            "storage" => Named(member, "storage"),
            "network" => Named(member, "text"),
            _ => member
        }).ToList();

        static IReadOnlyDictionary<string, string> Named(IReadOnlyDictionary<string, string> member, string key) =>
            new Dictionary<string, string>(member) { ["description"] = Value(member, key) };
    }

    /// <summary>구성원 종류에 맞는 빼기 요청. 모르는 종류면 null — 서버는 빈 번호를 받으면 아무것도 빼지 않고 성공이라 답한다.</summary>
    internal static IReadOnlyDictionary<string, string>? RemoveForm(IReadOnlyDictionary<string, string> member)
    {
        var (key, value) = Value(member, "type") switch
        {
            "qemu" or "lxc" or "openvz" => ("vms", Value(member, "vmid")),
            "storage" => ("storage", Value(member, "storage")),
            "network" => ("network", Value(member, "network")),
            _ => ("", "")
        };
        return value.Length == 0 ? null : new Dictionary<string, string> { ["delete"] = "1", [key] = value };
    }

    private static IReadOnlyList<TableAction> Actions(ProxmoxApiClient api, string pool)
    {
        return
        [
            new TableAction
            {
                LabelKey = "DcPools_AddGuests", IconKey = "IconPlus", Run = (_, owner) => AddGuestsAsync(api, pool, owner)
            },
            new TableAction
            {
                LabelKey = "DcPools_AddStorage", IconKey = "IconDatabase",
                Run = async (_, owner) =>
                {
                    var members = (await api.Pools.MembersAsync(pool)).Select(m => Value(m, "storage")).ToHashSet();
                    var storages = (await api.Storage.ListAsync()).Select(s => Value(s, "storage"))
                        .Where(name => !members.Contains(name)).Select(name => (name, name)).ToList();
                    if (storages.Count == 0) return UiText.T("Dc2_PoolNoStorages");

                    return await SubmitAsync(owner, "DcPools_AddStorage",
                    [
                        new FormField
                        {
                            Key = "storage", LabelKey = "Table_Storage", Kind = FormFieldKind.MultiChoice,
                            Choices = storages, Required = true
                        }
                    ], values => api.Pools.UpdateAsync(pool, values), "DcPools_MembersUpdated");
                }
            },
            new TableAction
            {
                LabelKey = "Dc2_PoolAddVnet", IconKey = "IconSwitch",
                Requires = api.Pools.Feature(nameof(PoolsApi.UpdateAsync), "network"),
                Run = (_, owner) => AddVnetAsync(api, pool, owner)
            },
            new TableAction
            {
                LabelKey = "DcPools_RemoveMember", IconKey = "IconTrash", NeedsSelection = true,
                AppliesTo = row => RemoveForm(row) is not null, BlockedKey = "Dc2_PoolCannotRemove",
                Confirm = row => UiText.T("DcPools_RemoveMemberConfirm", $"{Value(row!, "vmid")} {Value(row!, "description")}".Trim()),
                Run = async (row, _) =>
                {
                    if (RemoveForm(row!) is not { } form) return UiText.T("Dc2_PoolCannotRemove");

                    await api.Pools.UpdateAsync(pool, form);
                    return UiText.T("DcPools_MembersUpdated");
                }
            }
        ];
    }

    /// <summary>다른 풀에 있는 게스트를 고르면 옮겨진다고 알리고 함께 옮긴다(8.1+). 그보다 낮은 서버는 먼저 빼야 한다.</summary>
    private static async Task<string?> AddGuestsAsync(ProxmoxApiClient api, string pool, object? owner)
    {
        var canMove = api.Pools.SupportsParam(nameof(PoolsApi.UpdateAsync), "allow-move");
        var guests = (await api.GetClusterResourcesAsync())
            .Where(r => r.Kind is ResourceKind.Qemu or ResourceKind.Lxc && r.Pool != pool)
            .Where(r => canMove || string.IsNullOrEmpty(r.Pool))
            .OrderBy(r => r.VmId)
            .ToList();
        if (guests.Count == 0) return UiText.T(canMove ? "Dc2_PoolNoGuests" : "Dc2_PoolGuestsElsewhere");

        return await SubmitAsync(owner, "DcPools_AddGuests",
        [
            new FormField
            {
                Key = "vms", LabelKey = "NodePower_Guests", Kind = FormFieldKind.MultiChoice,
                Choices = guests.Select(g => (g.VmId.ToString(), $"{g.VmId}  {g.Name}")).ToList(),
                Guests = guests, Required = true, Hint = canMove ? null : UiText.T("Dc2_PoolGuestsElsewhere")
            },
            new FormField
            {
                Key = "_moves", LabelKey = "Dc2_PoolMovesHint", Kind = FormFieldKind.Notice,
                NoticeText = values => Moved(guests, values["vms"]) is { Count: > 0 } moved
                    ? UiText.T("Dc2_PoolMoves", moved.Count, Names(moved.Select(g => $"{g.VmId} {g.Name} ({g.Pool})").ToList()))
                    : null
            }
        ], values => api.Pools.UpdateAsync(pool, AddForm(guests, values["vms"])), "DcPools_MembersUpdated");
    }

    private static List<PveResource> Moved(IReadOnlyList<PveResource> guests, string picked)
    {
        var ids = picked.Split(',').ToHashSet();
        return guests.Where(g => !string.IsNullOrEmpty(g.Pool) && ids.Contains(g.VmId.ToString())).ToList();
    }

    /// <summary>옮길 것이 있을 때만 allow-move — 그사이 다른 풀에 들어간 게스트를 말없이 옮기지 않게.</summary>
    internal static Dictionary<string, string> AddForm(IReadOnlyList<PveResource> guests, string picked)
    {
        var form = new Dictionary<string, string> { ["vms"] = picked };
        if (Moved(guests, picked).Count > 0) form["allow-move"] = "1";
        return form;
    }

    private static async Task<string?> AddVnetAsync(ProxmoxApiClient api, string pool, object? owner)
    {
        var vnets = await api.Sdn.ListAsync("vnets");
        if (vnets.Count == 0) return UiText.T("Dc2_PoolNoVnets");

        var vlanAware = vnets.Where(v => Value(v, "vlanaware") == "1").Select(Resource).ToHashSet();
        return await SubmitAsync(owner, "Dc2_PoolAddVnet",
        [
            new FormField
            {
                Key = "vnet", LabelKey = "DcSdn_Vnet", Kind = FormFieldKind.Choice, Required = true,
                Choices = vnets.Select(v => (Resource(v), $"{v["vnet"]} ({v["zone"]})")).ToList()
            },
            new FormField
            {
                Key = "tags", LabelKey = "Dc2_PoolVlan", Kind = FormFieldKind.Choice, Hint = UiText.T("Dc2_PoolVlanHint"),
                Choices = [("", "Dc2_VlanUntagged"), (OneTag, "Dc2_VlanOne"), ("*", "Dc2_VlanAll")],
                VisibleWhen = values => vlanAware.Contains(values["vnet"])
            },
            new FormField
            {
                Key = "tag", LabelKey = "DcSdn_Tag", Required = true, Number = new NumberRange(1, 4094),
                VisibleWhen = values => values["tags"] == OneTag
            }
        ], values => api.Pools.UpdateAsync(pool, new Dictionary<string, string> { ["network"] = Network(values) }),
            "DcPools_MembersUpdated");

        static string Resource(IReadOnlyDictionary<string, string> vnet) => $"vnet/{vnet["zone"]}/{vnet["vnet"]}";
    }

    /// <summary>vnet/영역/이름 뒤에 태그 하나(/100)나 모든 태그(/*)를 붙인다.</summary>
    internal static string Network(IReadOnlyDictionary<string, string> values)
    {
        var tag = values["tags"] == OneTag ? values["tag"] : values["tags"];
        return tag.Length == 0 ? values["vnet"] : $"{values["vnet"]}/{tag}";
    }
}
