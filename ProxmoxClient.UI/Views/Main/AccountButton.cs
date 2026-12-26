using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using ProxmoxClient.UI.Localization;
using ProxmoxClient.UI.Services;
using ProxmoxClient.UI.Views.Console;
using ProxmoxClient.UI.Views.Controls;
using ProxmoxClient.UI.Views.Shared;

namespace ProxmoxClient.UI.Views.Main;

/// <summary>메인 도구 모음의 내 계정 — 누구로 접속했는지와 내 암호·2단계 인증·API 토큰·권한, 접속한 서버의 웹 화면.</summary>
public sealed class AccountButton : Button
{
    private readonly TextBlock _name = new() { TextTrimming = TextTrimming.CharacterEllipsis };

    protected override Type StyleKeyOverride => typeof(Button);

    /// <summary>좁은 창에서는 이름을 줄이고, 더 좁으면(세로로 든 태블릿) 아이콘만 — 옆의 연결 상태가 가려지지 않게.</summary>
    protected override Size MeasureOverride(Size availableSize)
    {
        var others = TextScale.Of(370); // 이 단추의 아이콘·화살표와 연결 상태·자동 새로고침
        var room = availableSize.Width - others;
        _name.MaxWidth = room < 48 ? 0 : Math.Min(room, TextScale.Of(180));
        return base.MeasureOverride(availableSize);
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (DataContext is not MainViewModel vm) return;

        var name = vm.Session.UserDisplay;
        _name.Text = name;
        Content = _name;
        IconAssist.SetIcon(this, RowDetailSheet.Icon("IconUser"));
        IconAssist.SetDropdown(this, true);
        ToolTip.SetTip(this, L.T("Mb_AccountTip", name));

        var menu = new MenuFlyout { Placement = PlacementMode.BottomEdgeAlignedRight };
        menu.Items.Add(new MenuItem { Header = new TextBlock { Text = name }, IsEnabled = false }); // 단추에서 줄었을 수 있다
        foreach (var action in Presentation.Datacenter.AccountActions.Create(vm.Session.Api, vm.Session.Permissions))
            menu.Items.Add(ConsoleToolbar.Item(L.T(action.LabelKey), () => RunAsync(action), action.IconKey));
        menu.Items.Add(new Separator());
        var web = vm.Session.Api.ServerOrigin;
        menu.Items.Add(ConsoleToolbar.Item(L.T("Cluster_OpenWeb"), () => WebLink.OpenAsync(web), "IconExternal"));
        menu.Items.Add(ConsoleToolbar.Item(L.T("Term_CopyLink"), () => ClipboardHelper.SetTextAsync(web.OriginalString), "IconCopy"));
        menu.Items.Add(ConsoleToolbar.Item(L.T("MainWindow_01"), () => vm.LeaveServerCommand.ExecuteAsync(null), "IconSwitch"));
        Flyout = menu;
    }

    /// <summary>휴대폰의 관리 탭 — 같은 항목을 시트에서 고른다.</summary>
    public static Task ShowSheetAsync(ServerSession session)
    {
        return PhoneSheet.ChooseAsync(session.UserDisplay, Presentation.Datacenter.AccountActions.Create(session.Api, session.Permissions)
            .Select(action => PhoneSheet.Action(L.T(action.LabelKey), action.IconKey, () => RunAsync(action))).ToList());
    }

    private static async Task RunAsync(TableAction action)
    {
        try
        {
            if (await ActionRunner.RunAsync(action, null, null) is { Length: > 0 } result) AppServices.Dialogs.Toast(result);
        }
        catch (Exception ex)
        {
            await AppServices.Dialogs.AlertAsync(L.T("Error_Title"), ErrorText.Describe(ex));
        }
    }
}
