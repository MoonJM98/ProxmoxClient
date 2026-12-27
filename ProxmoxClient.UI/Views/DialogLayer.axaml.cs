using System.Collections.Specialized;
using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using ProxmoxClient.UI.Platform;
using ProxmoxClient.UI.Services;
using ProxmoxClient.UI.Views.Controls;
using ProxmoxClient.UI.Views.Shared;

namespace ProxmoxClient.UI.Views;

/// <summary>
///     화면 위에 겹쳐 그리는 대화상자·시트·알림 층(<see cref="DialogService" />). 창마다 맨 위에 하나씩 둔다.
///     창이 여럿이면 대화상자·시트·진행 표시는 그때 쓰던 창에만 뜬다(시트 하나를 두 창에 그릴 수도 없다).
/// </summary>
public partial class DialogLayer : UserControl
{
    /// <summary>화면에 붙은 층들 — 맨 뒤가 가장 최근에 쓴 창.</summary>
    private static readonly List<DialogLayer> Layers = [];

    private DialogService _dialogs = AppServices.Dialogs;
    private TopLevel? _top;
    private DialogRequest? _dialog;
    private Control? _sheet;
    private bool _busy;
    private Thickness _safeArea;
    private double _footerHeight;

    public DialogLayer()
    {
        InitializeComponent();
        var content = DialogCard.Child;
        DialogCard.Child = null;
        DialogCard.Child = new LowScreenScroll { Middle = DialogText, MiddleMaxHeight = 520, Content = content };
        DataContext = _dialogs;
        SheetOverlay.PointerPressed += OnSheetScrimPressed;
        SizeChanged += (_, _) => PlaceSheet(); // 시트를 연 채 눕히거나 세우기도 한다
        WatchSheetDrag();
        NoticeHost.SizeChanged += (_, _) => PlaceNotices();
        // 최소 크기인 단추는 글이 커져도 바깥 크기가 그대로라 Avalonia 가 안의 글을 다시 놓지 않는다 — 배율이 바뀌면 창을 통째로 다시 잰다
        TextScale.Watch(this, _ => LayoutHelper.InvalidateSelfAndChildrenMeasure(_top!));
        LayoutUpdated += (_, _) =>
        {
            if (_footerHeight == DialogFooter.HeightUnder(this)) return;

            PlaceNotices(); // 확인 줄이 있는 화면이 열리거나 닫혔다
            if (IsInUse && _pressed is Key.Enter or Key.Escape) _ignoreHeld = true; // 그렇게 한 키를 누르고 있으면 다음 화면까지 누르지 않게
        };
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _top = TopLevel.GetTopLevel(this)!;
        WatchKeys(_top);
        Join();
        PlaceNotices();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        Leave();
        UnwatchKeys(_top!);
        _top = null;
        base.OnDetachedFromVisualTree(e);
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (_top is null) return;

        Leave();
        Join();
    }

    private void Join()
    {
        _dialogs = DataContext as DialogService ?? AppServices.Dialogs;
        _dialogs.PropertyChanged += OnDialogsChanged;
        _dialogs.Notices.CollectionChanged += OnNoticesChanged;
        ShowNotices();
        Layers.Add(this);
        Assign(_dialogs);
    }

    private void Leave()
    {
        _dialogs.PropertyChanged -= OnDialogsChanged;
        _dialogs.Notices.CollectionChanged -= OnNoticesChanged;
        Layers.Remove(this);
        Show(null, null, false);
        Assign(_dialogs); // 닫힌 창에 떠 있던 것은 남은 창이 이어받는다
    }

