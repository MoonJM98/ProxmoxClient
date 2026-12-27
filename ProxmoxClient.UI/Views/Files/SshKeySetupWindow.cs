using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using ProxmoxClient.Core.Files;
using ProxmoxClient.Core.Vnc;
using ProxmoxClient.UI.Localization;
using ProxmoxClient.UI.Platform;
using ProxmoxClient.UI.Services;
using ProxmoxClient.UI.Views.Shared;
using ProxmoxClient.UI.Views.Storage;

namespace ProxmoxClient.UI.Views.Files;

/// <summary>SSH 키 설정 결과 — 새로 만든 키 경로와 암호(없으면 null). 만들지 않았으면 경로가 null.</summary>
public sealed record SshKeySetupResult(string? GeneratedPrivateKeyPath, string? GeneratedPassphrase);

/// <summary>
///     SSH 키 설정 — WPF SshKeySetupWindow 와 같은 두 탭(공개키 등록 · 새 키 만들기)과 같은 문구.
///     화면 스택의 페이지로 연다(대화상자 안에서 또 대화상자를 띄울 수 없으므로). 닫히면 <see cref="ShowAsync" /> 가 결과를 준다.
/// </summary>
internal sealed class SshKeySetupWindow : UserControl
{
    private sealed record KeyTypeOption(SshKeyType Type, string Label)
    {
        public override string ToString() => Label;
    }

    private const int FormWidth = 680;

