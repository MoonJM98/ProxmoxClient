using Avalonia.Controls;
using Avalonia.LogicalTree;
using ProxmoxClient.Core.Api;
using ProxmoxClient.Core.Files;
using ProxmoxClient.Core.Models;
using ProxmoxClient.UI.Localization;
using ProxmoxClient.UI.Platform;
using ProxmoxClient.UI.Views.Controls;
using ProxmoxClient.UI.Views.Shared;
using ProxmoxClient.UI.Views.Storage;

namespace ProxmoxClient.UI.Views.Files;

/// <summary>
///     게스트 파일 화면 — WPF GuestFilesWindow(콘솔 창에 딸린 창)를 화면 페이지로 옮긴 것. 처음 보일 때 연결하고,
///     페이지를 닫을 때 정리한다(관리 창의 다른 탭을 보거나 SFTP 설정 화면이 위에 떠도 연결을 둔다).
/// </summary>
public sealed class GuestFilesWindow : UserControl
{
    private readonly GuestFileConnections _connections;
    private readonly PveResource _guest;
    private readonly Button _method = new() { Content = Loc.T("Guest2_FilesMethod") };
    private readonly GuestFilesPanel _panel;
    private Page? _page;
    private bool _readsApproved;

    private GuestFilesWindow(ProxmoxApiClient api, PveResource guest, bool defaultSftp, bool skipAgentApproval)
    {
        _guest = guest;
        _connections = new GuestFileConnections(api, guest, defaultSftp);
        _readsApproved = skipAgentApproval;
        IconAssist.SetDropdown(_method, true);
        ToolTip.SetTip(_method, Loc.T("Guest2_FilesMethod"));
        _panel = new GuestFilesPanel(_method);
        _panel.Attach(OpenAsync);
        Content = _panel;
        AttachedToVisualTree += async (_, _) =>
        {
            if (_page is not null) return; // 다른 탭이나 위에 떴던 화면에서 돌아왔다 — 연결은 그대로다

            _page = this.FindLogicalAncestorOfType<Page>()!;
            _page.NavigatedFrom += (_, e) =>
            {
                if (e.NavigationType != NavigationType.Push) _panel.Close();
            };
            await _panel.ShowAsync();
        };
    }

    private async Task<IGuestFileSystem> OpenAsync(CancellationToken ct)
    {
        var transport = (await _connections.LoadAsync()).EffectiveTransport;
        ShowMethod(transport);
        if (transport == GuestFileTransport.Smb && !PlatformInfo.HasSmbClient)
            throw new GuestFileException(Loc.T("Guest2_SmbWindowsOnly"));

        // 게스트 에이전트 명령으로 읽는 것은 쓰기 확인 창이 막으므로, 화면을 열 때 한 번 허락받는다(쓰기는 따로 묻는다)
        if (transport == GuestFileTransport.Agent && !_readsApproved)
        {
            if (!await Ask.ConfirmAsync(Loc.T(_guest.Kind == ResourceKind.Lxc ? "GuestFiles_ContainerReadConfirm" : "GuestFiles_AgentReadConfirm", _guest.Name), Loc.T("GuestFiles_Title")))
                throw new OperationCanceledException(ct);

            _readsApproved = true;
        }

        _panel.ApproveReads();
        return await _connections.OpenAsync(ct);
    }

    private string MethodName(GuestFileTransport transport) => transport switch
    {
        GuestFileTransport.Sftp => "SFTP",
        GuestFileTransport.Smb => Loc.T("Files_Smb"),
        GuestFileTransport.Ftp => Loc.T("Files_Ftp"),
        _ => Loc.T(_guest.Kind == ResourceKind.Lxc ? "Sftp_Container" : "Sftp_Agent")
    };

    /// <summary>단추에 지금 방식을, 메뉴에 고를 수 있는 방식을 둔다.</summary>
    private void ShowMethod(GuestFileTransport current)
    {
        _method.Content = MethodName(current);
        var menu = new MenuFlyout();
        foreach (var transport in Enum.GetValues<GuestFileTransport>())
        {
            if (transport == GuestFileTransport.Smb && !PlatformInfo.HasSmbClient) continue;

            AddItem(menu, MethodName(transport), transport == current ? "IconCheck" : null, () => SelectAsync(transport));
        }

        if (current != GuestFileTransport.Agent) // 에이전트·노드 셸은 설정할 것이 없다
        {
            menu.Items.Add(new Separator());
            AddItem(menu, Loc.T("Files_ConnectionSettings"), "IconSettings", () => SelectAsync(current, configure: true));
        }

        _method.Flyout = menu;
    }

    private static void AddItem(MenuFlyout menu, string label, string? iconKey, Func<Task> run)
    {
        var item = new MenuItem { Header = label };
        if (iconKey is not null)
            item.Icon = new Avalonia.Controls.Shapes.Path { Data = StorageFiles.Icon(iconKey), Classes = { "icon" }, Width = 14, Height = 14 };
        item.Click += async (_, _) => await run();
        menu.Items.Add(item);
    }

    /// <summary>방식을 바꿔 다시 연결한다. 고른 방식의 설정을 취소하면 연결을 끊고 그렇게 알린다(방식은 기억한다).</summary>
    private async Task SelectAsync(GuestFileTransport transport, bool configure = false)
    {
        try
        {
            if (await _connections.SelectAsync(transport, configure))
            {
                await _panel.DisconnectAsync();
                await _panel.ShowAsync();
            }
            else if (!configure)
            {
                ShowMethod(transport);
                await _panel.DisconnectAsync();
            }
        }
        catch (Exception ex) when (GuestFilesPanel.IsExpected(ex))
        {
            await Ask.ErrorAsync(ex.Message);
        }
    }

    /// <summary>
    ///     파일 화면을 만든다. defaultSftp 이면 노드 셸을 못 쓰는 계정(CT, root@pam 아님)이라 SFTP 가 기본이다.
    ///     skipAgentApproval 은 검증 도구(미리보기)만 쓴다 — 도구가 대화상자를 자동으로 닫아 버리므로 허락을 건너뛴다.
    ///     제목(게스트 이름)은 여는 쪽이 화면 머리글로 붙인다.
    /// </summary>
    public static Control Create(ProxmoxApiClient api, PveResource guest, bool defaultSftp = false,
        bool skipAgentApproval = false) =>
        new GuestFilesWindow(api, guest, defaultSftp, skipAgentApproval);
}
