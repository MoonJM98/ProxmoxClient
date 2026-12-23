using System.Net.Http;
using ProxmoxClient.Core.Api;
using ProxmoxClient.Core.Api.Domains;
using ProxmoxClient.Core.Models;
using ProxmoxClient.Core.Profiles;
using ProxmoxClient.Presentation.Shared;
using static ProxmoxClient.Presentation.Shared.ActionHelpers;
using static ProxmoxClient.Presentation.Shared.FormHelpers;
using Row = System.Collections.Generic.IReadOnlyDictionary<string, string>;

namespace ProxmoxClient.Presentation.Guest;

/// <summary>
///     게스트 이전 — 서버의 사전 확인을 먼저 읽어, 옮길 수 없는 까닭과 함께 옮겨지는 것을 알리고 고를 것만 묻는다.
///     켜진 채로 옮길지, 로컬 디스크를 함께 옮길지는 게스트의 상태로 정해진다.
/// </summary>
internal static class GuestMigrateAction
{
    public static TableAction Create(ProxmoxApiClient api, PveResource guest)
    {
        return new TableAction
        {
            LabelKey = "GuestLife_Migrate", IconKey = "IconSwitch",
            Run = (_, owner) => RunAsync(api, guest, owner)
        };
    }

    private static async Task<string?> RunAsync(ProxmoxApiClient api, PveResource guest, object? owner)
    {
        var checking = api.GetMigrationCheckAsync(guest.Node, guest.Kind, guest.VmId);
        var online = PlaceChoices.OnlineNodes(await api.GetNodesAsync(), except: guest.Node);
        var check = await checking ?? MigrationCheck.Unknown(guest.IsRunning);
        if (Obstacles(check, IsRoot(api)).ToList() is { Count: > 0 } obstacles)
            return UiText.T("Bk_MigrateBlocked", string.Join("\n", obstacles));
        if (online.Count == 0) return UiText.T("Bk_NoOtherNode");

        // 켜진 VM 은 로컬 디스크를 옮기면서 저장소를 바꿀 수 있어, 저장소만 없는 노드로도 갈 수 있다
        var movable = check.LocalDisks.Select(disk => disk.Storage).Distinct().ToList();
        var places = (check.Running && movable.Count > 0 ? await api.GetClusterStoragesAsync() : [])
            .Where(s => s.IsActive && s.Content.Split(',').Contains("images")).ToLookup(s => s.Node);
        bool OnlyStorages(NodeObstacles why) => (why with { Storages = [] }).IsEmpty && why.Storages.All(movable.Contains);
        bool CanGo(string node) => !check.Obstacles.TryGetValue(node, out var why) || OnlyStorages(why) && places[node].Any();

        var targets = online.Where(node => CanGo(node.Value)).ToList();
        var refused = online.Where(node => !CanGo(node.Value)).Select(node => (Name: node.Value, Why: check.Obstacles[node.Value])).ToList();
        var reasons = refused.SelectMany(node => Reasons(node.Why).Select(why => $"{node.Name} · {why}")).ToList();
        if (!check.Running && refused.Exists(node => OnlyStorages(node.Why))) reasons.Add(UiText.T("Bk_MoveOnline"));
        if (targets.Count == 0) return UiText.T("Migrate_NoTarget", string.Join("\n", reasons));

        var fields = new List<FormField>
        {
            new() { Key = "mode", LabelKey = "Bk_MigrateMode", Kind = FormFieldKind.Section, Hint = Summary(check, guest.Kind) },
            new()
            {
                Key = "target", LabelKey = "CloneWindow_08", Kind = FormFieldKind.Choice, Choices = targets, Required = true,
                Hint = reasons.Count > 0 ? UiText.T("Migrate_Blocked", string.Join("\n", reasons)) : null
            }
        };
        if (places.Count > 0)
            fields.AddRange(targets.Select(node => TargetStorage(node.Value, places[node.Value], movable,
                check.Obstacles.TryGetValue(node.Value, out var why) ? why.Storages : [])));
        if (check is { Running: true, CanKeepConnections: true })
            fields.AddRange(await ConnectionFieldsAsync(api, targets.Select(node => node.Value)));

        var needsForce = check.LocalResources.Count > 0; // 켜져 있으면 위에서 이미 막혔다
        if (needsForce)
            fields.Add(new FormField
            {
                Key = "force", LabelKey = "Bk_MigrateForce", Kind = FormFieldKind.Bool,
                Hint = UiText.T("Bk_MigrateForceHint", string.Join(", ", check.LocalResources))
            });
        fields.Add(new FormField
        {
            Key = "skip-config-check", LabelKey = "Bk_SkipConfigCheck", Kind = FormFieldKind.Bool, Advanced = true,
            Hint = UiText.T("Bk_SkipConfigCheckHint"),
            Requires = api.Guests.Feature(nameof(GuestsApi.MigrateAsync), "skip-config-check")
        });

        var byHa = false;
        var done = await SubmitTaskAsync(api, owner, UiText.T("GuestLife_MigrateTitle", guest.VmId, guest.Name), fields, async values =>
            {
                var upid = await api.Guests.MigrateAsync(guest, Request(values, check, guest.Kind));
                byHa = ProxmoxApiClient.ParseUpid(upid).Type == "hamigrate";
                return upid;
            }, "Hw_TaskDone",
            values => needsForce && values["force"] != "1" ? UiText.T("Bk_MigrateForceNeeded") : null);
        // HA 가 관리하는 게스트의 작업은 부탁만 하고 끝난다 — 옮기기는 HA 가 곧 시작한다
        return done is not null && byHa ? UiText.T("Bk_HaMigrating") : done;
    }

