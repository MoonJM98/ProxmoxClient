using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using ProxmoxClient.Core.Vnc;
using ProxmoxClient.UI.Localization;
using ProxmoxClient.UI.Platform;
using ProxmoxClient.UI.Services;
using ProxmoxClient.UI.Views.Console;
using ProxmoxClient.UI.Views.Files;
using ProxmoxClient.UI.Views.Shared;

namespace ProxmoxClient.UI.Views.Terminal;

/// <summary>오른쪽 단추(설정에서 켠다)와 메뉴 키의 메뉴, [더 보기]의 파일 관리자·조작 안내.</summary>
public sealed partial class TerminalPage
{
    private MenuFlyout BuildMenu(TerminalBuffer.Link? link)
    {
        var copy = Item("TerminalWindow_02", "IconCopy", () => _terminal.CopyAsync(), Avalonia.Input.Key.C);
        copy.IsEnabled = _terminal.HasSelection;
        var paste = Item("TerminalWindow_04", "IconClipboard", _terminal.PasteOrTellAsync, Avalonia.Input.Key.V);
        var upload = Item("Transfer_Pick", "IconUpload", PickFilesAsync);
        paste.IsEnabled = upload.IsEnabled = _vm?.IsConnected == true;
        var menu = new MenuFlyout
        {
            Placement = PlacementMode.BottomEdgeAlignedLeft,
            Items =
            {
                copy, paste, Item("Term_SelectAll", null, () => Run(_terminal.SelectAll), Avalonia.Input.Key.A),
                Item("Term_CopyLast", null, CopyLastAsync)
            }
        };
        if (_terminal.HasBrokenLines) menu.Items.Insert(1, Item("Term_CopyJoined", null, () => _terminal.CopyAsync(true)));
        if (link is not null)
        {
            menu.Items.Add(new Separator());
            menu.Items.Add(Item("Mb_OpenLinkTitle", "IconExternal", () => _terminal.OpenLinkAsync(link)));
            menu.Items.Add(Item("Term_CopyLink", "IconLink", () => TerminalView.CopyAddressAsync(link)));
        }

        menu.Items.Add(new Separator());
        menu.Items.Add(Item("Con_Find", "IconSearch", () => Run(OpenFind), Avalonia.Input.Key.F));
        menu.Items.Add(upload);
        menu.Closed += (_, _) => Dispatcher.UIThread.Post(FocusUnlessFinding);
        return menu;

        static MenuItem Item(string text, string? icon, Func<Task> run, Key? key = null)
        {
            var item = ConsoleToolbar.Item(L.T(text), run, icon);
            if (key is { } k)
                item.InputGesture = new KeyGesture(k, PlatformInfo.HasCommandKey ? KeyModifiers.Meta : KeyModifiers.Control | KeyModifiers.Shift);
            return item;
        }
    }

    private async Task PickFilesAsync()
    {
        await _terminal.SendFilesAsync(await LocalFile.PickAsync(this, L.T("Transfer_Title")));
    }

    /// <summary>출력에 나온 링크를 모아 보인다 — 누르면 주소를 복사하고, 오른쪽 단추로 연다.</summary>
    private async Task ShowLinksAsync()
    {
        List<TerminalBuffer.Link> links;
        lock (_terminal.Buffer.Gate) links = _terminal.Buffer.Links();
        if (links.Count == 0)
        {
            AppServices.Dialogs.Toast(L.T("Term_NoLinks"));
            return;
        }

        await AppServices.Dialogs.ShowSheetAsync(new PhoneSheet(L.T("Term_Links"), new ItemsControl
        {
            ItemsSource = links, ItemTemplate = new FuncDataTemplate<TerminalBuffer.Link>((link, _) => link is null ? null : LinkRow(link)),
            // 로그의 링크는 수천 개일 수 있다 — 보이는 줄과 그 앞뒤(Tab 이 갈 곳)만 만든다
            ItemsPanel = new FuncTemplate<Panel?>(() => new VirtualizingStackPanel { CacheLength = 1 })
        }));
    }

