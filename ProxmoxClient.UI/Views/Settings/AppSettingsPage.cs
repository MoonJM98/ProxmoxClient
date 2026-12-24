using System.IO;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using ProxmoxClient.Core.Settings;
using ProxmoxClient.Core.Vnc;
using ProxmoxClient.UI.Localization;
using ProxmoxClient.UI.Platform;
using ProxmoxClient.UI.Services;
using ProxmoxClient.UI.Views.Controls;
using ProxmoxClient.UI.Views.Guest.Hardware;
using ProxmoxClient.UI.Views.Shared;

namespace ProxmoxClient.UI.Views.Settings;

/// <summary>
///     앱 설정(WPF AppSettingsWindow) — 일반(새로고침 간격·자동 새로고침·언어·용량 단위), 콘솔, SFTP.
///     저장은 Core <see cref="AppSettingsStore" /> 로 WPF 와 같은 파일에 쓴다. [저장] 하나가 일반·콘솔을 함께 저장하고 화면을 닫는다.
/// </summary>
public sealed class AppSettingsPage : UserControl
{
    /// <summary>표시 언어 — 번역 파일(App.{코드}.resx)을 추가하면 여기에 항목을 더한다.</summary>
    private static readonly (string Value, string Label)[] LanguageChoices =
    [
        (AppSettings.AutoLanguage, "AppSettings_LangAuto"),
        ("ko", "AppSettings_LangKo"),
        ("en", "AppSettings_LangEn")
    ];

    private static readonly (int Percent, string LabelKey)[] TextSizes =
        [(90, "Disp_TextSmall"), (100, "Disp_TextNormal"), (115, "Disp_TextLarge"), (130, "Disp_TextLargest")];

    private static readonly (string Value, string Label)[] ByteUnitChoices =
    [
        (nameof(ByteDisplayUnit.Auto), "AppSettings_ByteAuto"),
        (nameof(ByteDisplayUnit.KB), "KiB"),
        (nameof(ByteDisplayUnit.MB), "MiB"),
        (nameof(ByteDisplayUnit.GB), "GiB"),
        (nameof(ByteDisplayUnit.TB), "TiB")
    ];

    private readonly AppSettingsStore _store = new();
    private readonly Func<Task>? _saved;
    private readonly SettingsTabs _tabs;
    private readonly Button _save;
    private readonly Button _close;
    private readonly Border _footer;
    private readonly TextBlock _status = new() { Classes = { "DialogStatus" } };
    private AppSettings _current;
    private int _textPercent = TextScale.UserPercent; // 저장된 글자 크기 — 저장하지 않고 나가면 이 크기로 돌아간다

    private TextBox _interval = null!;
    private CheckBox _autoRefresh = null!;
    private ComboBox _textSize = null!;
    private ComboBox _language = null!;
    private ComboBox _byteUnit = null!;
    private CheckBox? _secureScreen;

    /// <summary>콘솔 탭 — 그 탭을 처음 볼 때 저장된 값을 읽어 채운다.</summary>
    private readonly ContentControl _consoleHost = new();
    private ConsoleSettingsPage? _console;

    /// <param name="current">지금 저장된 설정.</param>
    /// <param name="saved">저장을 마친 뒤 부를 것(메인 화면이 새 설정을 다시 읽는다). 없어도 된다.</param>
    public AppSettingsPage(AppSettings current, Func<Task>? saved = null)
    {
        _current = current.Normalize();
        _saved = saved;

        var general = BuildGeneral();
        var sftp = BuildSftp();
        _tabs = new SettingsTabs(
        [
            ("Settings_General", general),
            ("MainWindow_09", _consoleHost),
            ("Settings_Sftp", sftp)
        ], vertical: PlatformInfo.IsDesktop);
        _tabs.Changed += OnTabChanged;

        _save = ActionBar.IconButton(Loc.T("AppSettingsWindow_12"), "IconSave", this);
        _save.Classes.Add("DialogPrimaryButton");
        _save.IsDefault = true;
        _save.Click += async (_, _) => await SaveAsync();

        _close = ActionBar.IconButton(Loc.T("AppSettingsWindow_13"), "IconX", this);
        _close.Classes.Add("DialogButton");
        _close.IsCancel = true;
        _close.Click += (_, _) => Leave();

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 };
        DockPanel.SetDock(buttons, Dock.Right);
        buttons.Children.Add(_save);
        buttons.Children.Add(_close);

        _footer = new Border
        {
            Classes = { "DialogFooter" },
            Child = new DockPanel { Children = { buttons, _status } }
        };
        DockPanel.SetDock(_footer, Dock.Bottom);