    private readonly TaskCompletionSource<SshKeySetupResult> _done =
        new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly CancellationTokenSource _cancel = new();
    private readonly bool _certificateMode;
    private readonly SubTabsView _tabs;
    private readonly SuggestBox _existingKey = new();
    private readonly TextBox _publicKey = new() { IsReadOnly = true, TextWrapping = TextWrapping.Wrap, AcceptsReturn = true, [!HeightProperty] = TextScale.Size(85), FontFamily = Mono };
    private readonly Button _copyPublicKey;
    private readonly Button _savePublicKey;
    private readonly TextBlock _registrationDescription = new() { TextWrapping = TextWrapping.Wrap, Classes = { "subtle" } };
    private readonly StackPanel _registrationCommands = new();
    private readonly TextBox _commandBox = new() { IsReadOnly = true, TextWrapping = TextWrapping.Wrap, AcceptsReturn = true, [!HeightProperty] = TextScale.Size(205), FontFamily = Mono };
    private readonly Button _copyCommand;
    private readonly TextBlock _certificateDescription = new() { TextWrapping = TextWrapping.Wrap, Classes = { "subtle" }, IsVisible = false };
    private readonly ComboBox _keyType = new() { MinWidth = 200 };
    private readonly TextBox _newKeyPath = new();
    private readonly StackPanel _passphrasePanel = new() { Spacing = 4 };
    private readonly TextBlock _ed25519Hint = new() { TextWrapping = TextWrapping.Wrap, Classes = { "subtle" }, IsVisible = false, Text = Loc.T("SshSetup_Ed25519Hint") };
    private readonly TextBox _newPassphrase = new() { PasswordChar = '•' };
    private readonly TextBox _confirmPassphrase = new() { PasswordChar = '•' };
    private readonly TextBox _comment = new();
    private readonly TextBlock _status = new SelectableTextBlock { Classes = { "DialogStatus" }, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
    private readonly Button _generate;
    private string _pasteCommand = string.Empty;
    private string? _loadedKeyPath;
    private string? _passphrase;
    private string? _suggestedPath;
    private bool _busy;
    private bool _closed;
    private string? _generatedPath;
    private string? _generatedPassphrase;

    private static readonly FontFamily Mono = ProxmoxClient.UI.AppFonts.MonoText;

    private SshKeySetupWindow(string privateKeyPath, string? passphrase, string userName, bool certificateMode,
        bool defaultKeysMode)
    {
        _certificateMode = certificateMode;
        _passphrase = passphrase;

        _keyType.ItemsSource = new[]
        {
            new KeyTypeOption(SshKeyType.Rsa3072, Loc.T("SshSetup_Rsa3072")),
            new KeyTypeOption(SshKeyType.Ed25519, Loc.T("SshSetup_Ed25519"))
        };
        _keyType.SelectedIndex = 0;
        _comment.Text = userName.Length > 0 ? $"{userName}@ProxmoxClient" : "ProxmoxClient";
        var paths = !defaultKeysMode && !string.IsNullOrWhiteSpace(privateKeyPath)
            ? new List<string> { privateKeyPath } : SshKeySetup.DiscoverDefaultKeys().ToList();
        _existingKey.Fill(paths.Select(path => (path, path)));
        _existingKey.Text = !defaultKeysMode && privateKeyPath.Length > 0 ? privateKeyPath : paths.FirstOrDefault() ?? string.Empty;
        _registrationDescription.Text = Loc.T(certificateMode ? "SshSetup_CertificateRegistration" : "SshSetup_RegistrationDescription",
            userName.Length > 0 ? userName : Loc.T("SshSetup_TargetUser"));
        _registrationCommands.IsVisible = !certificateMode;
        _certificateDescription.IsVisible = certificateMode;
        _certificateDescription.Text = Loc.T("SshSetup_CertificateNote");

        _existingKey.TextChanged += InvalidatePublicKey;

        _copyPublicKey = IconButton("SshSetup_CopyPublicKey", "IconCopy");
        _savePublicKey = IconButton("SshSetup_SavePublicKey", "IconSave");
        _copyCommand = IconButton("SshSetup_CopyCommand", "IconCopy");
        _generate = IconButton("SshSetup_Generate", "IconKey");
        _generate.Classes.Add("accent");
        _generate.IsDefault = true;
        _generate.Click += async (_, _) => await GenerateAsync();
        var close = IconButton("Sftp_Close", "IconX");
        close.Click += (_, _) => _ = Navigator.For(this).PopAsync();
        _tabs = new SubTabsView([("SshSetup_RegistrationTab", RegistrationTab), ("SshSetup_GenerationTab", GenerationTab)]);
        _tabs.Changed += OnTabChanged;
        ClearPublicKey();
        OnTabChanged();
        if (_existingKey.Text.Length == 0) _tabs.Open("SshSetup_GenerationTab");
        var footer = new FormFooter(_status, FormWidth, close, _generate);
        Grid.SetRow(footer, 1);
        Content = new Grid { RowDefinitions = new RowDefinitions("*,Auto"), Children = { _tabs, footer } }; // 놓은 순서 = Tab 순서

        Navigator.OnClosed(this, () =>
        {
            _closed = true;
            _done.TrySetResult(CurrentResult());
            _cancel.Cancel();
            _passphrase = null;
            _newPassphrase.Text = string.Empty;
            _confirmPassphrase.Text = string.Empty;
        });
    }

    /// <summary>키 설정 페이지를 열고 닫힐 때까지 기다린다.</summary>
    public static async Task<SshKeySetupResult> ShowAsync(string privateKeyPath, string? passphrase, string userName,
        bool certificateMode, bool defaultKeysMode, Navigator navigator)
    {
        var view = new SshKeySetupWindow(privateKeyPath, passphrase, userName, certificateMode, defaultKeysMode);
        await navigator.PushViewAsync(Loc.T("SshSetup_Title"), view);
        return await view._done.Task;
    }

    /// <summary>검증 도구용 — 설정 화면 내용만 만든다(닫기·결과 없이).</summary>
    internal static Control Preview() => new SshKeySetupWindow(string.Empty, null, "root", false, true);

    private SshKeySetupResult CurrentResult() => new(_generatedPath, _generatedPassphrase);

    private Button IconButton(string labelKey, string iconKey) => ActionBar.IconButton(Loc.T(labelKey), iconKey, this, keepLabel: true);

    private void OnTabChanged()
    {
        _status.Text = string.Empty;
        _generate.IsVisible = _tabs.SelectedIndex == 1;
    }

    private Control RegistrationTab()
    {
        _copyPublicKey.Click += async (_, _) => await CopyAsync(_publicKey.Text);
        _savePublicKey.Click += async (_, _) => await SavePublicKeyAsync();
        _copyCommand.Click += async (_, _) =>
        {
            if (_pasteCommand.Length > 0) await CopyAsync(_pasteCommand);
        };
        var readKey = IconButton("SshSetup_ReadPublicKey", "IconKey");
        readKey.Click += async (_, _) => await ReadPublicKeyAsync();
        var docs = IconButton("SshSetup_OpenDocs", "IconExternal");
        docs.Click += async (_, _) => await OpenDocsAsync();

        _registrationCommands.Children.Add(_commandBox);
        _registrationCommands.Children.Add(new StackPanel
        {
            Margin = new Thickness(0, 8, 0, 12),
            Children = { _copyCommand }
        });
        _registrationCommands.Children.Add(Subtle(Loc.T("SshSetup_PasteCommandHint"), 0, 0, 8));
        _registrationCommands.Children.Add(Subtle(Loc.T("SshSetup_RegistrationNote")));

        var panel = new StackPanel { Spacing = 6 };
        panel.Children.Add(Label(Loc.T("SshSetup_PrivateKey")));
        var browseKey = IconButton("Sftp_Browse", "IconFolder");
        browseKey.Click += async (_, _) => await BrowseKeyAsync();
        panel.Children.Add(Row(browseKey, _existingKey));
        panel.Children.Add(Subtle(Loc.T("SshSetup_ExistingKeyHint"), 0, 0, 10));
        panel.Children.Add(readKey);
        panel.Children.Add(Label(Loc.T("SshSetup_PublicKey")));
        panel.Children.Add(_publicKey);
        panel.Children.Add(new WrapPanel { Margin = new Thickness(0, 2, 0, 8), Children = { _copyPublicKey, _savePublicKey } });
        panel.Children.Add(_registrationDescription);
        panel.Children.Add(_registrationCommands);
        panel.Children.Add(_certificateDescription);
        panel.Children.Add(docs);
        return Page(panel);
    }

    private Control GenerationTab()
    {
        _keyType.SelectionChanged += (_, _) => OnKeyTypeChanged();
        var pathRow = PlatformInfo.IsDesktop
            ? (Control)Row(BrowseNewPathButton(), _newKeyPath)
            : _newKeyPath;
        _passphrasePanel.Children.Add(Label(Loc.T("SshSetup_NewPassphrase")));
        _passphrasePanel.Children.Add(_newPassphrase);
        _passphrasePanel.Children.Add(Label(Loc.T("SshSetup_ConfirmPassphrase")));
        _passphrasePanel.Children.Add(_confirmPassphrase);
        _passphrasePanel.Children.Add(Subtle(Loc.T("SshSetup_PassphraseHint"), 0, 0, 8));

        var panel = new StackPanel { Spacing = 6 };
        panel.Children.Add(Subtle(Loc.T("SshSetup_GenerationHint"), 0, 0, 12));
        panel.Children.Add(Label(Loc.T("SshSetup_KeyType")));
        panel.Children.Add(_keyType);
        panel.Children.Add(Label(Loc.T("SshSetup_NewPath")));
        panel.Children.Add(pathRow);
        panel.Children.Add(_passphrasePanel);
        panel.Children.Add(_ed25519Hint);
        panel.Children.Add(Label(Loc.T("SshSetup_Comment")));
        panel.Children.Add(_comment);
        OnKeyTypeChanged();
        return Page(panel);
    }

    private static ScrollViewer Page(Control form) => new()
    {
        HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
        Content = new LeftColumn(form, FormWidth) { Classes = { "body" }, Margin = new Thickness(PlatformInfo.IsDesktop ? 20 : 12, 12) }
    };

    private Button BrowseNewPathButton()
    {
        var button = IconButton("Sftp_Browse", "IconFolder");
        button.Click += async (_, _) => await ChooseNewPathAsync();
        return button;
    }

    private static TextBlock Label(string text) => new() { Text = text, Classes = { "label" } };

    private static TextBlock Subtle(string text, double left = 0, double top = 0, double bottom = 0) => new()
    {
        Text = text, TextWrapping = TextWrapping.Wrap, Classes = { "subtle" }, Margin = new Thickness(left, top, 0, bottom)
    };

    private static Grid Row(Button button, Control input)
    {
        button.Margin = new Thickness(8, 0, 0, 0);
        Grid.SetColumn(button, 1);
        return new Grid { Margin = new Thickness(0, 0, 0, 6), ColumnDefinitions = new ColumnDefinitions("*,Auto"), Children = { input, button } };
    }

    private void OnKeyTypeChanged()
    {
        if (_keyType.SelectedItem is not KeyTypeOption option) return;

        var supportsPhrase = option.Type == SshKeyType.Rsa3072;
        _passphrasePanel.IsVisible = supportsPhrase;
        _ed25519Hint.IsVisible = !supportsPhrase;
        if (!supportsPhrase)
        {
            _newPassphrase.Text = string.Empty;
            _confirmPassphrase.Text = string.Empty;
        }

        if (_newKeyPath.Text is null or { Length: 0 } || _newKeyPath.Text == _suggestedPath)
        {
            _suggestedPath = SshKeySetup.DefaultPrivateKeyPath(option.Type);
            _newKeyPath.Text = _suggestedPath;
        }
    }

    private static string LocalPath(string input)
    {
        var path = Environment.ExpandEnvironmentVariables(input.Trim());
        if (path.StartsWith("~/", StringComparison.Ordinal) || path.StartsWith("~\\", StringComparison.Ordinal))
            path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), path[2..]);
        return Path.GetFullPath(path);
    }

    private async Task RunAsync(Func<Task> action)
    {
        if (_busy) return;
        _busy = true;
        _tabs.IsEnabled = _generate.IsEnabled = false;
        _status.Show(Loc.T("SshSetup_Working"));
        try { await action(); }
        catch (OperationCanceledException) { if (!_closed) _status.Show(Loc.T("GuestFiles_Cancelled")); }
        catch (Exception ex) { if (!_closed) _status.Show(Loc.T(ex.Message), StatusLevel.Error); }
        finally
        {
            _tabs.IsEnabled = _generate.IsEnabled = true;
            _busy = false;
        }
    }

    private async Task BrowseKeyAsync()
    {
        if (await StorageFiles.PickUploadAsync(this, Loc.T("Sftp_KeyFilter"), Loc.T("Sftp_PrivateKeyPath")) is not { } file)
            return;

        try
        {
            _existingKey.Text = await KeyFiles.LocalPathAsync(file);
        }
        catch (Exception ex) { _status.Show(Loc.T("FormDialog_FileReadFailed", ex.Message), StatusLevel.Error); }
    }

    private async Task ChooseNewPathAsync()
    {
        if (await StorageFiles.PickSaveAsync(this, Path.GetFileName(_newKeyPath.Text ?? string.Empty), zip: false)
            is { } file && file.TryGetLocalPath() is { } local)
            _newKeyPath.Text = local;
    }

    private async Task ReadPublicKeyAsync() => await RunAsync(async () =>
    {
        ClearPublicKey();
        if (string.IsNullOrWhiteSpace(_existingKey.Text)) throw new InvalidOperationException(Loc.T("Sftp_KeyPathRequired"));
        var path = LocalPath(_existingKey.Text);
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                var key = await Task.Run(() => SshKeySetup.ReadPublicKey(path, _passphrase), _cancel.Token);
                _cancel.Token.ThrowIfCancellationRequested();
                var ready = SetPublicKey(path, key);
                _status.Show(Loc.T(!ready ? "Sftp_RegistrationCommandLong"
                    : _certificateMode ? "SshSetup_CertificatePublicKeyReady" : "SshSetup_PublicKeyReady"),
                    ready ? StatusLevel.Good : StatusLevel.Warning);
                return;
            }
            catch (GuestFileException ex) when ((ex is SftpPassphraseRequiredException or SftpPassphraseException) && attempt < 2)
            {
                _cancel.Token.ThrowIfCancellationRequested();
                var result = await FormDialog.ShowAsync(Loc.T("SshSetup_UnlockKey"),
                [new() { Key = "passphrase", LabelKey = "Sftp_Passphrase", Kind = FormFieldKind.Password, Hint = ex.Message }]);
                if (result is null) throw new OperationCanceledException();
                _passphrase = result["passphrase"];
            }
        }
    });

    private bool SetPublicKey(string path, string publicKey)
    {
        var command = _certificateMode ? string.Empty : SshRegistrationGuide.CreateAuthorizedKeysCommand(publicKey);
        var pasteCommand = string.Empty;
        if (!_certificateMode)
        {
            try { pasteCommand = SshRegistrationGuide.CreatePasteCommand(publicKey); }
            catch (InvalidOperationException ex) when (ex.Message == "Sftp_RegistrationCommandLong") { }
        }
        _loadedKeyPath = path;
        _pasteCommand = pasteCommand;
        _publicKey.Text = publicKey;
        _commandBox.Text = command;
        _copyPublicKey.IsEnabled = _savePublicKey.IsEnabled = true;
        _copyCommand.IsEnabled = pasteCommand.Length > 0;
        return _certificateMode || pasteCommand.Length > 0;
    }

    private void ClearPublicKey()
    {
        _loadedKeyPath = null;
        _pasteCommand = string.Empty;
        _publicKey.Text = string.Empty;
        _commandBox.Text = string.Empty;
        _copyPublicKey.IsEnabled = _savePublicKey.IsEnabled = _copyCommand.IsEnabled = false;
    }

    private void InvalidatePublicKey()
    {
        if (_loadedKeyPath is null) return;
        try
        {
            if (!string.IsNullOrWhiteSpace(_existingKey.Text)
                && string.Equals(LocalPath(_existingKey.Text), _loadedKeyPath, StringComparison.OrdinalIgnoreCase)) return;
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or IOException) { }
        ClearPublicKey();
        if (!_busy) _status.Text = string.Empty;
    }

    private static async Task CopyAsync(string? value)
    {
        await ClipboardHelper.SetTextAsync(value ?? string.Empty);
    }

    private async Task SavePublicKeyAsync() => await RunAsync(async () =>
    {
        if (await StorageFiles.PickSaveAsync(this, (_loadedKeyPath is null ? "id_ed25519" : Path.GetFileName(_loadedKeyPath)) + ".pub",
                zip: false) is not { } file)
        {
            _status.Text = string.Empty;
            return;
        }

        await using var output = await file.OpenWriteAsync();
        await using var writer = new StreamWriter(output, new UTF8Encoding(false));
        await writer.WriteAsync((_publicKey.Text + "\n").AsMemory(), _cancel.Token);
        await writer.FlushAsync(_cancel.Token);
        _status.Show(Loc.T("SshSetup_PublicKeySaved", file.Name), StatusLevel.Good);
    });

    private async Task GenerateAsync() => await RunAsync(async () =>
    {
        if (string.IsNullOrWhiteSpace(_newKeyPath.Text)) throw new InvalidOperationException(Loc.T("Sftp_KeyPathRequired"));
        if (_newPassphrase.Text != _confirmPassphrase.Text)
            throw new InvalidOperationException(Loc.T("SshSetup_PassphraseMismatch"));
        if ((_newPassphrase.Text ?? string.Empty).Length > 1280) throw new InvalidOperationException(Loc.T("Sftp_PassphraseLong"));
        var type = _keyType.SelectedItem is KeyTypeOption choice ? choice.Type : SshKeyType.Rsa3072;
        var phrase = _newPassphrase.Text ?? string.Empty;
        var key = await SshKeySetup.GenerateAsync(LocalPath(_newKeyPath.Text), type, phrase, _comment.Text, _cancel.Token);
        _cancel.Token.ThrowIfCancellationRequested();
        _generatedPath = key.PrivateKeyPath;
        _generatedPassphrase = phrase.Length > 0 ? phrase : null;
        _passphrase = _generatedPassphrase;
        _existingKey.Text = key.PrivateKeyPath;
        SetPublicKey(key.PrivateKeyPath, key.PublicKey);
        _newPassphrase.Text = string.Empty;
        _confirmPassphrase.Text = string.Empty;
        _tabs.Open("SshSetup_RegistrationTab");
        _status.Show(Loc.T("SshSetup_Generated", key.PrivateKeyPath), StatusLevel.Good);
    });

    private async Task OpenDocsAsync()
    {
        try
        {
            if (TopLevel.GetTopLevel(this)?.Launcher is { } launcher)
                await launcher.LaunchUriAsync(new Uri("https://man.openbsd.org/sshd.8#AUTHORIZED_KEYS_FILE_FORMAT"));
        }
        catch (Exception ex) when (ex is InvalidOperationException or NotSupportedException or IOException)
        {
            _status.Show(ex.Message, StatusLevel.Error);
        }
    }
}

/// <summary>선택한 키 파일의 로컬 경로 — 데스크톱은 그대로, 안드로이드 콘텐츠 URI 는 앱 폴더에 복사해 둔다(접속할 때 읽는다).</summary>
internal static class KeyFiles
{
    public static async Task<string> LocalPathAsync(IStorageFile file)
    {
        if (file.TryGetLocalPath() is { } local) return local;

        // 고를 때마다 새 폴더 — 이름이 같은 다른 계정의 키를 덮지 않게
        var folder = Path.Combine(Path.GetDirectoryName(ConsoleSettingsStore.DefaultPath)!, "keys", $"{Guid.NewGuid():N}");
        Directory.CreateDirectory(folder);
        var target = Path.Combine(folder, StorageFiles.SafeFileName(file.Name));
        await using var source = await file.OpenReadAsync();
        await using var output = File.Create(target);
        await source.CopyToAsync(output);
        return target;
    }
}
