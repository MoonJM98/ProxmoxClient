using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using ProxmoxClient.UI.Localization;
using ProxmoxClient.UI.Platform;
using ProxmoxClient.UI.Views.Controls;
using ProxmoxClient.UI.Views.Guest.Tabs;

namespace ProxmoxClient.UI.Views.Shared;

/// <summary>노드·데이터센터의 메모 — 꾸며 보이고, [편집]은 여러 줄 창으로 고친다.</summary>
internal sealed class MemoTab : UserControl, IShortcutTarget
{
    private const string Key = "description";

    private readonly Func<Task<IReadOnlyDictionary<string, string>>> _load;
    private readonly MarkdownView _memo = new();
    private readonly LoadState _state;

    /// <param name="load">메모가 든 설정을 읽는다.</param>
    /// <param name="save">바뀐 메모를 저장한다(빈 값은 지우기).</param>
    /// <param name="lacking">고치는 데 모자란 권한.</param>
    public MemoTab(Func<Task<IReadOnlyDictionary<string, string>>> load, Func<IReadOnlyDictionary<string, string>, Task> save, string? lacking)
    {
        _load = load;
        _state = new LoadState(LoadAsync, "MainViewModel_M07");
        var bar = new WrapPanel { Classes = { "body" }, Margin = new Thickness(0, 0, 0, 8) };
        var status = new SelectableTextBlock { Classes = { "DialogStatus", "body" }, Margin = new Thickness(0, 10, 0, 0) };
        var editor = new OptionsTab([new GuestOption { Key = Key, LabelKey = "NodeTab_Notes", Editor = OptionEditors.Notes(Key, "NodeTab_Notes", 64) }], load, save);
        ActionBar.Populate(bar, [new TableAction
        {
            LabelKey = "Action_Edit", IconKey = "IconPencil", Lacks = _ => lacking,
            Run = async (_, _) =>
            {
                var result = await editor.EditAsync(Key);
                await _state.ReadAsync();
                return result;
            }
        }], this, status);
        var refresh = ActionBar.IconButton(L.T("MainWindow_03"), "IconRefresh", this, iconOnly: true);
        refresh.Click += async (_, _) => await _state.ReadAsync();
        bar.Children.Add(refresh);
        if (lacking is not null && PlatformInfo.IsTouch) bar.Children.Add(PrivilegeTip.Line(lacking));

        DockPanel.SetDock(bar, Dock.Top);
        DockPanel.SetDock(status, Dock.Bottom);
        var card = new Border
        {
            Classes = { "card", "body" }, VerticalAlignment = VerticalAlignment.Top, Child = new StackPanel { Children = { _state.Failure, _memo } }
        };
        Content = new DockPanel
        {
            Margin = PageMargin.All, Children = { bar, status, new Panel { Children = { new ScrollViewer { Content = card }, _state.Bar } } }
        };
        AttachedToVisualTree += async (_, _) => await _state.RefreshAsync();
    }

    bool IShortcutTarget.OnShortcut(KeyEventArgs e)
    {
        if (e.Key != Avalonia.Input.Key.F5) return false;

        _ = _state.ReadAsync();
        return true;
    }

    private Task LoadAsync() => _memo.LoadAsync(async () => (await _load()).GetValueOrDefault(Key));
}
