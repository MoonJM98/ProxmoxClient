using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using ProxmoxClient.Core.Models;
using ProxmoxClient.UI.Localization;
using ProxmoxClient.UI.Platform;
using ProxmoxClient.UI.Services;
using ProxmoxClient.UI.ViewModels;
using ProxmoxClient.UI.Views.Main;

namespace ProxmoxClient.UI.Views.Shared;

/// <summary>최근 작업 목록(<see cref="RecentTasks" />).</summary>
public partial class RecentTaskList : UserControl
{
    private const double UserMinWidth = 860;

    public static readonly StyledProperty<bool> ShowsUserProperty =
        AvaloniaProperty.Register<RecentTaskList, bool>(nameof(ShowsUser));

    public RecentTaskList()
    {
        InitializeComponent();
        SizeChanged += (_, _) => FitColumns();
        TextScale.Watch(this, _ => FitColumns());
        if (PlatformInfo.IsTouch) List.Tapped += (_, e) => Open(e);
        else List.DoubleTapped += (_, e) => Open(e);
        List.ContextRequested += ShowMenu;
        List.AddHandler(KeyDownEvent, (_, e) =>
        {
            if (List.SelectedItem is not PveTask task) return;

            if (e is { Key: Key.Enter, KeyModifiers: KeyModifiers.None }) Opened?.Invoke(task);
            else if (e.Key == Key.C && e.KeyModifiers == AppKeys.Command && List.ContainerFromItem(task) is { } row)
                _ = ClipboardHelper.SetTextAsync(RowText(row));
            else return;

            e.Handled = true;
        }, RoutingStrategies.Tunnel);
    }

    /// <summary>오른쪽 클릭(태블릿은 길게 누르기) — 작업 탭의 표와 같은 메뉴.</summary>
    private void ShowMenu(object? sender, ContextRequestedEventArgs e)
    {
        if ((e.Source as Visual)?.FindAncestorOfType<ListBoxItem>(true) is not { DataContext: PveTask task } row) return;

        e.Handled = true;
        List.SelectedItem = task;
        e.TryGetPosition(row, out var at);
        var cells = Cells(row);
        var cell = cells.LastOrDefault(text => text.TranslatePoint(default, row)!.Value.X <= at.X) ?? cells[0];
        Tables.ShowMenu(List, TableTab.Item("TaskNotice_OpenLog", "IconList", () => Opened?.Invoke(task)), cell.Text ?? string.Empty, RowText(row),
            TableTab.CopyItem("Mb_CopyTaskNumber", task.Upid));
    }

    private static List<TextBlock> Cells(Visual row) => [.. row.GetVisualDescendants().OfType<TextBlock>().Where(text => text.IsEffectivelyVisible)];

    private static string RowText(Visual row) => string.Join('\t', Cells(row).Select(cell => cell.Text?.ReplaceLineEndings(" ")));

    /// <summary>자리가 넉넉할 때만 사용자를 보인다.</summary>
    public bool ShowsUser
    {
        get => GetValue(ShowsUserProperty);
        private set => SetValue(ShowsUserProperty, value);
    }

    private void FitColumns() => ShowsUser = Bounds.Width >= TextScale.Of(UserMinWidth);

    /// <summary>작업을 열었다 — 로그를 보인다.</summary>
    public event Action<PveTask>? Opened;

    private void Open(RoutedEventArgs e)
    {
        if ((e.Source as Visual)?.FindAncestorOfType<ListBoxItem>(true)?.DataContext is PveTask task) Opened?.Invoke(task);
    }
}

/// <summary>관리 창에서 연 최근 작업 — 작업을 고르면 닫고 로그를 연다.</summary>
public sealed class RecentTasksSheet : UserControl, IDismissible, IWideSheet
{
    private const double ListHeight = 420;

    public RecentTasksSheet(ServerSession session)
    {
        var close = new Button { Content = L.T("Common_Close"), IsCancel = true };
        close.Click += (_, _) => Dismiss();
        var list = new RecentTaskList { DataContext = session.RecentTasks, Height = TextScale.Of(ListHeight) };
        list.Opened += task =>
        {
            Dismiss();
            _ = AppServices.Navigator.PushAsync(new TaskLogViewModel(session.Api, task));
        };
        DockPanel.SetDock(close, Dock.Right);
        Content = new StackPanel
        {
            Margin = new Thickness(16, 14), Spacing = 10,
            Children =
            {
                new DockPanel
                {
                    Children = { close, new TextBlock { Text = L.T("Shell_RecentTasks"), Classes = { "headline" } } }
                },
                list
            }
        };
        AttachedToVisualTree += (_, _) =>
        {
            if (TopLevel.GetTopLevel(this) is { } top) list.Height = Math.Min(TextScale.Of(ListHeight), Math.Max(160, top.Bounds.Height - 160));
        };
    }

    public void Dismiss()
    {
        AppServices.Dialogs.CloseSheet(this);
    }
}
