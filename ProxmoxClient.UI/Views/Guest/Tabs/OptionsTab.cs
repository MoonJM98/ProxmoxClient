using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using ProxmoxClient.Core.Api;
using ProxmoxClient.Core.Api.Versioning;
using ProxmoxClient.Core.Models;
using ProxmoxClient.UI.Localization;
using ProxmoxClient.UI.Platform;
using ProxmoxClient.UI.Services;
using ProxmoxClient.UI.Views.Shared;

namespace ProxmoxClient.UI.Views.Guest.Tabs;

/// <summary>
///     설정을 한 줄씩 보여 주고 고를 때마다 편집 시트로 고치는 화면 — 웹 UI 의 Options 탭과 같은 방식.
///     바꾼 항목만 서버에 보내므로 건드리지 않은 값은 그대로 남는다.
///     게스트 설정은 대기 중 변경(재시작 후 적용)을 따로 보여 주고 되돌릴 수 있다.
///     읽기·쓰기를 밖에서 받으므로 게스트 설정·Cloud-Init·노드·데이터센터 설정에 모두 쓴다.
/// </summary>
public partial class OptionsTab : UserControl
{
    private readonly IReadOnlyList<GuestOption> _options;
    private readonly Func<Task<GuestPendingConfig>> _load;
    private readonly Func<IReadOnlyDictionary<string, string>, Task> _save;
    private readonly Func<IReadOnlyList<string>, Task>? _revert;
    private readonly ApiFeature? _target;
    private readonly TableTab _table;
    private readonly TextBlock _lockText = new() { TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center };
    private readonly Button _lockFix = new() { Classes = { "AccentButton" }, HorizontalAlignment = HorizontalAlignment.Center };
    private readonly StackPanel _lockPanel;
    private readonly Dictionary<string, Func<Task<IReadOnlyList<(string Value, string Label)>>>> _choices = [];
    private GuestPendingConfig _config = GuestPendingConfig.Empty;
    private Dictionary<string, OptionRow> _rows = [];
    private Func<IReadOnlyDictionary<string, string>, string?>? _lockedReason;

    /// <summary>그 항목(설정 키)을 바꾸는 데 모자란 권한의 이름, 있으면 null — 게스트 설정은 항목마다 필요한 권한이 다르다.</summary>
    public Func<string, string?>? Lacks { get; init; }

    /// <summary>대기 중인 변경을 되돌리는 데 모자란 권한.</summary>
    public Func<string, string?>? LacksRevert { get; init; }

    /// <param name="options">보여 줄 설정 항목(호출자가 미리 걸러서 넘긴다).</param>
    /// <param name="load">현재 값·대기 중 변경을 읽어 오는 함수.</param>
    /// <param name="save">바뀐 항목만 저장하는 함수 — 빈 값은 "삭제(서버 기본값)" 를 뜻한다.</param>
    /// <param name="revert">대기 중 변경을 취소하는 함수(게스트 설정만). 없으면 되돌리기 버튼이 없다.</param>
    /// <param name="extraActions">추가 버튼(예: Cloud-Init 이미지 다시 만들기).</param>
    /// <param name="target">저장 요청(target)이 지금 서버에서 모르는 옵션은 목록에 두지 않는다.</param>
    /// <param name="refreshEvery">다른 곳에서 바꾼 것이 보이게 다시 읽는 간격(기본 10초).</param>
    public OptionsTab(
        IReadOnlyList<GuestOption> options,
        Func<Task<GuestPendingConfig>> load,
        Func<IReadOnlyDictionary<string, string>, Task> save,
        Func<IReadOnlyList<string>, Task>? revert = null,
        IReadOnlyList<TableAction>? extraActions = null,
        ApiFeature? target = null,
        TimeSpan? refreshEvery = null)
    {
        _options = options.Where(o => target?.Accepts(o.Key) ?? true).ToList();
        _load = load;
        _save = save;
        _revert = revert;
        _target = target;

        var actions = new List<TableAction> { EditAction() };
        if (revert is not null) actions.Add(RevertAction());
        actions.AddRange((extraActions ?? []).Where(a => a.Requires is not { IsAvailable: false }));

        IReadOnlyList<TableColumn> columns =
        [
            new() { Key = "label", HeaderKey = "MainWindow_40", Width = 200 },
            new() { Key = "display", HeaderKey = "DeviceTable_Value", Width = 0, NoteKey = "after", IsStruck = row => row.ContainsKey("_gone") }
        ];
        _table = new TableTab(LoadRowsAsync, columns, "OptionsTab_Hint", actions, refreshEvery: refreshEvery ?? TimeSpan.FromSeconds(10))
        {
            TapOpens = true
        };

        _lockPanel = new StackPanel
        {
            Spacing = 12, MaxWidth = 360, Margin = new Thickness(24), IsVisible = false,
            VerticalAlignment = VerticalAlignment.Center, Children = { _lockText, _lockFix }
        };
        Content = new Panel { Children = { _table, _lockPanel } };
    }