    private static Dictionary<string, string> Request(Row values, MigrationCheck check, ResourceKind kind)
    {
        var form = new Dictionary<string, string>(StringComparer.Ordinal) { ["target"] = values["target"] };
        if (check.Running) form[kind == ResourceKind.Qemu ? "online" : "restart"] = "1";
        if (check.LocalDisks.Count > 0) form["with-local-disks"] = "1";
        if (Value(values, StorageKey(values["target"])) is { Length: > 0 } storage) form["targetstorage"] = storage;
        foreach (var option in new[] { "with-conntrack-state", "force", "skip-config-check" })
            if (Value(values, option) == "1") form[option] = "1";
        return form;
    }

    /// <summary>어느 노드로도 옮길 수 없는 까닭 — 먼저 고쳐야 한다.</summary>
    private static IEnumerable<string> Obstacles(MigrationCheck check, bool isRoot)
    {
        if (check.LocalCds.Count > 0) yield return UiText.T("Bk_MigrateLocalCd", string.Join(", ", check.LocalCds));
        if (check.LocalResources.Count > 0 && (check.Running || !isRoot))
            yield return UiText.T(check.Running ? "Bk_MigrateLocalResources" : "Bk_MigrateRootOnly", string.Join(", ", check.LocalResources));
        if (check.Running && check.OfflineResources.Count > 0)
            yield return UiText.T("Bk_MigrateOfflineResources", string.Join(", ", check.OfflineResources));
    }

    /// <summary>한 노드로 옮길 수 없는 까닭들.</summary>
    private static IEnumerable<string> Reasons(NodeObstacles why)
    {
        if (why.Storages.Count > 0) yield return UiText.T("Bk_NoStorage", string.Join(", ", why.Storages));
        if (why.Mappings.Count > 0) yield return UiText.T("Bk_NoMapping", string.Join(", ", why.Mappings));
        foreach (var (id, cause) in why.HaResources)
            yield return UiText.T(cause switch { "resource-affinity" => "Bk_HaApart", "node-affinity" => "Bk_HaNode", _ => "Bk_HaOther" }, id);
        if (why.Identity is var (version, required)) yield return UiText.T("Bk_OldNode", version, required);
        foreach (var (name, value) in why.Others) yield return $"{name}: {value}";
    }

