using Avalonia.Controls;
using ProxmoxClient.UI.ViewModels;
using ProxmoxClient.UI.Views.Shared;

namespace ProxmoxClient.UI.Views;

/// <summary>모바일 페이지와 데스크톱 상세 창이 함께 쓰는 화면.</summary>
public partial class TaskLogView : UserControl
{
    public TaskLogView()
    {
        InitializeComponent();
        Body.Margin = PageMargin.All;
        DataContextChanged += (_, _) =>
        {
            if (DataContext is TaskLogViewModel model) LogHost.Content = new LogView(model.Lines, model.FileName);
        };
    }
}