    /// <summary>대기 중 변경이 없는 설정(노드·데이터센터 옵션 등).</summary>
    public OptionsTab(
        IReadOnlyList<GuestOption> options,
        Func<Task<IReadOnlyDictionary<string, string>>> load,
        Func<IReadOnlyDictionary<string, string>, Task> save,
        ApiFeature? target = null)
        : this(options, async () => GuestPendingConfig.FromConfig(await load()), save, target: target)
    {
    }

    /// <summary>
    ///     읽어 온 설정으로는 쓸 수 없는 화면이면 목록 대신 까닭을 보인다 — 예: Cloud-Init 드라이브가 없는 VM.
    /// </summary>
    /// <param name="reason">쓸 수 없는 까닭, 쓸 수 있으면 null.</param>
    /// <param name="fix">그 까닭을 없애는 작업.</param>
    public void LockWhen(Func<IReadOnlyDictionary<string, string>, string?> reason, TableAction fix)
    {
        _lockedReason = reason;
        _lockFix.Content = Loc.T(fix.LabelKey);
        var lacking = fix.Lacks?.Invoke(null);
        _lockFix.DisableWithout(lacking);
        if (lacking is not null && PlatformInfo.IsTouch) _lockPanel.Children.Add(PrivilegeTip.Line(lacking));
        _lockFix.Click += async (_, _) =>
        {
            _lockFix.IsEnabled = false;
            await RunAsync(() => fix.Run(null, this));
            _lockFix.IsEnabled = true;
        };
    }

    /// <summary>그 항목은 적는 대신 고르게 한다 — 목록은 고칠 때마다 읽고, 못 읽으면 까닭을 알리고 적게 한다.</summary>
    public void ChooseFrom(string key, Func<Task<IReadOnlyList<(string Value, string Label)>>> load)
    {
        _choices[key] = load;
    }

    /// <summary>지금 다시 읽는다 — 고치는 창이 떠 있으면 쉰다.</summary>
    public Task RefreshAsync() => _table.RefreshAsync();

