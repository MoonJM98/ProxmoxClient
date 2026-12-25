using System.Text;
using ProxmoxClient.Core.Api;
using ProxmoxClient.Core.Api.Domains;
using ProxmoxClient.UI.Localization;
using ProxmoxClient.UI.Views.Shared;
using static ProxmoxClient.Presentation.Shared.FormHelpers;
using Row = System.Collections.Generic.IReadOnlyDictionary<string, string>;

namespace ProxmoxClient.UI.Views.Storage;

/// <summary>
///     PBS 백업 속 파일 복원(웹 UI 의 File Restore) — 백업 안을 폴더처럼 둘러보고(두 번 눌러 들어가기·위로),
///     고른 파일이나 폴더를 받는다. 경로는 서버가 준 base64 값을 그대로 쓴다.
/// </summary>
internal static class FileRestoreBrowser
{
    /// <summary>맨 위 경로 — 서버 규칙상 base64 가 아닌 "/" 그대로.</summary>
    private const string Root = "/";

    private const int MaxRetries = 10;
    private static readonly TimeSpan RetryEvery = TimeSpan.FromSeconds(3);

    private static readonly IReadOnlyList<TableColumn> Columns =
    [
        new() { Key = "text", HeaderKey = "Table_Name", Width = 0 },
        new() { Key = "kind", HeaderKey = "Table_Type", Width = 90 },
        new() { Key = "size", HeaderKey = "Table_Size", Width = 100, Format = TableFormats.Bytes },
        new() { Key = "mtime", HeaderKey = "FileRestore_Modified", Width = 150, Format = TableFormats.EpochMinutes }
    ];

    /// <param name="place">이 줄의 백업이 있는 노드와 저장소.</param>
    public static TableAction Create(ProxmoxApiClient api, Func<Row, (string Node, string Storage)> place)
    {
        return new TableAction
        {
            LabelKey = "FileRestore_Action", IconKey = "IconFolder", NeedsSelection = true,
            AppliesTo = row => Value(row, "format").StartsWith("pbs-", StringComparison.Ordinal), BlockedKey = "FileRestore_PbsOnly",
            Run = (row, owner) =>
            {
                var (node, storage) = place(row!);
                var volume = row!["volid"];
                // 저장소 이름까지 적으면 휴대폰에서 정작 언제의 백업인지가 잘린다
                return Task.FromResult(TableWindow.ShowModal(owner, Loc.T("FileRestore_Title", volume[(volume.IndexOf('/') + 1)..]),
                    Browser(api, node, storage, volume)));
            }
        };
    }

    private static TableTab Browser(ProxmoxApiClient api, string node, string storage, string volume)
    {
        var trail = new Stack<string>(); // 지나온 경로(위로 가기용)
        var current = Root;
        string? next = null; // 들어가려는 폴더 — 목록을 읽은 뒤에야 current 로 확정한다
        var goingUp = false;
        TableTab? tab = null;

        async Task<IReadOnlyList<Row>> LoadAsync()
        {
            try
            {
                var rows = await WhenReadyAsync(tab!, () => api.Storage.FileRestoreListAsync(node, storage, volume, next ?? current));
                if (goingUp) trail.Pop();
                else if (next is not null) trail.Push(current);
                current = next ?? current;
                if (current != Root) tab!.Say(Loc.T("FileRestore_Location", Display(current)));
                return rows.Select(r => (Row)new Dictionary<string, string>(r)
                    {
                        ["kind"] = KindLabel(Value(r, "type"))
                    })
                    .ToList();
            }
            finally
            {
                next = null; // 실패하면 제자리(보이는 목록과 경로가 어긋나지 않게)
                goingUp = false;
            }
        }

        // 두 번 누르면 들어간다 — WPF 는 열고 나서 목록을 다시 읽었으므로 여기서도 다시 읽는다
        void Open(Row row)
        {
            if (IsLeaf(row)) return; // 파일은 들어갈 수 없다 — 받기 버튼으로
            next = Value(row, "filepath");
            _ = tab?.ReloadAsync();
        }

        tab = new TableTab(LoadAsync, Columns, "FileRestore_Hint",
        [
            new TableAction
            {
                LabelKey = "FileRestore_Up", IconKey = "IconArrowUp",
                Run = (_, _) =>
                {
                    if (trail.Count == 0) return Task.FromResult<string?>(Loc.T("FileRestore_AtTop"));
                    next = trail.Peek();
                    goingUp = true;
                    return Task.FromResult<string?>(Loc.T("FileRestore_Location", Display(next)));
                }
            },
            new TableAction
            {
                LabelKey = "FileRestore_Download", IconKey = "IconDownload", NeedsSelection = true,
                AppliesTo = row => Value(row, "type") is "f" or "h" or "d", BlockedKey = "Rs_NotDownloadable",
                Run = (row, owner) => DownloadAsync(api, node, storage, volume, row!, owner)
            }
        ], open: (row, _) => Open(row))
        {
            TapOpens = true, OpenableIf = row => !IsLeaf(row) // 폴더는 누르면 들어가고, 파일은 누르면 내려받기 시트
        };
        return tab;
    }

    /// <summary>가상 머신 백업은 복원용 가상 머신이 다 뜰 때까지 서버가 503 으로 답한다 — 준비될 때까지 다시 묻는다.</summary>
    private static async Task<IReadOnlyList<Row>> WhenReadyAsync(TableTab tab, Func<Task<IReadOnlyList<Row>>> read)
    {
        try
        {
            for (var attempt = 1;; attempt++)
            {
                try
                {
                    return await read();
                }
                catch (ProxmoxApiException ex) when (ex.StatusCode == 503 && attempt <= MaxRetries)
                {
                    tab.Say(Loc.T("Rs_Preparing", attempt, MaxRetries));
                    await Task.Delay(RetryEvery);
                    if (!tab.IsLoaded) throw; // 화면을 떠났다
                }
            }
        }
        finally
        {
            tab.Say(null);
        }
    }

    private static Task<string?> DownloadAsync(ProxmoxApiClient api, string node, string storage, string volume, Row row, object? owner)
    {
        var name = Value(row, "text").Trim('/');
        var canTar = api.Storage.Feature(nameof(StorageApi.FileRestoreDownloadAsync), "tar").IsAvailable;
        return RestoreDownloadSheet.ShowAsync(owner, new RestoreEntry(name.Length == 0 ? "restore" : name, Value(row, "type") == "d",
            long.TryParse(Value(row, "size"), out var size) ? size : 0, canTar,
            (tar, file, progress, ct) => api.Storage.FileRestoreDownloadAsync(node, storage, volume, Value(row, "filepath"), tar, file, progress, ct)));
    }

    /// <summary>base64 경로를 사람이 읽는 경로로(읽지 못하면 그대로).</summary>
    private static string Display(string path)
    {
        if (path == Root) return Root;
        try
        {
            return Encoding.UTF8.GetString(Convert.FromBase64String(path));
        }
        catch (FormatException)
        {
            return path;
        }
    }

    private static bool IsLeaf(Row row)
    {
        return Value(row, "leaf") is "1" or "true" || Value(row, "type") == "f";
    }

    private static string KindLabel(string type)
    {
        return type switch
        {
            "d" => Loc.T("FileRestore_Dir"),
            "f" => Loc.T("FileRestore_File"),
            "l" or "h" => Loc.T("FileRestore_Link"),
            "v" => Loc.T("FileRestore_Volume"),
            _ => type
        };
    }
}
