using Avalonia.Controls;
using ProxmoxClient.UI.Services;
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
        SizeChanged += (_, _) => PlaceStatus();
    }

    /// <summary>
    ///     낮고 넓으면(눕힌 휴대폰, 키보드가 뜬 작은 태블릿) 상태 카드를 로그 옆에 둔다 — 위에 두면 로그가 몇 줄 남지 않고,
    ///     [자세히]를 펼치면 사라진다.
    /// </summary>
    private void PlaceStatus()
    {
        var beside = Bounds.Height < TextScale.Of(400) && Bounds.Width >= 480;
        DockPanel.SetDock(StatusCard, beside ? Dock.Left : Dock.Top);
        StatusCard.Width = beside ? Bounds.Width / 3 : double.NaN;
        DockPanel.SetDock(StopButton, beside ? Dock.Bottom : Dock.Right); // 좁은 카드에서 글 옆에 두면 시각이 두 줄로 끊긴다
    }
}
