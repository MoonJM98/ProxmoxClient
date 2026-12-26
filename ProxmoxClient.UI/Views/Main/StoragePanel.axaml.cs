using Avalonia.Controls;
using ProxmoxClient.UI.Views.Shared;

namespace ProxmoxClient.UI.Views.Main;

/// <summary>스토리지 탭.</summary>
public partial class StoragePanel : UserControl
{
    public StoragePanel()
    {
        InitializeComponent();
        Tables.OpenRows(StorageGrid, () => (DataContext as MainViewModel)?.OpenStorageCommand);
        Tables.OfferMenu(StorageGrid,
            row => TableTab.Item("Main2_OpenStorage", "IconFolder", () => (DataContext as MainViewModel)?.OpenStorageCommand.Execute(row)));
        Tables.KeepSorted(StorageGrid);
        Tables.KeepFitted(StorageGrid, () => [["Status"], ["PluginType"], ["Content"]]);
    }
}
