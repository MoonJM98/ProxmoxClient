using System.Text.Json;
using ProxmoxClient.Core.Settings;
using ProxmoxClient.UI.ViewModels;

namespace ProxmoxClient.UI.Services;

/// <summary>서버(프로필)마다 기억하는 것 — 휴대폰 게스트 목록과 클러스터 합계.</summary>
public sealed record GuestListMemory
{
    public GuestSort Sort { get; init; }

    /// <summary>즐겨찾기한 게스트 번호.</summary>
    public IReadOnlyList<int> Favorites { get; init; } = [];

    /// <summary>용량 합계에 넣지 않을 스토리지(<see cref="ClusterTotals.StorageKey" />) — 새로 생긴 것은 저절로 들어간다.</summary>
    public IReadOnlyList<string> UncountedStorages { get; init; } = [];
}

/// <summary>이 기기에만 저장한다(앱 데이터 guest-list.json).</summary>
public static class GuestListStore
{
    private static string FilePath => JsonSettingsStore<object>.InAppData("guest-list.json");

    public static GuestListMemory Load(Guid profile)
    {
        return LoadAll().GetValueOrDefault(profile) ?? new GuestListMemory();
    }

    public static void Update(Guid profile, Func<GuestListMemory, GuestListMemory> change)
    {
        var all = LoadAll();
        var current = all.GetValueOrDefault(profile) ?? new GuestListMemory();
        var changed = change(current);
        if (changed == current) return;

        all[profile] = changed;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(all, UiJsonContext.Default.DictionaryGuidGuestListMemory));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // 기억하지 못할 뿐 — 지금 화면에는 그대로 적용된다
        }
    }

    private static Dictionary<Guid, GuestListMemory> LoadAll()
    {
        try
        {
            return File.Exists(FilePath)
                ? JsonSerializer.Deserialize(File.ReadAllText(FilePath), UiJsonContext.Default.DictionaryGuidGuestListMemory) ?? []
                : [];
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            return [];
        }
    }
}