    /// <summary>어떻게 옮기고 무엇이 함께 가는지.</summary>
    private static string Summary(MigrationCheck check, ResourceKind kind)
    {
        var lines = new List<string>
        {
            UiText.T(!check.Running ? "Bk_MigrateOffline" : kind == ResourceKind.Qemu ? "Bk_MigrateOnline" : "Bk_MigrateRestart")
        };
        if (check.DependentResources.Count > 0) lines.Add(UiText.T("Bk_MigrateTogether", string.Join(", ", check.DependentResources)));
        if (check.LocalDisks.Count > 0) lines.Add(UiText.T("Migrate_LocalDisks", string.Join("\n", check.LocalDisks.Select(Describe))));
        return string.Join("\n", lines);
    }

    private static string Describe(MigrationDisk disk)
    {
        var notes = new List<string>();
        if (disk.Size > 0) notes.Add(TableFormats.BytesText(disk.Size));
        if (disk.IsUnused) notes.Add(UiText.T("Bk_UnusedDisk"));
        return notes.Count > 0 ? $"{disk.Volume} ({string.Join(", ", notes)})" : disk.Volume;
    }

    private static string StorageKey(string node) => "targetstorage@" + node;

    /// <summary>고른 노드에서 로컬 디스크를 둘 저장소 — 같은 이름의 저장소가 그 노드에 없으면 꼭 골라야 한다.</summary>
    private static FormField TargetStorage(string node, IEnumerable<PveStorage> places, IReadOnlyList<string> now, IReadOnlyList<string> missing)
    {
        return new FormField
        {
            Key = StorageKey(node), LabelKey = "Import_TargetStorage", Kind = FormFieldKind.Choice, Required = missing.Count > 0,
            VisibleWhen = values => values["target"] == node,
            Choices =
            [
                ..missing.Count > 0 ? [] : new[] { (string.Empty, UiText.T("Bk_SameStorage", string.Join(", ", now))) },
                ..places.Select(s => (s.Storage, PlaceChoices.WithFree(s.Storage, s.MaxDiskBytes - s.DiskBytes)))
            ],
            Hint = missing.Count > 0 ? UiText.T("Bk_TargetStorageMissing", node, string.Join(", ", missing)) : null
        };
    }

    /// <summary>방화벽이 기억하는 연결 정보를 받을 수 있는 노드면 함께 옮길지 묻고, 아니면 끊길 수 있음을 알린다.</summary>
    private static async Task<IEnumerable<FormField>> ConnectionFieldsAsync(ProxmoxApiClient api, IEnumerable<string> targets)
    {
        var able = (await Task.WhenAll(targets.Select(async node => (Name: node, Can: await CanReceiveAsync(api, node)))))
            .Where(node => node.Can).Select(node => node.Name).ToHashSet();
        return
        [
            new FormField
            {
                Key = "with-conntrack-state", LabelKey = "Bk_KeepConnections", Kind = FormFieldKind.Bool, Initial = "1",
                Hint = UiText.T("Bk_KeepConnectionsHint"), VisibleWhen = values => able.Contains(values["target"])
            },
            new FormField
            {
                Key = "lost", LabelKey = "Bk_KeepConnections", Kind = FormFieldKind.Section, Hint = UiText.T("Bk_ConnectionsLost"),
                VisibleWhen = values => values["target"].Length > 0 && !able.Contains(values["target"])
            }
        ];
    }

    private static async Task<bool> CanReceiveAsync(ProxmoxApiClient api, string node)
    {
        try
        {
            return Value(await api.Nodes.MigrationCapabilitiesAsync(node), "has-dbus-vmstate") is "1" or "true";
        }
        catch (Exception ex) when (ex is ProxmoxApiException or HttpRequestException or TaskCanceledException)
        {
            PresentationLog.Warn($"[이전] {node} 의 이전 기능을 읽지 못함: {ex.Message}"); // 옛 버전이거나 Sys.Audit 권한이 없다
            return false;
        }
    }

    /// <summary>강제 옵션은 root@pam 만 쓸 수 있다(토큰은 안 된다).</summary>
    private static bool IsRoot(ProxmoxApiClient api)
    {
        return api.Profile.AuthMode != AuthMode.ApiToken && (api.AuthenticatedUser ?? api.Profile.UserName) == "root@pam";
    }
}
