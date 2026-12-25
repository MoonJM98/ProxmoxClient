using Avalonia.Controls;

namespace ProxmoxClient.UI.Views.Main;

/// <summary>작업 탭.</summary>
public partial class TaskPanel : UserControl
{
    public TaskPanel()
    {
        InitializeComponent();
        Tables.OpenRows(TaskGrid, () => (DataContext as MainViewModel)?.OpenTaskCommand);
        Tables.KeepSorted(TaskGrid);
        Tables.KeepFitted(TaskGrid, () => [["Reason"], ["Elapsed"], ["Node"], ["User"], ["EndTimeUtc"]]);
    }

    public void FocusSearch()
    {
        SearchBox.Focus();
        SearchBox.SelectAll();
    }

    /// <summary>Esc — 검색·필터를 지운다.</summary>
    public bool Escape()
    {
        if (DataContext is not MainViewModel { IsTaskListFiltered: true } vm) return false;

        vm.ClearTaskSearchCommand.Execute(null);
        return true;
    }
}