        Content = new DockPanel { Children = { _footer, _tabs } };
        Navigator.OnClosed(this, () => TextScale.UserPercent = _textPercent);
    }

    private Control BuildGeneral()
    {
        var panel = new StackPanel { Margin = new Thickness(20, 16, 20, 10), Spacing = 10 };
        panel.Children.Add(Section("MainWindow_03"));

        _interval = HardwareInput.Numeric(false, PlatformInfo.IsDesktop ? 140 : 0);
        _interval.Text = _current.RefreshIntervalSeconds.ToString();
        panel.Children.Add(HardwareInput.Form(Loc.T("AppSettingsWindow_01"), _interval,
            Loc.T("AppSettingsWindow_M01", AppSettings.MinRefreshIntervalSeconds, AppSettings.MaxRefreshIntervalSeconds)));

        _autoRefresh = new CheckBox { Content = Loc.T("AppSettingsWindow_03") };
        _autoRefresh.IsChecked = _current.AutoRefreshOnStart;
        panel.Children.Add(HardwareInput.Form(Loc.T("AppSettingsWindow_02"), _autoRefresh));

        panel.Children.Add(Section("AppSettingsWindow_04"));

        _textSize = TextSizeBox();
        _textSize.WidthOnPc(200);
        panel.Children.Add(HardwareInput.Form(Loc.T("Disp_TextSize"), _textSize, PlatformInfo.IsTouch ? null
            : Loc.T("Disp_TextSizeHint", PlatformInfo.Shortcut("Ctrl+="), PlatformInfo.Shortcut("Ctrl+-"), PlatformInfo.Shortcut("Ctrl+0"))));

        _language = ChoiceBox.Create(LanguageChoices, _current.Language, stretch: !PlatformInfo.IsDesktop);
        _language.WidthOnPc(200);
        panel.Children.Add(HardwareInput.Form(Loc.T("AppSettingsWindow_05"), _language, Loc.T("AppSettingsWindow_06")));

        _byteUnit = ChoiceBox.Create(ByteUnitChoices, _current.ByteUnit.ToString(), stretch: !PlatformInfo.IsDesktop);
        _byteUnit.WidthOnPc(200);
        panel.Children.Add(HardwareInput.Form(Loc.T("AppSettingsWindow_07"), _byteUnit, Loc.T("AppSettingsWindow_08")));

        // 화면 보호 — 지원하는 플랫폼(Android)에서만
        if (ScreenSecurity.IsSupported)
        {
            panel.Children.Add(Section("Settings_Security"));
            _secureScreen = new CheckBox
            {
                Content = Loc.T("Settings_SecureScreenCheck"), IsChecked = _current.SecureScreen,
                Margin = new Thickness(0, 6, 0, 0)
            };
            panel.Children.Add(HardwareInput.Form(Loc.T("Settings_SecureScreen"), _secureScreen,
                Loc.T("Settings_SecureScreenHint")));
        }

        // 진단 — 앱 기록(처리하지 못한 오류) 보기·저장
        panel.Children.Add(Section("Settings_Diagnostics"));
        var view = ActionBar.IconButton(Loc.T("Settings_LogView"), "IconFile", this);
        view.Click += async (_, _) => await ShowLogAsync();
        var save = ActionBar.IconButton(Loc.T("Settings_LogSave"), "IconSave", this);
        save.Click += async (_, _) => await SaveLogAsync();
        var logButtons = new WrapPanel { Orientation = Orientation.Horizontal, ItemSpacing = 8, LineSpacing = 8 };
        logButtons.Children.Add(view);
        logButtons.Children.Add(save);
        panel.Children.Add(HardwareInput.Form(Loc.T("Settings_Log"), logButtons, Loc.T("Settings_LogHint")));

        return panel;
    }

    /// <summary>글자 크기 — 고르면 바로 그 크기로 보인다.</summary>
    private ComboBox TextSizeBox()
    {
        var sizes = TextSizes.Select(size => (size.Percent, Label: $"{Loc.T(size.LabelKey)} ({size.Percent}%)")).ToList();
        if (sizes.All(size => size.Percent != _textPercent)) sizes.Add((_textPercent, $"{_textPercent}%")); // 단축키로 고른 사이 값
        var box = ChoiceBox.Create([.. sizes.OrderBy(size => size.Percent).Select(size => ($"{size.Percent}", size.Label))],
            $"{_textPercent}", stretch: !PlatformInfo.IsDesktop);
        box.SelectionChanged += (_, _) => TextScale.UserPercent = int.Parse(ComboChoices.Selected(box));
        return box;
    }

    /// <summary>앱 기록 끝부분을 대화상자로(글은 선택·복사할 수 있다).</summary>
    private static Task ShowLogAsync()
    {
        var text = AppLog.ReadTail(16_000);
        return AppServices.Dialogs.AlertAsync(Loc.T("Settings_Log"), text.Length == 0 ? Loc.T("Settings_LogEmpty") : text);
    }

    /// <summary>앱 기록 전체(이전 파일 포함)를 고른 위치에 저장한다 — Android 는 시스템 파일 선택기(다운로드·드라이브 등).</summary>
    private async Task SaveLogAsync()
    {
        var text = AppLog.ReadAll();
        if (text.Length == 0)
        {
            AppServices.Dialogs.Toast(Loc.T("Settings_LogEmpty"));
            return;
        }

        if (TopLevel.GetTopLevel(this)?.StorageProvider is not { CanSave: true } provider)
        {
            await ClipboardHelper.SetTextAsync(text); // 저장할 수 없으면 클립보드로
            return;
        }

        try
        {
            var file = await provider.SaveFilePickerAsync(new Avalonia.Platform.Storage.FilePickerSaveOptions
            {
                SuggestedFileName = $"proxmoxclient-log-{DateTime.Now:yyyyMMdd-HHmmss}.txt",
                DefaultExtension = "txt",
                FileTypeChoices = [Avalonia.Platform.Storage.FilePickerFileTypes.TextPlain]
            });
            if (file is null) return;

            await using (var stream = await file.OpenWriteAsync())
            await using (var writer = new StreamWriter(stream, new System.Text.UTF8Encoding(false)))
                await writer.WriteAsync(text);
            AppServices.Dialogs.Toast(Loc.T("Settings_LogSaved"));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppServices.Dialogs.Toast(Loc.T("Settings_LogSaveFailed", ex.Message));
        }
    }

    private static Control BuildSftp()
    {
        // SFTP 접속·계정 편집기(WPF 설정 창의 SFTP 탭과 같은 편집기) — 닫기는 편집기 안의 [닫기]
        var editor = new Files.SftpProfilesEditor(null, allowConnect: false);
        editor.CloseRequested += (_, _) => Leave();
        return editor;
    }

    private void OnTabChanged(int index)
    {
        _footer.IsVisible = index != 2; // SFTP 탭은 편집기가 스스로 저장하고 닫는다
        _status.Text = string.Empty;
        if (index == 1 && _console is null) _ = LoadConsoleAsync();
    }

    private async Task LoadConsoleAsync()
    {
        var current = await new ConsoleSettingsStore().LoadAsync();
        _consoleHost.Content = _console ??= new ConsoleSettingsPage(current, embedded: true);
    }

    private async Task SaveAsync()
    {
        if (!int.TryParse(_interval.Text, out var seconds)
            || seconds < AppSettings.MinRefreshIntervalSeconds || seconds > AppSettings.MaxRefreshIntervalSeconds)
        {
            _tabs.SelectedIndex = 0; // 잘못된 값이 있는 탭을 보여 준다
            _status.Show(Loc.T("AppSettingsWindow_M02", AppSettings.MinRefreshIntervalSeconds,
                AppSettings.MaxRefreshIntervalSeconds), StatusLevel.Error);
            return;
        }

        var settings = (_current with
        {
            RefreshIntervalSeconds = seconds,
            AutoRefreshOnStart = _autoRefresh.IsChecked == true,
            TextPercent = TextScale.UserPercent,
            ByteUnit = Enum.TryParse<ByteDisplayUnit>(ComboChoices.Selected(_byteUnit), out var unit) ? unit : ByteDisplayUnit.Auto,
            Language = ComboChoices.Selected(_language) is { Length: > 0 } language ? language : AppSettings.AutoLanguage,
            SecureScreen = _secureScreen?.IsChecked == true || (_secureScreen is null && _current.SecureScreen)
        }).Normalize();

        _save.IsEnabled = false;
        try
        {
            if (_console is not null && !await _console.SaveAsync())
            {
                _tabs.SelectedIndex = 1;
                return;
            }

            await _store.SaveAsync(settings);
            if (settings.Language != _current.Language) AppServices.Dialogs.Toast(Loc.T("AppSettingsWindow_06"));
            _current = settings;
            _textPercent = settings.TextPercent;
            ByteFormatter.DisplayUnit = settings.ByteUnit;
            if (ScreenSecurity.IsSupported) ScreenSecurity.Set(settings.SecureScreen);
            if (_saved is not null) await _saved();
            Leave();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _status.Show(Loc.T("AppSettingsWindow_M03", ex.Message), StatusLevel.Error);
        }
        finally
        {
            _save.IsEnabled = true;
        }
    }

    private static void Leave()
    {
        _ = AppServices.Navigator.PopAsync();
    }

    private static TextBlock Section(string key)
    {
        return new TextBlock { Text = Loc.T(key), Classes = { "FormSection" } };
    }
}
