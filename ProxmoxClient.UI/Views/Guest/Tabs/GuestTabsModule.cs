using System.Runtime.CompilerServices;
using ProxmoxClient.Core.Api.Domains;
using ProxmoxClient.Core.Models;
using ProxmoxClient.UI.Platform;
using ProxmoxClient.UI.Services;
using ProxmoxClient.UI.Views.Shared;

namespace ProxmoxClient.UI.Views.Guest.Tabs;

/// <summary>
///     휴대폰의 요약 진입점과, 화면 검증 도구(tools/UiSnapshot, target "preview:guest-tabs")가 여는 탭 등록.
///     나머지 진입점은 GuestModule 이 등록한다.
/// </summary>
internal static class GuestTabsModule
{
    [ModuleInitializer]
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Usage", "CA2255",
        Justification = "검증 등록은 모듈 초기화에서 하도록 정해진 방식(porting-guide 5항)")]
    internal static void Register()
    {
        // 휴대폰의 상세 화면에는 이전·템플릿 변환·삭제와 메모·태그가 없다 — 요약 탭을 "관리" 목록 맨 위에 둔다
        FeatureRegistry.GuestFeatures.Add(new GuestFeature("summary", "Guest2_SummaryEntry", "IconList", 0,
            (session, guest) => GuestNavigator.Page(session, guest, "summary")!, _ => !PlatformInfo.IsDesktop));

        const string area = "guest-tabs";
        PreviewRegistry.Add(area, new PreviewTab("summary", "GuestTab_Summary", "IconList",
            context => new SummaryTab(context.Api, context.Vm, [])));
        PreviewRegistry.Add(area, new PreviewTab("monitor", "GuestTab_Monitor", "IconTerminal",
            context => new MonitorTab(context.Api, context.Vm)));
        PreviewRegistry.Add(area, new PreviewTab("options", "GuestTab_Options", "IconSettings",
            context => OptionsFor(context, context.Vm)));
        PreviewRegistry.Add(area, new PreviewTab("snapshots", "GuestTab_Snapshots", "IconCamera",
            context => new SnapshotsTab(context.Api, context.Vm)));
        PreviewRegistry.Add(area, new PreviewTab("backup", "GuestTab_Backup", "IconDatabase",
            context => new BackupView(context.Api, context.Vm, context.Permissions.CanAllocate)));
        // 지금 백업은 위 "백업" 탭의 두 번째 칸 — 검증 캡처를 위해 따로도 연다
        PreviewRegistry.Add(area, new PreviewTab("backup-now", "BackupList_Now", "IconDatabase",
            context => new BackupTab(context.Api, context.Vm)));
        PreviewRegistry.Add(area, new PreviewTab("tasks", "GuestTab_Tasks", "IconArchive",
            context => new TasksTab(
                () => context.Api.GetNodeTasksAsync(context.Vm.Node, vmid: context.Vm.VmId),
                "TasksTab_Hint", "TasksTab_Empty", context.Api)));
        PreviewRegistry.Add(area, new PreviewTab("ct-options", "GuestTab_Options", "IconSettings",
            context => OptionsFor(context, context.Ct)));
    }

    /// <summary>게스트 설정 옵션 탭 — 게스트 종류에 맞는 항목만, 저장·되돌리기는 게스트 설정 API 로.</summary>
    private static OptionsTab OptionsFor(PreviewContext context, PveResource guest)
    {
        var api = context.Api;
        var node = guest.Node;
        var kind = guest.Kind;
        var vmid = guest.VmId;
        return new OptionsTab(
            GuestOptions.For(kind),
            () => api.GetGuestPendingAsync(node, kind, vmid),
            changes => api.UpdateGuestConfigAsync(node, kind, vmid, FormHelpers.UpdateForm(changes)),
            keys => api.RevertGuestPendingAsync(node, kind, vmid, keys),
            null,
            api.Guests.Feature(nameof(GuestsApi.SetConfigAsync)));
    }
}
