using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Threading;
using ProxmoxClient.UI.Platform;
using ProxmoxClient.UI.Services;

namespace ProxmoxClient.UI.Views;

/// <summary>화면 위에 겹쳐 그리는 대화상자·시트·알림 층(<see cref="DialogService" />). 창마다 맨 위에 하나씩 둔다.</summary>
public partial class DialogLayer : UserControl
{
    private Thickness _safeArea;

    public DialogLayer()
    {
        InitializeComponent();
        DataContext = AppServices.Dialogs;
        SheetOverlay.PointerPressed += OnSheetScrimPressed;
        NoticeHost.SizeChanged += (_, _) => PlaceNotices();
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        AppServices.Dialogs.PropertyChanged += OnDialogsChanged;
        PlaceSheet();
        PlaceNotices();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        AppServices.Dialogs.PropertyChanged -= OnDialogsChanged;
        base.OnDetachedFromVisualTree(e);
    }

    /// <summary>입력 대화상자가 열리면 입력란에 바로 포커스(키보드가 올라온다).</summary>
    private void OnDialogsChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(DialogService.Sheet)) PlaceSheet();
        if (e.PropertyName == nameof(DialogService.Current) && AppServices.Dialogs.Current is { HasInput: true })
            Dispatcher.UIThread.Post(() =>
            {
                DialogInput.Focus();
                DialogInput.SelectAll();
            }, DispatcherPriority.Input);
    }

    /// <summary>안전 영역 — 가림막 안의 카드·알림을 상태 표시줄·탐색 막대·노치 밖으로.</summary>
    public void ApplySafeArea(Thickness safe)
    {
        _safeArea = safe;
        BusyOverlay.Padding = safe;
        DialogOverlay.Padding = safe;
        PlaceSheet();
        PlaceNotices();
    }

    /// <summary>
    ///     시트 자리 — 바텀 시트(<see cref="IBottomSheet" />)는 화면 아래 끝에 붙여 위 모서리만 둥글게(탐색 막대 몫은 안쪽 여백),
    ///     나머지는 가운데 카드.
    /// </summary>
    private void PlaceSheet()
    {
        var safe = _safeArea;
        if (AppServices.Dialogs.Sheet is IBottomSheet)
        {
            SheetOverlay.Padding = new Thickness(safe.Left, safe.Top + 24, safe.Right, 0);
            SheetCard.VerticalAlignment = VerticalAlignment.Bottom;
            SheetCard.Margin = new Thickness(0);
            SheetCard.MaxWidth = 640;
            SheetCard.CornerRadius = new CornerRadius(16, 16, 0, 0);
            SheetCard.Padding = new Thickness(0, 0, 0, safe.Bottom);
        }
        else
        {
            SheetOverlay.Padding = safe;
            SheetCard.VerticalAlignment = VerticalAlignment.Center;
            SheetCard.Margin = new Thickness(16, 24);
            SheetCard.MaxWidth = 560;
            SheetCard.ClearValue(Border.CornerRadiusProperty);
            SheetCard.Padding = new Thickness(0);
        }
    }

    /// <summary>
    ///     남는 알림 자리 — 데스크톱은 상태 표시줄 위 오른쪽, 휴대폰은 하단 탭 위 가득(토스트는 그 위로 비킨다).
    /// </summary>
    private void PlaceNotices()
    {
        var safe = _safeArea;
        var desktop = PlatformInfo.IsDesktop;
        NoticeHost.HorizontalAlignment = desktop ? HorizontalAlignment.Right : HorizontalAlignment.Stretch;
        NoticeHost.Margin = new Thickness(16 + safe.Left, 0, 16 + safe.Right, (desktop ? 44 : 72) + safe.Bottom);
        var lift = desktop || NoticeHost.Bounds.Height < 1 ? 0 : NoticeHost.Bounds.Height + 32;
        ToastBubble.Margin = new Thickness(24 + safe.Left, 0, 24 + safe.Right, 48 + safe.Bottom + lift);
    }

    /// <summary>바텀 시트 바깥(어두운 곳)을 누르면 닫는다 — 휴대폰 관례.</summary>
    private void OnSheetScrimPressed(object? sender, PointerPressedEventArgs e)
    {
        if (ReferenceEquals(e.Source, SheetOverlay) && AppServices.Dialogs.Sheet is IBottomSheet sheet)
        {
            sheet.Dismiss();
            e.Handled = true;
        }
    }
}
