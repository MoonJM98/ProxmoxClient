using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;

namespace ProxmoxClient.UI.Views.Main;

/// <summary>노드 탭 — 목록 너비 저장과 더블클릭·Enter 로 노드 관리 열기.</summary>
public partial class NodePanel : UserControl
{
    public NodePanel()
    {
        InitializeComponent();
        NodeList.DoubleTapped += (_, e) => Open(e, (e.Source as Visual)?.FindAncestorOfType<ListBoxItem>() is not null);
        NodeList.KeyDown += (_, e) => Open(e, e is { Key: Key.Enter, KeyModifiers: KeyModifiers.None });
        DataContextChanged += async (_, _) =>
        {
            if (Vm is { } vm) Layout.ColumnDefinitions[0].Width = new GridLength((await vm.LoadSettingsAsync()).NodeListWidth);
        };
        // 큰 창에서 넓혀 둔 목록이 작은 창에서 오른쪽을 화면 밖으로 밀어내지 않게 막는다
        SizeChanged += (_, _) =>
        {
            var columns = Layout.ColumnDefinitions;
            columns[0].MaxWidth = Math.Max(columns[0].MinWidth, Bounds.Width - columns[1].ActualWidth - columns[2].MinWidth);
        };
    }

    private MainViewModel? Vm => DataContext as MainViewModel;

    private void Open(RoutedEventArgs e, bool wanted)
    {
        if (!wanted) return;

        Vm?.OpenSelectedNodeCommand.Execute(null);
        e.Handled = true;
    }

    private void OnSplitterDragCompleted(object? sender, VectorEventArgs e)
    {
        var width = Layout.ColumnDefinitions[0].ActualWidth;
        _ = Vm?.UpdateSettingsAsync(s => s with { NodeListWidth = width });
    }
}
