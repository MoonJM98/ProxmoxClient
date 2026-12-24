using Avalonia.Controls;
using ProxmoxClient.Core.Api;
using ProxmoxClient.Core.Models;
using ProxmoxClient.UI.Services;
using ProxmoxClient.UI.Localization;
using ProxmoxClient.UI.Views.Datacenter;
using ProxmoxClient.UI.Views.Shared;

namespace ProxmoxClient.UI.Views.Storage;

/// <summary>
///     저장소 창 — 탭은 공용 <see cref="StorageTabs" />. 여기에는 창과, 이 앱의 올리기(파일 선택기 스트림 · 진행 시트)만 둔다.
/// </summary>
public static class StorageNavigator
{
    public static NavWindow Create(ServerSession session, PveStorage storage, string? initialTabId = null)
    {
        return new NavWindow(Loc.T("StorageWindow_Title", storage.Storage, storage.Node), Tabs(session, storage, storage.Content),
            initialTabId, "storage")
        {
            Target = $"{storage.Storage} ({storage.Node})", Session = session,
            Targets = new NavTargets("Lk_OtherStorage", storage.Id,
                overview => FindItems.Storages(overview).Where(item => item.Target is PveStorage s && s.Node == storage.Node),
                (target, tab) => Create(session, (PveStorage)target, tab))
        };
    }

    /// <summary>탭 목록 — 저장소 창과 검증용 미리보기가 같이 쓴다.</summary>
    internal static List<NavTab> Tabs(ServerSession session, PveStorage storage, string content)
    {
        var (canAllocate, canBackup) = (session.Permissions.CanAllocate, session.Permissions.CanBackup);
        var restore = canAllocate || canBackup ? Guest.Tabs.BackupRestore.Action(session.Api, _ => storage.Node, canAllocate) : null;
        return StorageTabs.Tabs(session.Api, storage.Node, storage.Storage, content, session.Permissions,
                storage.PluginType is { Length: > 0 } type ? type : null, restore,
                guest => ResourceOpener.Open(session, guest, "hardware"))
            .Select(ViewSpecs.Tab).ToList();
    }

    /// <summary>파일을 고르면 올리기 창을 띄운다. 돌려주는 것은 결과 문구(고르지 않거나 닫으면 null).</summary>
    public static async Task<string?> UploadAsync(ProxmoxApiClient api, string node, string storage, string content,
        object? owner)
    {
        var kind = Loc.T(content switch { "iso" => "StorageContent_Iso", "vztmpl" => "StorageContent_Templates", _ => "St_ImportFiles" });
        var patterns = string.Join(';', TransferFields.Extensions(api, content).Select(extension => $"*{extension}"));
        if (await StorageFiles.PickUploadAsync(owner, $"{kind}|{patterns}|{Loc.T("St_AllFiles")}|*.*", Loc.T("StorageUpload_Button")) is not { } file)
            return null;

        // 선택기 스트림을 그대로 흘려 보낸다 — 임시 폴더에 복사하면 수 GB ISO 에 기기 저장 공간이 모자란다
        await using var source = await UploadSource.OfAsync(file);
        return await UploadSheet.ShowAsync(new UploadTarget(api, node, storage, content), new UploadFile(file.Name, source.Length, source.OpenAsync));
    }
}