    private void OnDialogsChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(DialogService.Current) or nameof(DialogService.Sheet) or nameof(DialogService.BusyText))
            Assign(_dialogs);
        else if (e.PropertyName == nameof(DialogService.CanCancelBusy))
            UpdateFocus(); // 취소 단추가 사라졌을 수 있다
        else if (e.PropertyName == nameof(DialogService.ToastText) && IsLatest)
            Announce(_dialogs.ToastText);
    }

    private void OnNoticesChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        ShowNotices();
        if (e.NewItems is [Notice notice] && IsLatest) Announce($"{notice.Title}. {notice.Message}");
    }

    /// <summary>휴대폰은 자리가 좁아 가장 최근 것 하나만 — 닫으면 그 앞의 것이 보인다.</summary>
    private void ShowNotices()
    {
        NoticeHost.ItemsSource = PlatformInfo.IsDesktop ? _dialogs.Notices : _dialogs.Notices.TakeLast(1).ToList();
    }

    /// <summary>가장 최근에 쓴 창의 층인가.</summary>
    private bool IsInUse => Layers.LastOrDefault() == this;

    /// <summary>토스트·남는 알림은 모든 창에 뜬다 — 읽기는 가장 최근에 쓴 창에서 한 번만.</summary>
    private bool IsLatest => Layers.FindLast(l => l._dialogs == _dialogs) == this;

    /// <summary>화면 낭독기가 읽게 한다. null 이면 지운다.</summary>
    private void Announce(string? text)
    {
        Announcer.Text = text;
        if (text is not null) ScreenReader.Announce?.Invoke(text);
    }

    /// <summary>무엇을 어느 창에 그릴지 — 이미 떠 있으면 그 창에 그대로, 새로 뜨면 가장 최근에 쓴 창에.</summary>
    private static void Assign(DialogService dialogs)
    {
        var layers = Layers.FindAll(l => l._dialogs == dialogs);
        if (layers.Count == 0) return;

        var dialogAt = layers.Find(l => l._dialog is not null && l._dialog == dialogs.Current) ?? layers[^1];
        var sheetAt = layers.Find(l => l._sheet is not null && l._sheet == dialogs.Sheet) ?? layers[^1];
        var busyAt = layers.Find(l => l._busy) ?? layers[^1];
        foreach (var layer in layers)
            layer.Show(layer == dialogAt ? dialogs.Current : null, layer == sheetAt ? dialogs.Sheet : null,
                layer == busyAt && dialogs.IsBusyVisible);
    }

    private void Show(DialogRequest? dialog, Control? sheet, bool busy)
    {
        if (dialog != _dialog) DetailsButton.IsChecked = false;
        if (sheet != _sheet) LetSheetGo(); // 끌던 중에 닫혔으면 다음 시트가 내려간 채 뜬다
        _dialog = dialog;
        _sheet = sheet;
        _busy = busy;
        DialogCard.DataContext = dialog;
        DialogOverlay.IsVisible = dialog is not null;
        SheetHost.Content = sheet;
        SheetOverlay.IsVisible = sheet is not null;
        BusyOverlay.IsVisible = busy;
        PlaceSheet();
        UpdateFocus();
    }

    /// <summary>
    ///     뒤로 가기·Esc — 이 창 맨 위에 뜬 것을 취소한다(취소할 수 없는 것은 그대로 둔다). 떠 있는 것이 있으면 true.
    /// </summary>
    public bool GoBack()
    {
        if (_dialog is not null) _dialog.CancelCommand.Execute(null);
        else if (_sheet is not null) (_sheet as IDismissible)?.Dismiss();
        else if (_busy) _dialogs.TryCancelBusy();
        else return false;

        return true;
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
    ///     찾기 시트(<see cref="ITopSheet" />)는 위쪽, 나머지는 가운데 카드.
    /// </summary>
    private void PlaceSheet()
    {
        var safe = _safeArea;
        if (_sheet is IBottomSheet)
        {
            SheetOverlay.Padding = new Thickness(safe.Left, safe.Top + 24, safe.Right, 0);
            SheetCard.VerticalAlignment = VerticalAlignment.Bottom;
            SheetCard.Margin = new Thickness(0);
            SheetCard.MaxWidth = 640;
            SheetCard.MaxHeight = Bounds.Height * 0.92; // 위에 원래 화면이 조금 보여 시트임을 알 수 있게
            SheetCard.CornerRadius = new CornerRadius(16, 16, 0, 0);
            SheetCard.Padding = new Thickness(0, 0, 0, safe.Bottom);
        }
        else
        {
            var top = _sheet is ITopSheet;
            SheetOverlay.Padding = safe;
            SheetCard.VerticalAlignment = top ? VerticalAlignment.Top : VerticalAlignment.Center;
            SheetCard.Margin = top ? new Thickness(12, PlatformInfo.IsDesktop ? 60 : 8, 12, 24) : new Thickness(16, 24);
            SheetCard[!MaxWidthProperty] = TextScale.Size(_sheet is IWideSheet ? 900 : top ? 640 : 560);
            SheetCard.ClearValue(MaxHeightProperty);
            SheetCard.ClearValue(Border.CornerRadiusProperty);
            SheetCard.Padding = new Thickness(0);
        }
    }

    /// <summary>휴대폰에서 남는 알림이 차지하는 높이가 바뀌었다(없으면 0) — 셸이 그만큼 화면을 줄인다.</summary>
    public event Action<double>? NoticeSpaceChanged;

    /// <summary>
    ///     남는 알림 자리 — 데스크톱은 오른쪽 아래, 상태 표시줄이나 확인 줄(<see cref="DialogFooter" />)의 위.
    ///     휴대폰은 화면 맨 아래에 자리를 따로 낸다. 닫을 때까지 남으므로 아래쪽 입력 칸·단추를 덮으면 쓸 수 없다.
    ///     토스트도 그 위로 비킨다.
    /// </summary>
    private void PlaceNotices()
    {
        var safe = _safeArea;
        var desktop = PlatformInfo.IsDesktop;
        _footerHeight = DialogFooter.HeightUnder(this);
        NoticeHost.HorizontalAlignment = desktop ? HorizontalAlignment.Right : HorizontalAlignment.Stretch;
        NoticeHost.Margin = new Thickness(16 + safe.Left, 0, 16 + safe.Right, desktop ? Math.Max(44 + safe.Bottom, _footerHeight + 12) : 8 + safe.Bottom);
        var space = desktop || !NoticeHost.IsVisible || NoticeHost.Bounds.Height < 1 ? 0 : NoticeHost.Bounds.Height + 8;
        ToastBubble.Margin = new Thickness(24 + safe.Left, 0, 24 + safe.Right, Math.Max(48 + safe.Bottom + space, _footerHeight + 12));
        NoticeSpaceChanged?.Invoke(space);
    }

    /// <summary>휴대폰·태블릿 배치가 바뀌었다 — 남는 알림의 수와 자리가 다르다.</summary>
    public void OnLayoutChanged()
    {
        ShowNotices();
        PlaceNotices();
    }

    /// <summary>키보드가 떠 있는 동안은 자리가 없다 — 입력하는 칸을 두고 알림을 잠시 감춘다(내려가면 다시 보인다).</summary>
    public void OnKeyboardChanged(bool open)
    {
        _typing = open;
        NoticeHost.IsVisible = !open;
        PlaceNotices();
    }

    /// <summary>입력을 잃을 것이 없는 시트는 바깥(어두운 곳)을 눌러도 닫는다.</summary>
    private void OnSheetScrimPressed(object? sender, PointerPressedEventArgs e)
    {
        if (ReferenceEquals(e.Source, SheetOverlay) && _sheet is IBottomSheet or ITopSheet)
        {
            ((IDismissible)_sheet!).Dismiss();
            e.Handled = true;
        }
    }
}
