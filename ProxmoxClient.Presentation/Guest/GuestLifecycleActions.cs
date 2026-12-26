using ProxmoxClient.Core.Api;
using ProxmoxClient.Core.Models;
using ProxmoxClient.Presentation.Datacenter;
using ProxmoxClient.Presentation.Shared;
using static ProxmoxClient.Presentation.Shared.ActionHelpers;
using static ProxmoxClient.Presentation.Shared.FormHelpers;

namespace ProxmoxClient.Presentation.Guest;

/// <summary>
///     게스트 요약 화면의 이전·HA·템플릿 변환·삭제. 오래 걸리는 이전은 시작만 확인하고 진행은 작업 탭에서 본다.
/// </summary>
internal static class GuestLifecycleActions
{
    private static readonly IReadOnlyList<TableColumn> AgentColumns =
    [
        new() { Key = "name", HeaderKey = "Table_Name", Width = 180 },
        new() { Key = "value", HeaderKey = "NodeSubscription_Value", Width = 0 }
    ];

    /// <summary>에이전트 항목 이름 — 인터페이스 이름(eth0 등)은 그대로 둔다.</summary>
    private static string AgentLabel(string name)
    {
        return name switch
        {
            "host-name" => UiText.T("GuestLife_AgentHostName"),
            "os" => UiText.T("GuestLife_AgentOs"),
            "kernel" => UiText.T("GuestLife_AgentKernel"),
            _ => name
        };
    }

    /// <summary>게스트 에이전트 작업을 모으는 드롭다운 버튼 라벨.</summary>
    private const string AgentMenu = "GuestLife_AgentMenu";
    private const string AgentIcon = "IconLink"; // 휴대폰은 단추에 아이콘만 있어 [더 보기]와 달라야 한다

    /// <summary>자주 쓰지 않거나 되돌릴 수 없는 작업(HA·템플릿 변환·디스크 정리·삭제)을 모으는 드롭다운 버튼 라벨.</summary>
    private const string MoreMenu = "GuestLife_MoreMenu";

    public static IReadOnlyList<TableAction> Create(ProxmoxApiClient api, PveResource guest,
        PermissionsInfo permissions)
    {
        var actions = new List<TableAction>();
        if (permissions.CanMigrate) actions.Add(GuestMigrateAction.Create(api, guest));

        // 에이전트는 켜진 VM 에서만 답한다 — 템플릿은 켤 수 없다
        if (!guest.IsTemplate)
        {
            if (guest.Kind == ResourceKind.Qemu && permissions.CanUseAgent("Audit")) actions.Add(AgentInfo(api, guest)); // 게스트 안의 IP·OS
            actions.AddRange(GuestAgentActions.Create(api, guest, permissions).Select(action => action with { MenuKey = AgentMenu, MenuIconKey = AgentIcon }));
        }

        var more = new List<TableAction>();
        if (permissions.CanSysConsole && !guest.IsTemplate) more.Add(HaActions.ForGuest(api, guest));
        if (guest.Kind == ResourceKind.Qemu && permissions.Has("VM.Config.Disk")) more.Add(UnlinkUnusedDisks(api, guest));
        if (permissions.CanAllocate && !guest.IsTemplate) more.Add(ConvertToTemplate(api, guest));
        if (permissions.CanAllocate) more.Add(Delete(api, guest));
        actions.AddRange(more.Select(action => action with { MenuKey = MoreMenu }));
        return actions;
    }

    private static TableAction AgentInfo(ProxmoxApiClient api, PveResource guest)
    {
        var vmid = guest.VmId.ToString(System.Globalization.CultureInfo.InvariantCulture);
        return new TableAction
        {
            LabelKey = "GuestLife_AgentInfo", IconKey = "IconMonitor", MenuKey = AgentMenu, MenuIconKey = AgentIcon,
            Run = (_, owner) => Task.FromResult(AppUi.ShowView(owner,
                UiText.T("GuestLife_AgentInfoTitle", vmid), new TableSpec(async () =>
                    (await api.GetAgentSummaryAsync(guest.Node, guest.VmId))
                    .Select(row => (IReadOnlyDictionary<string, string>)new Dictionary<string, string>
                    {
                        ["name"] = AgentLabel(row["name"]), ["value"] = row["value"]
                    })
                    .ToList(), AgentColumns, "GuestLife_AgentInfoHint")))
        };
    }

    private static TableAction ConvertToTemplate(ProxmoxApiClient api, PveResource guest)
    {
        return new TableAction
        {
            LabelKey = "GuestLife_Template", IconKey = "IconFile", IsDanger = true,
            Confirm = _ => UiText.T("GuestLife_TemplateConfirm", $"{guest.VmId} {guest.Name}"),
            Run = async (_, _) =>
            {
                // 실행 중인 게스트는 템플릿으로 바꿀 수 없다 — 서버 오류 대신 먼저 알려 준다
                if (guest.IsPoweredOn) throw new InvalidOperationException(UiText.T("GuestLife_StopFirst"));

                return await RunTaskAsync(api, api.Guests.ConvertToTemplateAsync(guest), "GuestLife_Templated");
            }
        };
    }

    /// <summary>강제로 끄고 꺼질 때까지 기다린다 — HA 가 관리하는 게스트는 끄기 작업이 요청만 남기고 먼저 끝난다.</summary>
    private static async Task StopAsync(ProxmoxApiClient api, PveResource guest)
    {
        var task = await api.WaitTaskAsync(await ForceStop.RequestAsync(api, guest));
        var status = task.Status;
        for (var i = 0; task.Succeeded && i < 30; i++)
        {
            status = await api.GetGuestCurrentStatusAsync(guest.Node, guest.Kind, guest.VmId);
            if (status == "stopped")
            {
                guest.UpdateStatus(status);
                return;
            }

            await Task.Delay(1000);
        }

        throw new InvalidOperationException(UiText.T("Guest2_StopFailed", guest.VmId, guest.Name, status));
    }

