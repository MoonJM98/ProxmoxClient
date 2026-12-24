using Avalonia.Controls;
using Avalonia.Media;
using ProxmoxClient.UI.Localization;

namespace ProxmoxClient.UI.Views.Shared;

/// <summary>권한이 모자란 단추·칸 — 끄고 까닭을 툴팁으로 보인다(표의 작업은 <see cref="TableAction.Lacks" />).</summary>
internal static class PrivilegeTip
{
    /// <param name="lacking">모자란 권한의 이름. 없으면(null) 아무것도 하지 않는다.</param>
    public static void DisableWithout(this Control control, string? lacking)
    {
        if (lacking is null) return;

        control.IsEnabled = false;
        ToolTip.SetTip(control, L.T("Rs_NeedsPrivilege", lacking));
        ToolTip.SetShowOnDisabled(control, true);
    }

    /// <summary>손가락으로는 꺼진 단추의 툴팁을 볼 수 없는 화면에 두는 글.</summary>
    public static TextBlock Line(string lacking) => new()
    {
        Text = L.T("Rs_NeedsPrivilege", lacking), Classes = { "subtle" }, TextWrapping = TextWrapping.Wrap, TextTrimming = TextTrimming.None
    };
}
