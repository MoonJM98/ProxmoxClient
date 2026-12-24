using System.Runtime.CompilerServices;
using Avalonia;
using Avalonia.Controls;
using ProxmoxClient.Core.Api;
using ProxmoxClient.Core.Api.Versioning;
using ProxmoxClient.Core.Models;
using ProxmoxClient.UI.Localization;
using ProxmoxClient.UI.Platform;
using ProxmoxClient.UI.Services;
using ProxmoxClient.UI.ViewModels;
using ProxmoxClient.UI.Views.Node;

namespace ProxmoxClient.UI.Views.Shared;

/// <summary>
///     공용 화면 로직(<see cref="IAppUi" />)의 Avalonia 쪽 — 화면 위 대화상자·화면 스택. 주인(Control)은 쓰지 않는다.
/// </summary>
internal sealed class AvaloniaAppUi : IAppUi
{
    [ModuleInitializer]
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Usage", "CA2255",
        Justification = "공용 코드는 이 어셈블리의 코드에서만 불리므로, 어셈블리가 처음 쓰일 때 한 번 연결하면 된다")]
    internal static void Register()
    {
        AppUi.Current = new AvaloniaAppUi();
        TableFormats.BytesText = bytes => Format.Bytes((long)bytes);
    }

    public Task<IReadOnlyDictionary<string, string>?> FormAsync(object? owner, string title,
        IReadOnlyList<FormField> fields, Func<IReadOnlyDictionary<string, string>, string?>? validate,
        ApiFeature? target)
    {
        return FormDialog.ShowAsync(title, fields, validate, target);
    }

    public Task<IReadOnlyDictionary<string, string>?> SubmitFormAsync(object? owner, string title,
        IReadOnlyList<FormField> fields, Func<IReadOnlyDictionary<string, string>, Task> send,
        Func<IReadOnlyDictionary<string, string>, string?>? validate, ApiFeature? target)
    {
        return FormDialog.SubmitAsync(title, fields, send, validate, target);
    }

    public IDisposable? BeginWrite(string title, bool confirmed)
    {
        // 실제 서버 변경 직전에 한 번 더 확인한다(WriteConfirmation) — 확인 창에 이 작업 이름이 보인다
        return WriteConfirmation.Begin(title, confirmed);
    }

    public string? ShowView(object? owner, string title, ViewSpec content)
    {
        return TableWindow.ShowModal(owner as Control, title, ViewSpecs.Build(content));
    }

    public async Task<IReadOnlyDictionary<string, string>?> PickAsync(object? owner, string title,
        Func<Action<IReadOnlyDictionary<string, string>>, TableSpec> content)
    {
        IReadOnlyDictionary<string, string>? picked = null;
        var closed = new TaskCompletionSource();
        var page = new ContentPage
        {
            Header = title, Content = ViewSpecs.Build(content(row =>
            {
                picked = row;
                _ = AppServices.Navigator.PopAsync();
            }))
        };
        // 열면 바로 적어 찾을 수 있게 — 손가락 화면은 키보드가 목록을 가리므로 두지 않는다
        if (!PlatformInfo.IsTouch) page.Loaded += (_, _) => (page.Content as TableTab)?.FocusFilter();
        page.NavigatedFrom += (_, e) =>
        {
            if (e.NavigationType != NavigationType.Push) closed.TrySetResult();
        };
        await AppServices.Navigator.PushPageAsync(page);
        await closed.Task;
        return picked;
    }

    public string? ShowText(object? owner, string title, string text)
    {
        return TextViewWindow.ShowModal(owner as Control, title, text);
    }

    public string? ShowDiff(object? owner, string title, string diff)
    {
        return TextViewWindow.ShowDiff(title, diff);
    }

    public Task CopyAsync(object? owner, string title, string text)
    {
        return ClipboardHelper.SetTextAsync(text);
    }

    public Task ShowTokenSecretAsync(object? owner, string tokenId, string secret)
    {
        return Datacenter.TokenSecretView.ShowAsync(tokenId, secret);
    }

    public Task ShowEncryptionKeyAsync(object? owner, string server, string storage, string key)
    {
        return Storage.EncryptionKeyView.ShowAsync($"pve-{server}-storage-{storage}", key);
    }

    public Task<bool> ConfirmAsync(object? owner, string text, string title, bool destructive, string? confirmText)
    {
        // WPF 의 Yes/No 경고 창과 같다 — 확인해야 진행한다
        return AppServices.Dialogs.ConfirmAsync(title, text, confirmText, destructive);
    }

    public Task AlertAsync(object? owner, string text, string title)
    {
        return AppServices.Dialogs.AlertAsync(title, text);
    }

    public IDisposable? ShowBusy(string text)
    {
        return AppServices.Dialogs.ShowBusy(text);
    }

    public Task<PveTask> WaitTaskAsync(ProxmoxApiClient api, string upid)
    {
        return TaskTracker.Current is { } tracker ? tracker.WaitAsync(upid) : api.WaitTaskAsync(upid);
    }

    public async Task<bool> ShowTaskLogAsync(object? owner, ProxmoxApiClient api, string upid)
    {
        var task = ProxmoxApiClient.ParseUpid(upid);
        task.Status = "running";
        var page = PageFactory.Create(new TaskLogViewModel(api, task));
        var closed = new TaskCompletionSource<bool>();
        page.NavigatedFrom += (_, e) =>
        {
            if (e.NavigationType != NavigationType.Push) closed.TrySetResult(e.NavigationType == NavigationType.Pop); // 위에 다른 화면이 열린 것은 닫힌 게 아니다
        };
        await AppServices.Navigator.PushPageAsync(page);
        return await closed.Task;
    }

    public string DestructiveIcon(string icon)
    {
        // 휴지통 아이콘이면 확인 창이 위험 표시(빨간 단추)가 된다(ActionRunner)
        return "IconTrash";
    }
}