    /// <summary>보호된 게스트는 서버가 지우거나 덮어쓰지 않는다 — 끄기 전에 알린다.</summary>
    public static void EnsureUnprotected(PveResource guest, IReadOnlyDictionary<string, string> config)
    {
        if (Value(config, "protection") == "1") throw new InvalidOperationException(UiText.T("Bk_GuestProtected", guest.VmId, guest.Name));
    }

    /// <summary>끄고 나서 보낸다 — 거절되면 게스트는 꺼진 채 남으므로 까닭에 덧붙인다.</summary>
    public static async Task<string> StopThenAsync(ProxmoxApiClient api, PveResource guest, Func<Task<string>> send)
    {
        await StopAsync(api, guest);
        try
        {
            return await send();
        }
        catch (ProxmoxApiException ex)
        {
            throw new InvalidOperationException($"{ex.Message}\n{UiText.T("Bk_LeftStopped", guest.VmId, guest.Name)}", ex);
        }
    }

    private static TableAction Delete(ProxmoxApiClient api, PveResource guest)
    {
        return new TableAction
        {
            LabelKey = "GuestLife_Delete", IconKey = "IconTrash",
            Run = (_, owner) => DeleteAsync(api, guest, owner)
        };
    }

    /// <summary>삭제 — 켜져 있으면 끄고 지울지 먼저 묻고, 게스트 이름을 그대로 입력해야 지운다.</summary>
    private static async Task<string?> DeleteAsync(ProxmoxApiClient api, PveResource guest, object? owner)
    {
        EnsureUnprotected(guest, await api.GetGuestConfigAsync(guest.Node, guest.Kind, guest.VmId));
        var title = UiText.T("GuestLife_DeleteTitle", guest.VmId, guest.Name);
        var stop = guest.Status != "stopped";
        if (stop && !await AppUi.ConfirmAsync(owner, UiText.T("Guest2_StopAndDelete", guest.VmId, guest.Name),
                UiText.T("Guest2_StopAndDeleteTitle"), destructive: true))
            return null;

        var upid = string.Empty;
        // 이름을 적어 확인하는 창이라 보낼 때 다시 묻지 않는다
        var sent = await AppUi.SubmitFormAsync(owner, title,
        [
            new FormField { Key = "_note", LabelKey = "Bk_DeleteNote", Kind = FormFieldKind.Section },
            new FormField { Key = "purge", LabelKey = "GuestLife_Purge", Kind = FormFieldKind.Bool, Hint = UiText.T("Bk_PurgeHint") },
            new FormField
            {
                Key = "destroy-unreferenced-disks", LabelKey = "GuestLife_DestroyUnreferenced",
                Kind = FormFieldKind.Bool, Hint = UiText.T("Bk_UnreferencedHint")
            },
            TypeToConfirmField(expected: guest.Name)
        ], async values =>
        {
            var leftovers = values["destroy-unreferenced-disks"] == "1";
            if (leftovers && !await LeftoverDisks.ConfirmAsync(api, guest, owner))
                throw new WriteCancelledException("DELETE", $"{guest.Kind.ApiSegment()}/{guest.VmId}");

            Task<string> DestroyAsync() => api.Guests.DestroyAsync(guest, values["purge"] == "1", leftovers);
            upid = stop && guest.Status != "stopped" ? await StopThenAsync(api, guest, DestroyAsync) : await DestroyAsync();
        }, TypedMatches(guest.Name));
        return sent is null ? null : await RunTaskAsync(api, Task.FromResult(upid), "GuestLife_Deleted");
    }

    /// <summary>
    ///     안 쓰는 디스크(unusedN) 지우기 — 설정에서 빼고 저장소의 이미지도 지운다(되돌릴 수 없다). 고른 것만 지운다.
    /// </summary>
    private static TableAction UnlinkUnusedDisks(ProxmoxApiClient api, PveResource guest)
    {
        return new TableAction
        {
            LabelKey = "GuestLife_UnlinkUnused", IconKey = "IconUnlink",
            Run = async (_, owner) =>
            {
                var config = await api.GetGuestConfigAsync(guest.Node, guest.Kind, guest.VmId);
                var unused = config.Where(kv => kv.Key.Length > 6
                                               && kv.Key.StartsWith("unused", StringComparison.Ordinal)
                                               && kv.Key[6..].All(char.IsAsciiDigit))
                    .OrderBy(kv => kv.Key, StringComparer.Ordinal)
                    .Select(kv => (kv.Key, $"{kv.Key}: {kv.Value}"))
                    .ToList();
                if (unused.Count == 0) return UiText.T("GuestLife_NoUnused");

                // unlink 요청은 digest 를 받지 않는다 — 창을 연 뒤 같은 번호에 다른 디스크가 들어오면 그것을 지우게 된다
                return await SubmitTaskAsync(api, owner, UiText.T("GuestLife_UnlinkTitle", guest.VmId),
                [
                    new FormField { Key = "disks", LabelKey = "GuestLife_UnlinkPick", Kind = FormFieldKind.MultiChoice,
                        Choices = unused, Required = true, Hint = UiText.T("GuestLife_UnlinkHint") },
                    TypeToConfirmField(expected: guest.Name)
                ], values => api.Guests.UpdateConfigAsync(guest, GuestPendingConfig.FromConfig(config).AddDigest(
                    new Dictionary<string, string> { ["delete"] = values["disks"], ["background_delay"] = "5" })),
                    "GuestLife_Unlinked", TypedMatches(guest.Name));
            }
        };
    }
}
