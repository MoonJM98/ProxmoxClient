using System.Text.RegularExpressions;
using ProxmoxClient.Core.Api;
using ProxmoxClient.Presentation.Shared;
using static ProxmoxClient.Presentation.Shared.FormHelpers;
using Row = System.Collections.Generic.IReadOnlyDictionary<string, string>;

namespace ProxmoxClient.Presentation.Storage;

/// <summary>Proxmox 가 제공하는 CT 템플릿 — 찾기와 분류가 있는 목록에서 골라 저장소로 받는다.</summary>
internal static class CtTemplates
{
    /// <summary>서버가 나눈 분류와 그 이름 — 이 순서로 늘어놓는다.</summary>
    private static readonly IReadOnlyList<(string Section, string LabelKey)> Sections =
        [("system", "Rs_SectionSystem"), ("turnkeylinux", "Rs_SectionTurnkey"), ("mail", "Rs_SectionMail")];

    private static readonly IReadOnlyList<TableColumn> Columns =
    [
        new() { Key = "package", HeaderKey = "Table_Name", Width = 220, Mobile = MobileColumn.Title },
        new() { Key = "version", HeaderKey = "NodeApt_Version", Width = 90, Mobile = MobileColumn.Summary },
        new() { Key = "section", HeaderKey = "Rs_Section", Width = 100, Format = SectionName, Mobile = MobileColumn.Detail },
        new() { Key = "architecture", HeaderKey = "Rs_Architecture", Width = 80, HideWhenEmpty = true, Mobile = MobileColumn.Detail },
        new()
        {
            Key = "_have", HeaderKey = "Rs_TemplateHave", Width = 60, HideWhenEmpty = true, Mobile = MobileColumn.Chip,
            MobileText = row => Value(row, "_have") is { Length: > 0 } have ? have : Value(row, "_foreign")
        },
        new() { Key = "headline", HeaderKey = "Table_Description", Width = 0, Mobile = MobileColumn.Summary }
    ];

    public static TableAction Action(ProxmoxApiClient api, string node, string storage)
    {
        return new TableAction
        {
            LabelKey = "StorageTemplates_Button", IconKey = "IconBox",
            Run = (_, owner) => DownloadAsync(api, node, storage, owner)
        };
    }

    private static async Task<string?> DownloadAsync(ProxmoxApiClient api, string node, string storage, object? owner)
    {
        var architecture = string.Empty;
        var picked = await AppUi.PickAsync(owner, UiText.T("Rs_TemplatesTitle", storage), pick => new TableSpec(LoadAsync, Columns, "Rs_TemplatesHint",
        [
            new TableAction
            {
                LabelKey = "FileRestore_Download", IconKey = "IconDownload", NeedsSelection = true, IsDefault = true,
                AppliesTo = row => Value(row, "_have").Length == 0, BlockedKey = "Rs_TemplateHere",
                Confirm = row => UiText.T("Rs_TemplateConfirm", Value(row!, "template"), storage)
                                 + (Value(row!, "_foreign") is { Length: > 0 } foreign ? "\n\n" + UiText.T("Rs_TemplateForeign", foreign, architecture) : ""),
                Run = (row, _) =>
                {
                    pick(row!);
                    return Task.FromResult<string?>(null);
                }
            }
        ], filterable: true)
        {
            RowFilters = [new("Cluster_FilterAll", _ => true), ..Sections.Select(s => new RowFilter(s.LabelKey, row => Value(row, "section") == s.Section))],
            Hidden = ("Rs_AllArchitectures", row => Value(row, "_foreign").Length > 0)
        });
        if (picked is null) return null;

        using var flow = AppUi.BeginWrite(UiText.T("StorageTemplates_Button"), confirmed: true); // 고를 때 물었다
        return await RunTaskAsync(api, api.Storage.DownloadTemplateAsync(node, storage, picked["template"]), "StorageTemplates_Done");

        async Task<IReadOnlyList<Row>> LoadAsync()
        {
            var templates = api.Storage.TemplatesAsync(node);
            var here = api.Storage.ContentAsync(node, storage, "vztmpl");
            try
            {
                architecture = Architecture((await api.GetNodeStatusAsync(node)).Machine);
            }
            catch (ProxmoxApiException ex)
            {
                PresentationLog.Warn($"[템플릿] 노드의 CPU 종류를 읽지 못함(모두 보인다): {ex.Message}");
            }

            return Rows(await templates, await here, architecture);
        }
    }

    /// <summary>
    ///     분류 · 이름 순, 같은 이름은 새 버전이 먼저. 이 저장소에 있는 것(_have)과 노드의 CPU 에서 바로 돌지 않는 것(_foreign —
    ///     어느 쪽이든 CPU 를 모르면 비운다)을 표시한다.
    /// </summary>
    internal static IReadOnlyList<Row> Rows(IReadOnlyList<Row> templates, IReadOnlyList<Row> here, string architecture)
    {
        var files = here.Select(file => TableFormats.VolumeName(Value(file, "volid"))).ToHashSet(StringComparer.Ordinal);
        return templates
            .OrderBy(t => Sections.TakeWhile(s => s.Section != Value(t, "section")).Count())
            .ThenBy(t => Value(t, "package"), StringComparer.OrdinalIgnoreCase)
            // 숫자의 자릿수를 맞춰야 12.12 가 12.7 보다 새것이 된다
            .ThenByDescending(t => Regex.Replace(Value(t, "version"), @"\d+", digits => digits.Value.PadLeft(12, '0')), StringComparer.OrdinalIgnoreCase)
            .Select(Row (t) => new Dictionary<string, string>(t)
            {
                ["_have"] = files.Contains(Value(t, "template")) ? UiText.T("Rs_TemplateHave") : "",
                ["_foreign"] = architecture.Length > 0 && Value(t, "architecture") != architecture ? Value(t, "architecture") : ""
            })
            .ToList();
    }

    /// <summary>커널이 말하는 이름(uname -m) → 템플릿 목록이 쓰는 이름.</summary>
    internal static string Architecture(string machine) => machine switch
    {
        "x86_64" => "amd64",
        "aarch64" => "arm64",
        _ => machine
    };

    private static string SectionName(string section)
    {
        return Sections.FirstOrDefault(s => s.Section == section).LabelKey is { } key ? UiText.T(key) : section;
    }
}
