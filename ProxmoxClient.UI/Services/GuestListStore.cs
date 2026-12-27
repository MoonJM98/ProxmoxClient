using System.Text.Json;
using Avalonia.Threading;
using ProxmoxClient.Core.Settings;
using ProxmoxClient.UI.ViewModels;

namespace ProxmoxClient.UI.Services;

/// <summary>
///     서버(프로필)마다 기억하는 것 — 게스트 목록의 모습, 클러스터 합계, 마지막으로 보던 자리.
///     목록은 set 이어야 한다. init 이면 파일에 없는 항목(그 뒤에 생긴 것)이 빈 목록이 아니라 null 로 읽힌다.
/// </summary>
public sealed record GuestListMemory
{
    /// <summary>휴대폰 목록의 정렬 — PC 표의 정렬은 앱 설정에 있다.</summary>
    public GuestSort Sort { get; init; }

    public GuestGrouping Grouping { get; init; }

    /// <summary>접은 묶음(<see cref="GuestGroup.Key" />).</summary>
    public IReadOnlyList<string> Collapsed { get; set; } = [];

    /// <summary>즐겨찾기한 게스트 번호.</summary>
    public IReadOnlyList<int> Favorites { get; set; } = [];

    /// <summary>첫 화면에서 보던 탭(PC 는 위쪽, 휴대폰은 아래쪽 탭의 순번).</summary>
    public int Section { get; init; }

    /// <summary>PC 첫 화면에서 고른 게스트 번호.</summary>
    public int? Guest { get; init; }

    /// <summary>관리 창의 종류(qemu·lxc·node·storage·datacenter)마다 보던 메뉴.</summary>
    public IReadOnlyDictionary<string, string> Tabs { get; set; } = new Dictionary<string, string>();

    /// <summary>이미 본 실패한 작업(UPID) — 첫 화면은 그 뒤에 생긴 것만 알린다.</summary>
    public IReadOnlyList<string> SeenFailures { get; set; } = [];

    /// <summary>용량 합계에 넣지 않을 스토리지(<see cref="ClusterTotals.StorageKey" />) — 새로 생긴 것은 저절로 들어간다.</summary>
    public IReadOnlyList<string> UncountedStorages { get; set; } = [];
}

/// <summary>서버마다 기억하는 것을 이 기기에만 저장한다(앱 데이터 guest-list.json).</summary>
public static class GuestListStore
{
    private static string FilePath => JsonSettingsStore<object>.InAppData("guest-list.json");

    public static GuestListMemory Load(Guid profile)
    {
        return LoadAll().GetValueOrDefault(profile) ?? new GuestListMemory();
    }

    /// <summary>화면을 넘기며 바뀌는 자리 — 새 화면을 먼저 그린 뒤 적는다.</summary>
    public static void Remember(Guid profile, Func<GuestListMemory, GuestListMemory> change)
    {
        Dispatcher.UIThread.Post(() => Update(profile, change), DispatcherPriority.Background);
    }

    public static void Update(Guid profile, Func<GuestListMemory, GuestListMemory> change)
    {
        var all = LoadAll();
        var current = all.GetValueOrDefault(profile) ?? new GuestListMemory();
        var changed = change(current);
        if (changed == current) return;

        all[profile] = changed;
        Save(all);
    }

    /// <summary>서버를 지울 때 함께 지운다.</summary>
    public static void Remove(Guid profile)
    {
        var all = LoadAll();
        if (all.Remove(profile)) Save(all);
    }

    private static void Save(Dictionary<Guid, GuestListMemory> all)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            // 자주 적는다 — 적다가 꺼져도 앞의 것(즐겨찾기 등)이 남게 따로 적어 바꿔 끼운다
            var written = FilePath + ".tmp";
            File.WriteAllText(written, JsonSerializer.Serialize(all, UiJsonContext.Default.DictionaryGuidGuestListMemory));
            File.Move(written, FilePath, overwrite: true);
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
