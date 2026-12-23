using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Layout;
using Avalonia.Media;
using ProxmoxClient.UI.Localization;
using ProxmoxClient.UI.Services;
using ProxmoxClient.UI.ViewModels;
using ProxmoxClient.UI.Views.Shared;

namespace ProxmoxClient.UI.Views;

/// <summary>아래에서 올라오는 시트의 틀 — 제목 · 내용(넘치면 스크롤) · 닫기.</summary>
public class PhoneSheet : UserControl, IBottomSheet
{
    private const double MaxHeightFraction = 0.88; // 위에 원래 화면이 조금 보여 시트임을 알 수 있게

    public PhoneSheet(string title, Control body)
    {
        var handle = new Border
        {
            Width = 36, Height = 4, CornerRadius = new CornerRadius(2), Background = Resource<IBrush>("CardBorderBrush"),
            HorizontalAlignment = HorizontalAlignment.Center
        };
        var header = new TextBlock { Text = title, Classes = { "title" }, Margin = new Thickness(0, 12, 0, 8) };
        var close = new Button { Content = L.T("Common_Close"), Classes = { "wide" }, Margin = new Thickness(0, 12, 0, 0) };
        close.Click += (_, _) => Dismiss();

        DockPanel.SetDock(handle, Dock.Top);
        DockPanel.SetDock(header, Dock.Top);
        DockPanel.SetDock(close, Dock.Bottom);
        var layout = new DockPanel
        {
            Margin = new Thickness(16, 10, 16, 12), Children = { handle, header, close, new ScrollViewer { Content = body } }
        };
        Content = layout;
        AttachedToVisualTree += (_, e) => layout.MaxHeight = e.RootVisual.Bounds.Height * MaxHeightFraction;
    }

    /// <summary>누르면 그 줄의 명령을 부르는 목록 — 명령이 시트를 닫는다.</summary>
    public static PhoneSheet List(string title, IEnumerable<MenuEntry> entries)
    {
        return new PhoneSheet(title, new ItemsControl { ItemsSource = entries, ItemTemplate = Resource<IDataTemplate>("MenuEntryTemplate") });
    }

    /// <summary>작업을 고르는 시트의 단추 하나.</summary>
    public static SheetAction Action(string label, string iconKey, Func<Task> run, bool primary = false, bool danger = false)
    {
        return new SheetAction(label, iconKey, primary, danger, run);
    }

    /// <summary>작업을 고르면 시트를 닫고 실행한다.</summary>
    public static async Task ChooseAsync(string title, IReadOnlyList<SheetAction> actions, string? status = null,
        StatusLevel level = StatusLevel.Neutral)
    {
        var sheet = new RowDetailSheet(title, status, StatusChip.ToneOf(level), [], [], actions);
        await AppServices.Dialogs.ShowSheetAsync(sheet);
        if (sheet.Chosen?.Tag is Func<Task> run) await run();
    }

    public void Dismiss()
    {
        AppServices.Dialogs.CloseSheet();
    }

    private static T? Resource<T>(string key) where T : class
    {
        return Application.Current!.TryGetResource(key, Application.Current.ActualThemeVariant, out var value) ? value as T : null;
    }
}
