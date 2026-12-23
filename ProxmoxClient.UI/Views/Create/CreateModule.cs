using System.Runtime.CompilerServices;
using ProxmoxClient.Core.Models;
using ProxmoxClient.UI.Localization;
using ProxmoxClient.UI.Platform;
using ProxmoxClient.UI.Services;
using ProxmoxClient.UI.ViewModels;
using ProxmoxClient.UI.Views.Guest;
using ProxmoxClient.UI.Views.Settings;

namespace ProxmoxClient.UI.Views.Create;

/// <summary>
///     VM·CT 만들기 마법사의 진입점(클러스터 "관리" 목록)과 검증용 미리보기(tools/UiSnapshot, target "preview:create").
///     WPF 의 "만들기" 메뉴와 같은 순서(VM 10 · CT 20)·같은 문구 키를 쓴다.
///     실제 만들기는 화면 안의 "만들기"가 보내며, 그 POST 는 평소 확인 절차(WriteConfirmation)를 거친다.
/// </summary>
internal static class CreateModule
{
    [ModuleInitializer]
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Usage", "CA2255",
        Justification = "포팅 가이드가 정한 등록 방식 — 검증 도구가 모듈 로드 때 미리보기를 찾는다.")]
    internal static void Register()
    {
        FeatureRegistry.ClusterFeatures.Add(new ClusterFeature("create-vm", "Wz_CreateVm", "IconPlus", 10, OpenVmAsync));
        FeatureRegistry.ClusterFeatures.Add(new ClusterFeature("create-ct", "Wz_CreateCt", "IconPlus", 20, OpenCtAsync));

        PreviewRegistry.Add("create", new PreviewTab("vm", "Wz_CreateVm", "IconPlus", ctx => VmWizard.Create(ctx.Session)));
        PreviewRegistry.Add("create", new PreviewTab("ct", "Wz_CreateCt", "IconPlus", ctx => CtWizard.Create(ctx.Session)));
    }

    /// <summary>[만들기] 메뉴에 둘 것 — 앱 설정은 "관리" 항목이라 뺀다.</summary>
    public static IReadOnlyList<ClusterFeature> Entries => FeatureRegistry.ClusterFeatures
        .Where(f => f.Id != SettingsModule.AppSettingsFeatureId).OrderBy(f => f.Order).ToList();

    /// <param name="node">먼저 고를 노드 — 꺼져 있거나 null 이면 여유 메모리가 가장 큰 노드.</param>
    public static Task OpenVmAsync(ServerSession session, string? node)
    {
        return AppServices.Navigator.PushViewAsync(L.T("Wz_CreateVm"), VmWizard.Create(session, node));
    }

    /// <inheritdoc cref="OpenVmAsync" />
    public static Task OpenCtAsync(ServerSession session, string? node)
    {
        return AppServices.Navigator.PushViewAsync(L.T("Wz_CreateCt"), CtWizard.Create(session, node));
    }

    /// <summary>만든 게스트의 화면 — 이어서 켜고 콘솔에서 설치한다.</summary>
    public static Task OpenGuestAsync(ServerSession session, PveResource guest)
    {
        return PlatformInfo.IsDesktop
            ? AppServices.Navigator.PushViewAsync($"{guest.VmId} · {guest.Name}", GuestNavigator.Create(session, guest, "summary"))
            : AppServices.Navigator.PushAsync(new GuestDetailViewModel(session, guest));
    }
}
