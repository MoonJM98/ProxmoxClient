using System.Runtime.CompilerServices;
using ProxmoxClient.Core.Api;
using ProxmoxClient.Core.Models;
using ProxmoxClient.UI.Services;

namespace ProxmoxClient.UI.Views.Guest;

/// <summary>게스트의 상태·사용량을 새로 읽어 <see cref="PveResource" /> 에 넣는다 — 머리글·요약·하드웨어가 한 번 읽은 것을 함께 쓴다.</summary>
internal static class GuestStatus
{
    /// <summary>이보다 최근에 읽은 것은 다시 읽지 않는다 — 가장 잦은 화면의 간격(5초)보다 짧게.</summary>
    private const int FreshMs = 4000;

    private static readonly ConditionalWeakTable<PveResource, Reading> Readings = [];

    private sealed record Reading(Task<bool> Result, long At);

    /// <param name="now">방금 바꾼 것이 보이게 꼭 다시 읽는다.</param>
    /// <returns>지워진 게스트면 false.</returns>
    public static Task<bool> RefreshAsync(ProxmoxApiClient api, PveResource guest, bool now = false)
    {
        if (!now && Readings.TryGetValue(guest, out var last) && (!last.Result.IsCompleted ||
                last.Result.IsCompletedSuccessfully && Environment.TickCount64 - last.At < FreshMs))
            return last.Result;

        var reading = new Reading(ReadAsync(api, guest), Environment.TickCount64);
        Readings.AddOrUpdate(guest, reading);
        return reading.Result;
    }

    /// <summary>못 읽으면 전에 읽은 상태로 둔다.</summary>
    public static async Task TryRefreshAsync(ProxmoxApiClient api, PveResource guest)
    {
        try
        {
            await RefreshAsync(api, guest);
        }
        catch (Exception ex)
        {
            PresentationLog.Warn($"[게스트] {guest.VmId} 상태 조회 실패: {ex.Message}");
        }
    }

    /// <summary>클러스터 목록의 상태는 몇 초 늦으므로 상태만 게스트에 직접 묻는다.</summary>
    private static async Task<bool> ReadAsync(ProxmoxApiClient api, PveResource guest)
    {
        var resources = await api.GetClusterResourcesAsync();
        if (resources.FirstOrDefault(r => r.Id == guest.Id) is not { } fresh) return false;

        try
        {
            if (await api.GetGuestCurrentStatusAsync(fresh.Node, fresh.Kind, fresh.VmId) is { Length: > 0 } status) guest.HoldStatus(status);
        }
        finally
        {
            guest.CopyFrom(fresh); // 노드가 꺼져 못 읽어도 목록의 상태(알 수 없음)는 보인다
        }

        return true;
    }
}
