using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.LogicalTree;
using Avalonia.Media;
using ProxmoxClient.Core.Files;
using ProxmoxClient.UI.Localization;
using ProxmoxClient.UI.Platform;
using ProxmoxClient.UI.Services;
using ProxmoxClient.UI.Views.Shared;

namespace ProxmoxClient.UI.Views.Files;

/// <summary>
///     휴대폰의 목록과 도구 줄 — 폴더는 눌러 열고 파일은 눌러 고른다. 고른 것이 있는 동안에는 폴더도 고르고 풀며, 도구 줄이
///     고른 것으로 할 일로 바뀐다. 길게 누르면 무엇을 골라 두었든 그 줄의 메뉴가 열린다.
/// </summary>
public partial class GuestFilesPanel
{
    private readonly FileCards _cards = new();
    private readonly DockPanel _tools = new() { HorizontalSpacing = 4 };
    private readonly DockPanel _pickedTools = new() { HorizontalSpacing = 4, IsVisible = false };
    private readonly TextBlock _pickedCount = new() { Margin = new Thickness(4, 0), VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly MenuFlyout _moreMenu = new();
    private MenuFlyout? _cardMenu;

    private void BuildCards()
    {
        _cards.Margin = new Thickness(12, 0); // 휴대폰 양옆 여백(가이드: 16px 이내의 여백, 표 화면과 같은 12)
        _cards.ItemTemplate = new FuncDataTemplate<GuestFileRow>((row, _) => NameCell(row, true));
        _cards.SelectionChanged += (_, _) => UpdateButtons();
        _cards.Opened += async row => await OpenRowAsync(row);
        _cards.ContextRequested += ShowCardMenu;

        Page? page = null;
        AttachedToVisualTree += (_, _) =>
        {
            page = this.FindLogicalAncestorOfType<Page>();
            if (page is not null) page.PageNavigationSystemBackButtonPressed += OnSystemBack;
        };
        DetachedFromVisualTree += (_, _) =>
        {
            if (page is not null) page.PageNavigationSystemBackButtonPressed -= OnSystemBack;
        };
    }

    /// <summary>위로 · 새로고침 · 올리기 · 연결 방식 · ⋯ — 고른 것이 있으면 앞쪽이 고른 것으로 할 일로 바뀐다.</summary>
    private DockPanel PhoneToolbar()
    {
        foreach (var button in new[] { _upButton, _refreshButton, _uploadButton, _downloadButton, _renameButton, _deleteButton }) button.Margin = default;
        _method.HorizontalAlignment = HorizontalAlignment.Left;
        TextBlock.SetTextTrimming(_method, TextTrimming.CharacterEllipsis);
        _tools.Children.AddRange([_upButton, _refreshButton, _uploadButton, _method]);

        var clear = new Button();
        Tool(clear, "IconX", Loc.T("Files_Unselect"), () =>
        {
            ClearPicked();
            return Task.CompletedTask;
        });
        foreach (var button in new[] { _deleteButton, _renameButton, _downloadButton }) DockPanel.SetDock(button, Dock.Right);
        _pickedTools.Children.AddRange([clear, _deleteButton, _renameButton, _downloadButton, _pickedCount]);

        var more = MoreButton();
        DockPanel.SetDock(more, Dock.Right);
        return new DockPanel { HorizontalSpacing = 4, Children = { more, new Panel { Children = { _tools, _pickedTools } } } };
    }

    private Button MoreButton()
    {
        var newFolder = Item("GuestFiles_NewFolder", "IconFolderPlus", NewFolderAsync);
        var hidden = Item("GuestFiles_ShowHidden", null, () =>
        {
            _hiddenButton.IsChecked = !_hiddenButton.IsChecked;
            return Task.CompletedTask;
        });
        var download = Item("GuestFiles_Download", "IconDownload", () => DownloadAsync(SelectedRows));
        var rename = Item("GuestFiles_Rename", "IconPencil", () => RenameAsync(SelectedRow));
        var delete = Item("GuestFiles_Delete", "IconTrash", () => DeleteAsync(SelectedRows));
        delete.Classes.Add("danger");
        foreach (var item in new Control[] { newFolder, hidden, new Separator(), download, rename, delete }) _moreMenu.Items.Add(item);
        _moreMenu.Opening += (_, _) =>
        {
            newFolder.IsEnabled = _newFolderButton.IsEnabled;
            hidden.Icon = _hiddenButton.IsChecked == true ? Glyph("IconCheck") : null;
            download.IsEnabled = _downloadButton.IsEnabled;
            rename.IsEnabled = _renameButton.IsEnabled;
            delete.IsEnabled = _deleteButton.IsEnabled;
        };
        var more = ActionBar.IconButton(Loc.T("Common_More"), "IconMore", this, iconOnly: true);
        more.Margin = default;
        more.Flyout = _moreMenu;
        return more;
    }

    /// <summary>길게 누른 줄의 메뉴 — 고른 것이 따로 있어도 이 줄만 가리킨다.</summary>
    private void ShowCardMenu(object? sender, ContextRequestedEventArgs e)
    {
        if ((e.Source as Control)?.DataContext is not GuestFileRow row || _cards.ContainerFromItem(row) is not ListBoxItem card) return;

        e.Handled = true;
        var ready = _busy is null;
        var open = Item("GuestFiles_Open", "IconFolder", () => OpenRowAsync(row));
        open.IsVisible = row.Entry.Kind != GuestFileKind.File;
        var download = Item("GuestFiles_Download", "IconDownload", () => DownloadAsync([row]));
        var rename = Item("GuestFiles_Rename", "IconPencil", () => RenameAsync(row));
        var delete = Item("GuestFiles_Delete", "IconTrash", () => DeleteAsync([row]));
        delete.Classes.Add("danger");
        open.IsEnabled = download.IsEnabled = rename.IsEnabled = delete.IsEnabled = ready;
        _cardMenu = new MenuFlyout
        {
            Items =
            {
                Item(card.IsSelected ? "Files_Unselect" : "Files_Select", card.IsSelected ? "IconX" : "IconCheck", () =>
                {
                    card.IsSelected = !card.IsSelected;
                    return Task.CompletedTask;
                }),
                open, download, Item("GuestFiles_CopyPath", "IconCopy", () => CopyPathAsync([row])),
                new Separator(), rename, delete
            }
        };
        card.Classes.Add("held");
        _cardMenu.Closed += (_, _) => card.Classes.Remove("held");
        _cardMenu.ShowAt(card, showAtPointer: true);
    }

    private static MenuItem Item(string labelKey, string? iconKey, Func<Task> run)
    {
        var item = new MenuItem { Header = Loc.T(labelKey), Icon = iconKey is null ? null : Glyph(iconKey) };
        item.Click += async (_, _) => await run();
        return item;
    }

    private void ClearPicked()
    {
        _cards.SelectedItems!.Clear();
    }

    /// <summary>기기의 뒤로 가기 — 화면을 떠나 연결을 끊기 전에 열린 메뉴를 닫고 고른 것을 푼다.</summary>
    private void OnSystemBack(object? sender, RoutedEventArgs e)
    {
        if (new[] { _cardMenu, _moreMenu, _method.Flyout }.FirstOrDefault(menu => menu is { IsOpen: true }) is { } open) open.Hide();
        else if (SelectedRows.Count > 0) ClearPicked();
        else return;

        e.Handled = true;
    }

    private sealed class FileCards : ListBox
    {
        private bool _tap;

        public FileCards()
        {
            Classes.Add("cards");
            SelectionMode = SelectionMode.Multiple | SelectionMode.Toggle;
            // 두 번째 누름은 받지 않는다 — 두 번 눌러 열던 손이 방금 열린 폴더의 것까지 누른다
            AddHandler(PointerPressedEvent, (_, e) => _tap = e.ClickCount == 1 && !e.Properties.IsRightButtonPressed, RoutingStrategies.Tunnel);
            AddHandler(ContextRequestedEvent, (_, _) => _tap = false, RoutingStrategies.Tunnel); // 메뉴를 연 손가락을 떼는 것은 누름이 아니다
        }

        public event Action<GuestFileRow>? Opened;

        protected override Type StyleKeyOverride => typeof(ListBox);

        public override bool UpdateSelectionFromEvent(Control container, RoutedEventArgs e)
        {
            if (e is PointerEventArgs && !_tap) return false;
            if (SelectedItems!.Count > 0 || container.DataContext is not GuestFileRow { Entry.OpensAsFolder: true } folder) return base.UpdateSelectionFromEvent(container, e);

            var pressed = e switch
            {
                PointerEventArgs pointer => ShouldTriggerSelection(container, pointer),
                KeyEventArgs key => ShouldTriggerSelection(container, key),
                _ => false
            };
            if (pressed) Opened?.Invoke(folder);
            return pressed;
        }
    }
}
