using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using ProxmoxClient.Core.Models;
using ProxmoxClient.UI.Services;

namespace ProxmoxClient.UI.Views.Main;

/// <summary>노드 탭 — 목록 너비 저장, 더블클릭·Enter 로 노드 관리 열기, 오른쪽 클릭 메뉴.</summary>
public partial class NodePanel : UserControl
{
    public NodePanel()
    {
        InitializeComponent();
        NodeList.DoubleTapped += (_, e) => Open(e, (e.Source as Visual)?.FindAncestorOfType<ListBoxItem>() is not null);
        NodeList.KeyDown += (_, e) => Open(e, e is { Key: Key.Enter, KeyModifiers: KeyModifiers.None });
        NodeList.ContextRequested += ShowMenu;
        DataContextChanged += async (_, _) =>
        {
            if (Vm is { } vm) Layout.ColumnDefinitions[0].Width = new GridLength((await vm.LoadSettingsAsync()).NodeListWidth);
        };
        SizeChanged += (_, _) => LimitWidth();
        TextScale.Watch(this, _ => LimitWidth());
    }

    private MainViewModel? Vm => DataContext as MainViewModel;

    /// <summary>큰 창에서 넓혀 둔 목록이 작은 창에서 오른쪽을 화면 밖으로 밀어내지 않게 막는다.</summary>
    private void LimitWidth()
    {
        var columns = Layout.ColumnDefinitions;
        // 작은 태블릿에서 글자를 키우면 둘 다 최소 폭을 지킬 수 없다 — 그때는 오른쪽이 남는 폭을 쓴다
        columns[0].MinWidth = Math.Max(180, TextScale.Of(150));
        columns[2].MinWidth = Math.Min(TextScale.Of(320), Math.Max(0, Bounds.Width - columns[0].MinWidth - columns[1].ActualWidth));
        columns[0].MaxWidth = Math.Max(columns[0].MinWidth, Bounds.Width - columns[1].ActualWidth - columns[2].MinWidth);
    }

    private void Open(RoutedEventArgs e, bool wanted)
    {
        if (!wanted) return;

        Vm?.OpenSelectedNodeCommand.Execute(null);
        e.Handled = true;
    }

    private void ShowMenu(object? sender, ContextRequestedEventArgs e)
    {
        if ((e.Source as Control)?.DataContext is not PveNode node || Vm is not { } vm) return;

        e.Handled = true;
        vm.SelectedNode = node;
        NodeActions.Menu(vm.NodeMenuActions).ShowAt(NodeList, showAtPointer: true);
    }

    private void OnSplitterDragCompleted(object? sender, VectorEventArgs e)
    {
        var width = Layout.ColumnDefinitions[0].ActualWidth;
        _ = Vm?.UpdateSettingsAsync(s => s with { NodeListWidth = width });
    }
}
