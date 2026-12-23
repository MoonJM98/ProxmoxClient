using ProxmoxClient.Presentation.Shared;
using ProxmoxClient.Core.Api;
using ProxmoxClient.Core.Models;
using static ProxmoxClient.Presentation.Shared.ActionHelpers;
using static ProxmoxClient.Presentation.Shared.FormHelpers;

namespace ProxmoxClient.Presentation.Datacenter;

/// <summary>접근 제어 부가 기능 — 2단계 인증 목록, 사용자 정의 역할.</summary>
internal static class AccessExtras
{
    public static IReadOnlyList<TableColumn> TfaColumns { get; } =
    [
        new() { Key = "userid", HeaderKey = "Table_UserId", Width = 150 },
        new() { Key = "type", HeaderKey = "Table_Type", Width = 90, Format = TfaState.TypeName },
        new() { Key = "description", HeaderKey = "Table_Description", Width = 0, MobileText = CardText.TfaDescription },
        // enable 이 없으면 켜진 상태(서버 기본값)
        new() { Key = "enable", HeaderKey = "Table_Enabled", Width = 60, Format = TableFormats.EnabledFlag, Mobile = MobileColumn.Status },
        TfaState.LockColumn,
        new() { Key = "created", HeaderKey = "DcTfa_Created", Width = 140, Format = TableFormats.EpochDate,
            MobileText = CardText.Named("created", "DcTfa_Created", TableFormats.EpochMinutes) }
    ];

    // ------------------------------------------------------------ 2단계 인증

    /// <summary>등록된 2단계 인증 항목 — 켜기/끄기와 삭제(새 항목 등록은 <see cref="TfaRegistration" />).</summary>
    public static IReadOnlyList<TableAction> TfaActions(ProxmoxApiClient api)
    {
        FormField Password() => new()
        {
            Key = "password", LabelKey = "DcUsers_MyPassword", Kind = FormFieldKind.Password
        };

        return
        [
            // 수정 — 설명과 사용 여부(웹 UI 의 TFA 편집 창). 서버는 root@pam 이 아니면 내 암호를 요구한다
            new TableAction
            {
                LabelKey = "Action_Edit", IconKey = "IconPencil", NeedsSelection = true,
                AppliesTo = row => Value(row, "type") != "recovery", BlockedKey = "Sec_RecoveryReadOnly",
                Run = (row, owner) => SubmitAsync(owner, UiText.T("DcTfa_ToggleTitle", row!["userid"], row["id"]),
                [
                    new FormField { Key = "description", LabelKey = "Table_Description",
                        Initial = Value(row, "description") },
                    new FormField { Key = "enable", LabelKey = "Table_Enabled", Kind = FormFieldKind.Bool,
                        Initial = Value(row, "enable") is "0" or "false" ? "0" : "1" },
                    Password()
                ], values =>
                {
                    var form = new Dictionary<string, string>(values);
                    if (form["password"].Length == 0) form.Remove("password");
                    return api.Tfa.UpdateAsync(row["userid"], row["id"], form);
                }, "DcTfa_Toggled", titleIsKey: false)
            },
            // 서버는 root@pam 이 아니면 내 암호를 요구한다 — DELETE 는 본문이 없어 웹 UI 처럼 주소(HTTPS)에 싣는다
            new TableAction
            {
                LabelKey = "Action_Delete", IconKey = "IconTrash", NeedsSelection = true,
                Run = (row, owner) => SubmitAsync(owner, UiText.T("DcTfa_DeleteConfirm", row!["userid"], row["id"]),
                    [Password()], values => api.Tfa.DeleteAsync(row["userid"], row["id"], values["password"]),
                    "DcTfa_Deleted", titleIsKey: false)
            }
        ];
    }

    // ------------------------------------------------------------ 역할

    public static IReadOnlyList<TableAction> RoleActions(ProxmoxApiClient api)
    {
        return
        [
            new TableAction
            {
                LabelKey = "Action_Add", IconKey = "IconPlus", Run = (_, owner) => EditRoleAsync(api, null, owner)
            },
            new TableAction
            {
                LabelKey = "Action_Edit", IconKey = "IconPencil", NeedsSelection = true,
                AppliesTo = IsCustom, BlockedKey = "DcRoles_BuiltInReadOnly",
                Run = (row, owner) => EditRoleAsync(api, row, owner)
            },
            DeleteAction(row => UiText.T("DcRoles_DeleteConfirm", row["roleid"]),
                row => api.Access.DeleteRoleAsync(row["roleid"]), "DcRoles_Deleted", IsCustom, "DcRoles_BuiltInReadOnly")
        ];
    }

    private static bool IsCustom(IReadOnlyDictionary<string, string> role) => Value(role, "special") is not ("1" or "true");

    /// <summary>역할 추가/편집 — 권한은 Administrator 역할이 가진 전체 목록에서 고른다.</summary>
    private static async Task<string?> EditRoleAsync(ProxmoxApiClient api, IReadOnlyDictionary<string, string>? row,
        object? owner)
    {
        var allPrivileges = (await api.Access.GetRoleAsync("Administrator")).Keys
            .Order(StringComparer.Ordinal)
            .Select(p => (p, p))
            .ToList();

        var fields = new List<FormField>();
        if (row is null) fields.Add(new FormField { Key = "roleid", LabelKey = "Table_Name", Required = true });
        fields.Add(new FormField
        {
            Key = "privs", LabelKey = "Table_Privileges", Kind = FormFieldKind.MultiChoice, Choices = allPrivileges,
            Initial = row is null ? string.Empty : Value(row, "privs").Replace(" ", "")
        });

        var title = row is null ? UiText.T("DcRoles_AddTitle") : UiText.T("DcRoles_EditTitle", row["roleid"]);
        return await SubmitAsync(owner, title, fields, values => row is null
                ? api.Access.CreateRoleAsync(NonEmpty(values))
                : api.Access.UpdateRoleAsync(row["roleid"],
                    new Dictionary<string, string> { ["privs"] = values["privs"] }),
            row is null ? "DcRoles_Added" : "DcRoles_Updated", titleIsKey: false,
            validate: values => values["privs"].Length == 0 ? UiText.T("DcRoles_NeedPrivs") : null);
    }
}
