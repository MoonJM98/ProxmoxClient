using Avalonia.Controls;

namespace ProxmoxClient.UI.Views.Main;

/// <summary>스토리지 탭.</summary>
public partial class StoragePanel : UserControl
{
    public StoragePanel()
    {
        InitializeComponent();
        Tables.OpenRows(StorageGrid, () => (DataContext as MainViewModel)?.OpenStorageCommand);
        Tables.KeepSorted(StorageGrid);
        Tables.KeepFitted(StorageGrid, () => [["Status"], ["PluginType"], ["Content"]]);
    }
}
