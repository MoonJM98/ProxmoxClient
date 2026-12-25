using ProxmoxClient.App.Localization;
using ProxmoxClient.Core.Api;

namespace ProxmoxClient.App.Views.Storage;

/// <summary>저장소 요약 표 — 이름과 값.</summary>
internal static class StorageSummary
{
    private static readonly IReadOnlyList<TableColumn> Columns =
    [
        new() { Key = "name", HeaderKey = "Table_Name", Width = 180 },
        new() { Key = "value", HeaderKey = "NodeSubscription_Value", Width = 0 }
    ];

    private static readonly (string Key, string LabelKey, Func<string, string>? Format)[] Fields =
    [
        ("type", "Table_Type", null), ("active", "StorageSummary_Active", YesNo),
        ("enabled", "Table_Enabled", YesNo), ("shared", "Table_Shared", YesNo),
        ("content", "Table_Content", null), ("total", "StorageSummary_Total", TableFormats.Bytes),
        ("used", "NodeDisks_Used", TableFormats.Bytes), ("avail", "NodeDisks_Free", TableFormats.Bytes)
    ];

    public static TableSpec Create(ProxmoxApiClient api, string node, string storage)
    {
        return new TableSpec(async () =>
        {
            var status = await api.Storage.StatusAsync(node, storage);
            return Fields.Where(f => status.GetValueOrDefault(f.Key) is { Length: > 0 })
                .Select(f => (IReadOnlyDictionary<string, string>)new Dictionary<string, string>
                {
                    ["name"] = Loc.T(f.LabelKey),
                    ["value"] = f.Format is { } format ? format(status[f.Key]) : status[f.Key]
                })
                .ToList();
        }, Columns, "StorageSummary_Hint");
    }

    /// <summary>글자 칸이라 체크 표시 대신 예/아니요로.</summary>
    private static string YesNo(string raw) => Loc.T(raw is "1" or "true" ? "GuestOptions_Yes" : "GuestOptions_No");
}