    private async Task<IReadOnlyList<IReadOnlyDictionary<string, string>>> LoadRowsAsync()
    {
        _config = await _load();

        // 삭제 예정인 키도 줄이 보여야 되돌릴 수 있으므로 현재 값과 반영 후 값을 합쳐 판단한다
        var union = _config.Current.Concat(_config.Effective.Where(kv => !_config.Current.ContainsKey(kv.Key)))
            .ToDictionary(kv => kv.Key, kv => kv.Value, StringComparer.Ordinal);
        var rows = _options.Where(o => o.VisibleIf?.Invoke(union) ?? true).Select(o => new OptionRow(o, _config)).ToList();
        _rows = rows.ToDictionary(row => row.Option.Key, StringComparer.Ordinal);
        _lockText.Text = _lockedReason?.Invoke(union);
        _lockPanel.IsVisible = _lockText.Text is not null;
        _table.IsVisible = !_lockPanel.IsVisible;

        return rows.Select(row =>
        {
            var shown = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["_key"] = row.Option.Key, ["label"] = row.Label, ["display"] = row.Display
            };
            if (row.IsDeleted) (shown["_gone"], shown["after"]) = ("1", Loc.T("Gs_AfterRestart", Loc.T("Gs_DefaultOf", row.After)));
            else if (row.PendingText.Length > 0) shown["after"] = Loc.T("Gs_AfterRestart", row.PendingText);
            return shown;
        }).ToList();
    }

    /// <summary>목록을 띄우지 않고 한 항목만 고친다(요약의 태그·메모). 취소하면 null.</summary>
    public async Task<string?> EditAsync(string key)
    {
        await LoadRowsAsync();
        return await DigestGuard.RunAsync(() => EditAsync(_rows[key]));
    }

    private TableAction EditAction()
    {
        return new TableAction
        {
            LabelKey = "ServerManagerWindow_03", IconKey = "IconPencil", NeedsSelection = true, IsDefault = true,
            Lacks = row => LackOf(row, Lacks), Run = (row, _) => EditAsync(_rows[row!["_key"]])
        };
    }

    private TableAction RevertAction()
    {
        return new TableAction
        {
            LabelKey = "OptionsTab_Revert", IconKey = "IconUndo", NeedsSelection = true, Lacks = row => LackOf(row, LacksRevert),
            AppliesTo = row => _rows.GetValueOrDefault(row["_key"])?.HasPending == true, Run = (row, _) => RevertAsync(_rows[row!["_key"]])
        };
    }

    /// <summary>고르기 전에는 모든 항목에 똑같이 모자란 것만. 읽기 전용 항목은 권한이 있어도 못 바꾼다 — 누르면 그렇게 알린다.</summary>
    private string? LackOf(IReadOnlyDictionary<string, string>? row, Func<string, string?>? lacks)
    {
        if (row is null) return _options.Where(o => !o.ReadOnly).Select(o => lacks?.Invoke(o.Key)).Distinct().ToList() is [var same] ? same : null;

        return _rows.GetValueOrDefault(row["_key"])?.Option is { ReadOnly: false } option ? lacks?.Invoke(option.Key) : null;
    }

    /// <summary>표의 단추를 거치지 않는 작업(잠긴 까닭을 없애는 단추) — 결과를 잠깐 띄우고 다시 읽는다.</summary>
    private async Task RunAsync(Func<Task<string?>> run)
    {
        string? message;
        try
        {
            message = await run();
        }
        catch (Exception ex)
        {
            await Ask.ErrorAsync(ErrorText.Describe(ex));
            return;
        }

        if (message is null) return;

        await _table.ReloadAsync();
        AppServices.Dialogs.Toast(message);
    }

    /// <summary>편집 시트에서 바꿀 설정을 받아 저장한다. 바뀐 것이 없으면 그렇게 알리고, 취소면 null.</summary>
    private async Task<string?> EditAsync(OptionRow item)
    {
        var option = item.Option;
        if (option.ReadOnly)
        {
            await Ask.InfoAsync(Loc.T("GuestOptions_ReadOnly", item.Label));
            return null;
        }

        var config = _config; // 창에 보인 값의 digest 로 보내야 그 사이 바뀐 것을 덮어쓰지 않는다
        var done = Loc.T("GuestSettingsWindow_M04");

        async Task SaveAsync(IReadOnlyDictionary<string, string> changes, string? warning)
        {
            var changed = changes.Where(kv => config.Effective.GetValueOrDefault(kv.Key, "") != kv.Value)
                .ToDictionary(kv => kv.Key, kv => kv.Value, StringComparer.Ordinal);
            if (changed.Count == 0) return;

            var title = Loc.T("GuestOptions_EditTitle", item.Label);
            if (warning is not null && !await AppUi.ConfirmAsync(this, warning, title, destructive: true))
                throw new WriteCancelledException("PUT", option.Key);

            (AppServices.Dialogs.Sheet as FormSheet)?.ShowProgress(null, Loc.T("Common_Saving"));
            using var flow = warning is null ? null : AppUi.BeginWrite(title, confirmed: true);
            await _save(config.AddDigest(changed));
            done = Loc.T("GuestSettingsWindow_M06");
        }

        return await SubmitAsync(item, SaveAsync) ? done : null;
    }

    private async Task<string?> RevertAsync(OptionRow item)
    {
        var keys = item.Option.KeysForPending.Where(_config.PendingKeys.Contains).ToList();
        await _revert!(keys);
        return Loc.T("OptionsTab_Reverted", item.Label);
    }

    private static async Task<FormField> ChoiceAsync(GuestOption option, string current,
        Func<Task<IReadOnlyList<(string Value, string Label)>>> load)
    {
        try
        {
            return new FormField { Key = option.Key, LabelKey = option.LabelKey, Kind = FormFieldKind.Choice, Choices = await load(), Initial = current };
        }
        catch (ProxmoxApiException ex)
        {
            return new FormField { Key = option.Key, LabelKey = option.LabelKey, Initial = current,
                Hint = $"{Loc.T("FormDialog_ScanFailed", ErrorText.Describe(ex))}\n{Loc.T("GuestOptions_EmptyHint", Loc.T(option.EmptyLabelKey!))}" };
        }
    }

    /// <summary>입력 칸(여러 칸 편집기)이 있으면 그 폼을, 없으면 한 칸 시트를 띄운다. 취소면 false.</summary>
    /// <param name="save">바뀔 설정과, 저장하기 전에 물어볼 글(<see cref="OptionEditor.Warn" />).</param>
    private async Task<bool> SubmitAsync(OptionRow item, Func<IReadOnlyDictionary<string, string>, string?, Task> save)
    {
        var option = item.Option;
        // 설정에 없는 항목은 서버 기본값으로 편집을 시작한다
        var current = item.EffectiveRaw.Length > 0 ? item.EffectiveRaw : option.DefaultValue ?? string.Empty;

        if (option.Editor is { } editor)
        {
            // 서버가 모르는 칸은 뺀다 — 이미 켜져 있으면 끌 수 있게 둔다
            var fields = editor.Fields(current, _config.Effective)
                .Where(f => f.Initial == "1" || _target?.Accepts(f.Key) != false).ToList();
            return await FormDialog.SubmitAsync(Loc.T("GuestOptions_EditTitle", item.Label), fields,
                values => save(editor.Build(values, item.EffectiveRaw), editor.Warn?.Invoke(values, item.EffectiveRaw)), editor.Validate) is not null;
        }

        if (_choices.TryGetValue(option.Key, out var load))
            return await FormDialog.SubmitAsync(Loc.T("GuestOptions_EditTitle", item.Label), [await ChoiceAsync(option, current, load)],
                values => save(values, null)) is not null;

        return await OptionEditDialog.SubmitAsync(option, current, _config.Effective, value =>
        {
            // 기본값을 고르면 값 대신 삭제(웹 UI 의 deleteDefaultValue)
            var send = option.DeleteDefault && value == option.DefaultValue ? string.Empty : value;
            return save(new Dictionary<string, string>(StringComparer.Ordinal) { [option.Key] = send }, null);
        });
    }
}