    private Grid LinkRow(TerminalBuffer.Link link)
    {
        var address = new TextBlock
        {
            Text = link.Address.OriginalString, TextWrapping = TextWrapping.Wrap, MaxLines = 3, TextTrimming = TextTrimming.CharacterEllipsis,
            Margin = new Thickness(12, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center
        };
        Grid.SetColumn(address, 1);
        var copy = new Button
        {
            Classes = { "row" }, Padding = new Thickness(6, 12),
            Content = new Grid
            {
                ColumnDefinitions = new ColumnDefinitions("Auto,*"),
                Children = { new Avalonia.Controls.Shapes.Path { Classes = { "icon" }, Data = RowDetailSheet.Icon("IconCopy") }, address }
            }
        };
        ToolTip.SetTip(copy, L.T("Term_CopyLink"));
        copy.Click += async (_, _) =>
        {
            AppServices.Dialogs.CloseSheet();
            await TerminalView.CopyAddressAsync(link);
        };
        var open = ActionBar.IconButton(L.T("Mb_OpenLinkTitle"), "IconExternal", copy, iconOnly: true);
        open.Classes.Add("icon");
        open.Margin = default;
        open.Click += async (_, _) =>
        {
            AppServices.Dialogs.CloseSheet();
            await _terminal.OpenLinkAsync(link with { IsHidden = false }); // 주소를 보고 눌렀다
        };
        Grid.SetColumn(open, 1);
        var row = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), Children = { copy, open } };
        // 목록이 받으면 갈 줄을 찾느라 줄을 모두 만들어 앱이 멈춘다 — 줄 사이는 Tab 으로 다닌다
        row.KeyDown += (_, e) => e.Handled |= e.Key is Avalonia.Input.Key.Up or Avalonia.Input.Key.Down or Avalonia.Input.Key.Home or Avalonia.Input.Key.End;
        return row;
    }

    /// <summary>게스트의 파일 화면을 위에 연다 — 셸은 그대로 이어져 있다.</summary>
    private Task OpenFilesAsync()
    {
        var (api, guest) = (_vm!.Api, _vm.Guest!);
        return Navigator.For(this).PushViewAsync($"{L.T("GuestFiles_Title")} · {guest.VmId} {guest.Name}",
            GuestFilesWindow.Create(api, guest, FilesModule.DefaultSftp(api, guest)));
    }

    /// <summary>마우스를 쓰는 프로그램에서 글을 고르려는 듯 끌었다 — 고르는 법을 처음 한 번 알린다.</summary>
    private static async void TellShiftDrag()
    {
        if ((await new ConsoleSettingsStore().LoadAsync()).TerminalDragGuideShown) return;

        AppServices.Dialogs.Toast(L.T("Term_DragTold"));
        await ConsoleMemory.SaveAsync(s => s with { TerminalDragGuideShown = true });
    }

    private static string GuideTitle => L.T(PlatformInfo.IsTouch ? "Con_Guide" : "Term_Guide");

    /// <summary>마우스·키(손가락 화면은 손가락)로 할 수 있는 것.</summary>
    private Task ShowGuideAsync()
    {
        List<(string, string)> rows = PlatformInfo.IsTouch
            ?
            [
                (L.T("Con_GuideHold"), L.T("Term_GuideHoldDo")),
                ("↵", L.T("Term_GuideEnter")),
                (L.T("Con_GuideTap"), L.T("Term_GuideTapDo")),
                (L.T("Term_GuideLinkTap"), L.T("Term_GuideLinkDo")),
                (L.T("Con_GuideDrag"), L.T("Term_GuideScrollDo")),
                (L.T("Con_GuidePinch"), L.T("ConsoleSettingsWindow_17"))
            ]
            :
            [
                (L.T("Term_GuideDrag"), L.T("Term_GuideDragDo")),
                ("↵", L.T("Term_GuideEnter")),
                (L.T("Term_GuideBlock"), L.T("Term_GuideBlockDo")),
                (L.T("Term_GuideExtend"), L.T("Term_GuideExtendDo")),
                (L.T("Term_GuideShift"), L.T("Term_GuideShiftDo")),
                (PlatformInfo.Shortcut("Ctrl+Shift+A"), L.T("Term_SelectAll")),
                (PlatformInfo.Shortcut("Ctrl+Shift+C"), L.T("Term_GuideCopyDo")),
                (PlatformInfo.Shortcut("Ctrl+Shift+V"), L.T("Term_GuidePasteDo")),
                (L.T("Term_GuideMiddle"), L.T("Term_GuideMiddleDo")),
                (L.T("Term_RightClick"), L.T(_terminal.RightClickOpensMenu ? "Term_RightClickMenu" : "Term_RightClickPaste")),
                (L.T("Term_GuideDrop"), L.T("Term_GuideDropDo")),
                (L.T("Term_GuideLinkRest"), L.T("Term_GuideLinkDo")),
                (L.T("Term_GuideLink"), L.T("Mb_OpenLinkTitle")),
                (L.T("Term_GuideWheel"), L.T("ConsoleSettingsWindow_17"))
            ];
        return AppServices.Dialogs.ShowSheetAsync(new RowDetailSheet(GuideTitle, null, StatusLevel.Neutral, rows, [], []));
    }
}