/// <summary>공용 화면 설계도(<see cref="ViewSpec" />) → Avalonia 컨트롤.</summary>
public static class ViewSpecs
{
    /// <summary>탐색 창 탭 — 내용은 처음 고를 때 만든다.</summary>
    public static NavTab Tab(NavTabSpec spec)
    {
        return new NavTab
        {
            Id = spec.Id, LabelKey = spec.LabelKey, IconKey = spec.IconKey, Create = () => Build(spec.Create()),
            Requires = spec.Requires
        };
    }

    public static TableTab Build(TableSpec spec)
    {
        var tab = new TableTab(spec.Load, spec.Columns, spec.HintKey, spec.Actions, spec.Filterable,
            spec.Open is { } open ? (row, owner) => open(row, owner) : null,
            spec.IsLive ? TimeSpan.FromSeconds(10) : null)
        {
            OpenableIf = spec.CanOpen, Banner = spec.Banner, Reorder = spec.Reorder, RowFilters = spec.RowFilters, Hidden = spec.Hidden,
            Nested = spec.Nested
        };
        if (spec.TapOpens) tab.TapOpens = true;
        return tab;
    }

    public static Control Build(ViewSpec spec)
    {
        return spec switch
        {
            TableSpec t => Build(t),
            CephStatusSpec c => new Datacenter.CephStatusTab(c),
            CardsSpec c => new CardsView(c),
            ZfsPoolSpec z => new ZfsPoolView(z),
            TextSpec { LogName: { } name } t => new LogTab(async () => (await t.Load()).Text.Split('\n'), t.HintKey, name, !t.FromTop),
            TextSpec { TopAligned: true } t => NodeUi.TopAligned(new TextEditTab(t.Load, t.Save, t.HintKey, t.TitleKey)),
            TextSpec t => new TextEditTab(t.Load, t.Save, t.HintKey, t.TitleKey),
            StackedSpec s => Stacked(s),
            SubTabsSpec s => new SubTabsView(s.Tabs.Select(t => new SubTab(t.LabelKey, () => Build(t.Create()),
                t.Requires)).ToList()),
            OptionsSpec o => new Guest.Tabs.OptionsTab(o.Options, o.Load, o.Save, o.Target),
            DeferredSpec d => Deferred(d),
            NativeView n => (Control)n.Create(),
            _ => throw new ArgumentOutOfRangeException(nameof(spec), spec.GetType().Name, null)
        };
    }

    /// <summary>한 표에서 한 작업이 다른 표도 바꾸므로 함께 새로 읽는다.</summary>
    private static Control Stacked(StackedSpec spec)
    {
        var parts = spec.Tabs.Select(tab => (tab.LabelKey, View: Build(tab.Create()))).ToList();
        var tables = parts.Select(part => part.View).OfType<TableTab>().ToList();
        foreach (var table in tables)
            table.Changed += () =>
            {
                foreach (var other in tables.Where(other => other != table)) _ = other.RefreshAsync();
            };
        if (!PlatformInfo.IsDesktop) return new SubTabsView(parts.Select(part => (part.LabelKey, (Func<Control>)(() => part.View))).ToList());

        var grid = new Grid();
        foreach (var (labelKey, view) in parts)
        {
            var title = new TextBlock
            {
                Text = L.T(labelKey), Classes = { "FormSection" }, Margin = new Thickness(20, 16, 20, 0), [DockPanel.DockProperty] = Dock.Top
            };
            grid.Children.Add(new DockPanel { [Grid.RowProperty] = grid.RowDefinitions.Count, Children = { title, view } });
            grid.RowDefinitions.Add(new RowDefinition(GridLength.Star));
        }

        return grid;
    }

    private static ContentControl Deferred(DeferredSpec spec)
    {
        var host = new ContentControl();
        host.Loaded += async (_, _) =>
        {
            if (host.Content is not null) return;
            host.Content = Build(await spec.Create());
        };
        return host;
    }
}
