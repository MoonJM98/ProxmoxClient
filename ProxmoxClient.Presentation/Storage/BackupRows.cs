using System.Globalization;
using System.Text.Json;
using ProxmoxClient.Core.Api;
using ProxmoxClient.Core.Models;
using ProxmoxClient.Presentation.Shared;
using static ProxmoxClient.Presentation.Shared.FormHelpers;
using Row = System.Collections.Generic.IReadOnlyDictionary<string, string>;

namespace ProxmoxClient.Presentation.Storage;

/// <summary>백업 목록의 열과 줄 — 게스트의 백업 목록과 저장소의 백업 목록이 같이 쓴다.</summary>
public static class BackupRows
{
    /// <summary>키 지문의 앞 8바이트 — 키를 알아보기에 넉넉하다. 지문이 아니면 null.</summary>
    internal static string? KeyId(string fingerprint) => fingerprint.Length > 23 ? fingerprint[..23] : null;

    /// <param name="second">만든 시각 다음 열(저장소 또는 게스트). 휴대폰 카드의 제목이면 시각은 요약 줄로 간다.</param>
    public static IReadOnlyList<TableColumn> Columns(TableColumn second)
    {
        return
        [
            new()
            {
                Key = "ctime", HeaderKey = "BackupList_Created", Width = 140, Format = TableFormats.EpochDate,
                Mobile = second.Mobile == MobileColumn.Title ? MobileColumn.Summary : MobileColumn.Title
            },
            second,
            new() { Key = "size", HeaderKey = "Table_Size", Width = 90, Format = TableFormats.Bytes, Mobile = MobileColumn.Summary },
            new()
            {
                Key = "protected", HeaderKey = "BackupList_Protected", Width = 80, Mobile = MobileColumn.Summary,
                Format = raw => raw is "1" or "true" ? UiText.T("Bk_Protected") : string.Empty
            },
            new()
            {
                Key = "verification", HeaderKey = "Bk_Verification", Width = 100, HideWhenEmpty = true, Mobile = MobileColumn.Status,
                Format = raw => raw is "ok" or "failed" or "none" ? UiText.T("Bk_Verify_" + raw) : raw,
                Full = row => VerifiedAt(row) is { Length: > 0 } at ? UiText.T("Bk_VerifiedAt", UiText.T("Bk_Verify_" + row["verification"]), at) : null
            },
            new()
            {
                Key = "encrypted", HeaderKey = "Bk_Encryption", Width = 90, HideWhenEmpty = true, Mobile = MobileColumn.Detail,
                Format = raw => raw.Length > 0 ? UiText.T("Bk_Encrypted") : raw,
                Full = row => KeyId(Value(row, "encrypted")) is { } key ? UiText.T("Bk_EncryptedWith", key) : null
            },
            new() { Key = "notes", HeaderKey = "NodeTab_Notes", Width = 160, Mobile = MobileColumn.Summary },
            new() { Key = "format", HeaderKey = "StorageContent_Format", Width = 80, HideWhenEmpty = true, Mobile = MobileColumn.Detail },
            new() { Key = "volid", HeaderKey = "BackupList_File", Width = 0, Format = TableFormats.VolumeName, Mobile = MobileColumn.Detail }
        ];
    }

    /// <summary>최신순. 백업 서버의 검증 결과는 객체({state, upid})로 와서 두 칸으로 나누고, 아직 안 했으면 none 으로 적는다.</summary>
    public static IReadOnlyList<Row> Sorted(IEnumerable<Row> backups)
    {
        return backups.Select(backup =>
        {
            var row = new Dictionary<string, string>(backup, StringComparer.Ordinal);
            if (row.Remove("verification", out var result))
            {
                using var json = JsonDocument.Parse(result);
                foreach (var (key, field) in new[] { ("verification", "state"), ("verification-upid", "upid") })
                    if (json.RootElement.TryGetProperty(field, out var value)) row[key] = value.GetString() ?? string.Empty;
            }
            else if (Value(row, "format").StartsWith("pbs-", StringComparison.Ordinal))
            {
                row["verification"] = "none";
            }

            return row;
        }).OrderByDescending(Created).ToList();
    }

    /// <summary>백업한 게스트의 종류 — 웹 UI 와 같은 규칙(PBS 는 형식, 그 밖은 vzdump 파일 이름). 모르면 null.</summary>
    internal static ResourceKind? KindOf(Row backup)
    {
        var volume = Value(backup, "volid");
        return Value(backup, "format") switch
        {
            "pbs-vm" => ResourceKind.Qemu,
            "pbs-ct" => ResourceKind.Lxc,
            _ when volume.Contains(":backup/vzdump-qemu-") => ResourceKind.Qemu,
            _ when volume.Contains(":backup/vzdump-lxc-") || volume.Contains(":backup/vzdump-openvz-") => ResourceKind.Lxc,
            _ => null
        };
    }

    /// <summary>번호만 같은 다른 종류의 백업이 아닌가 — 지운 CT 의 번호를 VM 이 다시 쓰면 옛 백업도 같은 번호로 나온다.</summary>
    internal static bool IsOf(PveResource guest, Row backup) => KindOf(backup) is not { } kind || kind == guest.Kind;

    public static DateTimeOffset Created(Row backup)
    {
        return DateTimeOffset.FromUnixTimeSeconds(long.TryParse(Value(backup, "ctime"), CultureInfo.InvariantCulture, out var time) ? time : 0);
    }

    /// <summary>마지막으로 검증한 시각 — 모르면 빈칸.</summary>
    private static string VerifiedAt(Row backup)
    {
        return TableFormats.EpochMinutes(TableFormats.Epoch(ProxmoxApiClient.ParseUpid(Value(backup, "verification-upid")).StartTimeUtc));
    }
}
