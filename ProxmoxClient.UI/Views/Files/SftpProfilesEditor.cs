using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using CommunityToolkit.Mvvm.Input;
using ProxmoxClient.Core.Files;
using ProxmoxClient.Core.Vnc;
using ProxmoxClient.UI.Localization;
using ProxmoxClient.UI.Platform;
using ProxmoxClient.UI.Services;
using ProxmoxClient.UI.Views.Main;
using ProxmoxClient.UI.Views.Shared;
using ProxmoxClient.UI.Views.Storage;
using static ProxmoxClient.Presentation.Files.SftpProfileRules;

namespace ProxmoxClient.UI.Views.Files;

/// <summary>
///     SFTP 접속·계정 편집 — WPF SftpProfilesEditor 와 같은 두 탭(접속 · 계정)과 같은 칸·문구·저장 규칙.
///     데스크톱은 WPF 와 같이 목록(왼쪽) + 입력(오른쪽), 휴대폰은 목록을 위에 두고 입력을 아래에 쌓는다. 저장·닫기는 스크롤 밖 아래에 있다.
///     키 파일은 데스크톱에서 그 경로를 그대로, 안드로이드에서는 앱 폴더로 복사해 둔 경로를 쓴다(<see cref="KeyFiles" />).
/// </summary>
internal sealed class SftpProfilesEditor : UserControl
{
    private sealed record AuthenticationOption(SftpAuthenticationMode Mode, string Label)
    {
        public override string ToString() => Label;
    }

    private sealed record SessionSecret(SftpAccountProfile Account, string Value);

    private const int ListWidth = 250;
    private const int FormWidth = 480;

    private readonly SftpProfileStore _store = new();
    private readonly SubTabsView _tabs;
    private readonly ProfilePage _connections;
    private readonly ProfilePage _accounts;
    private readonly ListBox _connectionList = new() { ItemTemplate = Named<SftpConnectionProfile>(profile => $"{profile.Host}:{profile.Port}") };
    private readonly ListBox _accountList = new() { ItemTemplate = Named<SftpAccountProfile>(account => account.UserName) };
    private readonly TextBox _connectionName = new();
    private readonly TextBox _hostBox = new();
    private readonly TextBox _portBox = new() { Text = "22" };
    private readonly ComboBox _accountChoice = new();
    private readonly TextBox _accountName = new();
    private readonly TextBox _userBox = new();
    private readonly ComboBox _authentication = new();
    private readonly TextBox _privateKeyBox = new();
    private readonly TextBox _certificateBox = new();
    private readonly TextBlock _defaultKeysHint = new() { Text = Loc.T("Sftp_DefaultKeysHint"), IsVisible = false, TextWrapping = TextWrapping.Wrap, Classes = { "subtle" } };
    private readonly StackPanel _privateKeyPanel = new();
    private readonly StackPanel _certificatePanel = new();
    private readonly TextBlock _secretLabel = Label("Sftp_Password");
    private readonly TextBox _passwordBox = new() { PasswordChar = '•' };
    private readonly TextBlock _secretHint = new() { TextWrapping = TextWrapping.Wrap, Classes = { "subtle" } };
    private readonly CheckBox _rememberBox = new();
    private readonly TextBlock _passwordState = new() { Classes = { "subtle" }, TextWrapping = TextWrapping.Wrap };
    private readonly Button _forgetSecret;
    private readonly Button _save;
    private readonly Button _useConnection;
    private readonly TextBlock _status = new SelectableTextBlock { Classes = { "DialogStatus" }, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
    private readonly Dictionary<Guid, SessionSecret> _sessionSecrets = [];
    private readonly AuthenticationOption[] _authOptions;
    private readonly bool _allowConnect;
    private ConsoleSettings _settings = new();
    private Guid _connectionId; // 새로 적는 것이면 아직 저장되지 않은 ID, 고른 것이 없으면 Empty
    private Guid _accountId;
    private bool _loading;
    private bool _busy;

    public SftpProfilesEditor(Guid? selectedProfileId, bool allowConnect)
    {
        _allowConnect = allowConnect;
        _connectionId = selectedProfileId ?? Guid.Empty;
        _authOptions =
        [
            new AuthenticationOption(SftpAuthenticationMode.Password, Loc.T("Sftp_AuthPassword")),
            new AuthenticationOption(SftpAuthenticationMode.PrivateKey, Loc.T("Sftp_AuthPrivateKey")),
            new AuthenticationOption(SftpAuthenticationMode.DefaultKeys, Loc.T("Sftp_AuthDefaultKeys")),
            new AuthenticationOption(SftpAuthenticationMode.Certificate, Loc.T("Sftp_AuthCertificate"))
        ];
        NumericText.Attach(_portBox, NumberRange.Port);
        _authentication.ItemsSource = _authOptions;
        _authentication.SelectedIndex = 0;

        _forgetSecret = ActionBar.IconButton(Loc.T("Sftp_ForgetPassword"), "IconTrash", this, keepLabel: true);
        _connections = ConnectionsPage();
        _accounts = AccountsPage();
        _tabs = new SubTabsView([("Sftp_Connections", () => _connections), ("Sftp_Accounts", () => _accounts)]);
        _tabs.Changed += () =>
        {
            _status.Text = string.Empty;
            UpdateButtons();
        };

        _save = ActionBar.IconButton(Loc.T("Sftp_SaveProfile"), "IconSave", this, keepLabel: true);
        _save.Click += async (_, _) => await RunAsync(async () =>
        {
            if (_tabs.SelectedIndex == 0) await SaveConnectionAsync();
            else await SaveAccountAsync();
            _status.Show(Loc.T("Sftp_Saved"), StatusLevel.Good);
        });
        _useConnection = ActionBar.IconButton(Loc.T("Sftp_UseForGuest"), "IconLogIn", this, keepLabel: true);
        _useConnection.IsDefault = true;
        _useConnection.Classes.Add("accent");
        _useConnection.Click += async (_, _) => await UseConnectionAsync();
        var close = ActionBar.IconButton(Loc.T("Sftp_Close"), "IconX", this, keepLabel: true);
        close.Click += (_, _) => CloseRequested?.Invoke(this, EventArgs.Empty);
        var footer = new FormFooter(_status, ListWidth + FormWidth, close, _save, _useConnection);
        Grid.SetRow(footer, 1);
        Content = new Grid { RowDefinitions = new RowDefinitions("*,Auto"), Children = { _tabs, footer } }; // 놓은 순서 = Tab 순서
        UpdateButtons();

        Loaded += OnFirstLoaded;
        Navigator.OnClosed(this, () =>
        {
            _passwordBox.Text = string.Empty;
            _sessionSecrets.Clear();
        });
    }

    /// <summary>키 설정 화면을 다녀와도 불린다 — 적던 값을 덮지 않게 처음 한 번만 채운다.</summary>
    private async void OnFirstLoaded(object? sender, RoutedEventArgs e)
    {
        Loaded -= OnFirstLoaded;
        await RunAsync(async () =>
        {
            await RefreshAsync();
            if (!_settings.SftpConnections.ContainsKey(_connectionId)) _connectionId = FirstConnection;
            _accountId = FirstAccount;
            FillConnection();
            FillAccount();
        });
    }

    /// <summary>접속 선택 — 페이지가 결과를 받아 닫는다.</summary>
    public event EventHandler? ConnectionSelected;

    /// <summary>닫기 단추 — 페이지가 닫는다.</summary>
    public event EventHandler? CloseRequested;

    public Guid? SelectedProfileId { get; private set; }

    public string? SelectedPassword { get; private set; }

    public SftpAccountProfile? SelectedAccount { get; private set; }

    private ProfilePage ConnectionsPage()
    {
        _connectionList.SelectionChanged += (_, _) =>
        {
            if (_loading || _connectionList.SelectedItem is not SftpConnectionProfile profile) return;
            _connectionId = profile.Id;
            FillConnection();
        };
        _portBox.WidthOnPc(140).HorizontalAlignment = PlatformInfo.IsDesktop ? HorizontalAlignment.Left : HorizontalAlignment.Stretch;
        _accountChoice.HorizontalAlignment = HorizontalAlignment.Stretch;
        var manage = ActionBar.IconButton(Loc.T("Sftp_ManageAccounts"), "IconUsers", this, keepLabel: true);
        manage.Click += (_, _) => ManageAccounts();

        var form = new StackPanel
        {
            Spacing = 4,
            Children =
            {
                Label("Sftp_ProfileName"), _connectionName,
                Label("Sftp_Host"), _hostBox,
                Label("Sftp_Port"), _portBox,
                Label("Sftp_Account"), WithButton(_accountChoice, manage)
            }
        };
        return new ProfilePage(_connectionList, form, "Files_NoSftpConnections", "IconServer", AddConnection, () => _ = RunAsync(DeleteConnectionAsync));
    }

    private ProfilePage AccountsPage()
    {
        _accountList.SelectionChanged += (_, _) =>
        {
            if (_loading || _accountList.SelectedItem is not SftpAccountProfile account) return;
            _accountId = account.Id;
            FillAccount();
        };

        _authentication.HorizontalAlignment = HorizontalAlignment.Stretch;
        _authentication.SelectionChanged += (_, _) => OnAuthenticationChanged();
        var keySetup = ActionBar.IconButton(Loc.T("Sftp_KeySetup"), "IconKey", this, keepLabel: true);
        keySetup.Margin = new Thickness(0, 4, 0, 0);
        keySetup.Click += async (_, _) => await RunAsync(OpenKeySetupAsync);

        _privateKeyPanel.Children.Add(Label("Sftp_PrivateKeyPath"));
        _privateKeyPanel.Children.Add(PathRow(_privateKeyBox, false));
        _certificatePanel.Children.Add(Label("Sftp_CertificatePath"));
        _certificatePanel.Children.Add(PathRow(_certificateBox, true));
        _certificatePanel.Children.Add(new TextBlock { Text = Loc.T("Sftp_CertificateHint"), TextWrapping = TextWrapping.Wrap, Classes = { "subtle" }, Margin = new Thickness(0, 4, 0, 10) });

        _forgetSecret.Click += async (_, _) => await RunAsync(async () =>
        {
            await _store.ForgetPasswordAsync(_accountId);
            _sessionSecrets.Remove(_accountId);
            await RefreshAsync();
            FillAccount();
        });

        var form = new StackPanel
        {
            Spacing = 4,
            Children =
            {
                Label("Sftp_ProfileName"), _accountName,
                Label("Sftp_User"), _userBox,
                Label("Sftp_Authentication"), _authentication,
                keySetup,
                _privateKeyPanel, _certificatePanel, _defaultKeysHint,
                _secretLabel, _passwordBox,
                _secretHint,
                _rememberBox,
                _passwordState,
                _forgetSecret
            }
        };
        return new ProfilePage(_accountList, form, "Files_NoSftpAccounts", "IconUsers", AddAccount, () => _ = RunAsync(DeleteAccountAsync));
    }

    /// <summary>목록의 줄 — 이름과 그 아래 흐린 글.</summary>
    private static FuncDataTemplate<T> Named<T>(Func<T, string> about) => new((item, _) => item is null ? null : new StackPanel
    {
        Margin = new Thickness(0, 2), Spacing = 2,
        Children = { new TextBlock { Text = $"{item}", FontWeight = FontWeight.SemiBold }, new TextBlock { Text = about(item), Classes = { "subtle" } } }
    });

    private static TextBlock Label(string key) => new() { Text = Loc.T(key), Classes = { "label" }, Margin = new Thickness(2, 6, 0, 4) };

    private static Grid WithButton(Control input, Button button)
    {
        button.Margin = new Thickness(8, 0, 0, 0);
        input.VerticalAlignment = VerticalAlignment.Stretch; // 휴대폰은 단추가 칸보다 높다
        Grid.SetColumn(button, 1);
        return new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), Children = { input, button } };
    }

    private Grid PathRow(TextBox box, bool certificate)
    {
        var browse = ActionBar.IconButton(Loc.T("Sftp_Browse"), "IconFolder", this, keepLabel: true);
        browse.Click += async (_, _) => await BrowsePathAsync(box, certificate);
        return WithButton(box, browse);
    }

    private void UpdateButtons()
    {
        var connections = _tabs.SelectedIndex == 0;
        _useConnection.IsVisible = _allowConnect && connections;
        _save.IsDefault = !_useConnection.IsVisible;
        _save.Classes.Set("accent", _save.IsDefault);
        _save.IsEnabled = _useConnection.IsEnabled = !_busy && (connections ? _connections : _accounts).IsEditing;
    }

    /// <summary>설정 화면은 탭 내용을 스크롤 안에 둔다 — 그 보이는 높이에 맞춰야 아래의 단추가 늘 보인다.</summary>
    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        if (this.FindAncestorOfType<ScrollViewer>() is { } outer)
            Bind(HeightProperty, outer.GetObservable(ScrollViewer.ViewportProperty, viewport => viewport.Height));
    }

    private async Task RunAsync(Func<Task> action)
    {
        if (_busy) return;
        _busy = true;
        _tabs.IsEnabled = false;
        UpdateButtons();
        _status.Text = string.Empty;
        try { await action(); }
        catch (Exception ex) { _status.Show(Loc.T(ex.Message), StatusLevel.Error); }
        finally
        {
            _tabs.IsEnabled = true;
            _busy = false;
            UpdateButtons();
        }
    }

    private Guid FirstConnection => (_connectionList.Items.FirstOrDefault() as SftpConnectionProfile)?.Id ?? Guid.Empty;

    private Guid FirstAccount => (_accountList.Items.FirstOrDefault() as SftpAccountProfile)?.Id ?? Guid.Empty;

    private void AddConnection()
    {
        _connectionId = Guid.NewGuid();
        FillConnection();
        if (_settings.SftpAccounts.Count == 1) _accountChoice.SelectedItem = _settings.SftpAccounts.Values.Single();
        FocusFirst(_connectionName);
    }

    private void AddAccount()
    {
        _accountId = Guid.NewGuid();
        FillAccount();
        FocusFirst(_accountName);
    }

    /// <summary>바로 적을 수 있게 첫 칸으로 — 손가락 화면은 키보드가 저절로 올라오므로 두지 않는다.</summary>
    private static void FocusFirst(TextBox box)
    {
        if (!PlatformInfo.IsTouch) Dispatcher.UIThread.Post(() => box.Focus()); // 숨어 있던 칸은 배치된 뒤에야 초점을 받는다
    }

    private async Task RefreshAsync()
    {
        var chosenAccount = (_accountChoice.SelectedItem as SftpAccountProfile)?.Id;
        var settings = await _store.LoadAsync();
        _settings = settings;
        _loading = true;
        try
        {
            _connectionList.ItemsSource = settings.SftpConnections.Values.OrderBy(p => p.Name).ToArray();
            _connectionList.SelectedItem = settings.SftpConnections.GetValueOrDefault(_connectionId);
            _accountList.ItemsSource = settings.SftpAccounts.Values.OrderBy(p => p.Name).ToArray();
            _accountList.SelectedItem = settings.SftpAccounts.GetValueOrDefault(_accountId);
            _accountChoice.ItemsSource = settings.SftpAccounts.Values.OrderBy(p => p.Name).ToArray();
            _accountChoice.SelectedItem = chosenAccount is { } id ? settings.SftpAccounts.GetValueOrDefault(id) : null;
        }
        finally { _loading = false; }
    }

    private void FillConnection()
    {
        var settings = _settings;
        var profile = settings.SftpConnections.GetValueOrDefault(_connectionId) ?? new SftpConnectionProfile { Id = _connectionId };
        _connectionName.Text = profile.Name;
        _hostBox.Text = profile.Host;
        _portBox.Text = profile.Port.ToString(CultureInfo.InvariantCulture);
        _loading = true;
        try
        {
            _accountChoice.SelectedItem = settings.SftpAccounts.GetValueOrDefault(profile.AccountId);
            _connectionList.SelectedItem = settings.SftpConnections.GetValueOrDefault(_connectionId);
        }
        finally { _loading = false; }
        _connections.Show(editing: _connectionId != Guid.Empty, saved: settings.SftpConnections.ContainsKey(_connectionId));
        _status.Text = string.Empty;
        UpdateButtons();
    }

    private void FillAccount()
    {
        var account = _settings.SftpAccounts.GetValueOrDefault(_accountId) ?? new SftpAccountProfile { Id = _accountId };
        _loading = true;
        try
        {
            _accountList.SelectedItem = _settings.SftpAccounts.GetValueOrDefault(_accountId);
            _accountName.Text = account.Name;
            _userBox.Text = account.UserName;
            SelectAuthentication(account.AuthenticationMode);
            _privateKeyBox.Text = account.PrivateKeyPath;
            _certificateBox.Text = account.CertificatePath;
            _rememberBox.IsChecked = account.RememberSecret;
            _passwordBox.Text = string.Empty;
            UpdateAuthenticationControls(account);
        }
        finally { _loading = false; }
        _accounts.Show(editing: _accountId != Guid.Empty, saved: _settings.SftpAccounts.ContainsKey(_accountId));
        _status.Text = string.Empty;
        UpdateButtons();
    }

    private async Task DeleteConnectionAsync()
    {
        var profile = _settings.SftpConnections[_connectionId];
        var text = Loc.T("Mb_SftpDeleteConnection", profile.Name, profile.Host);
        if (_settings.GuestFileConnections.Values.Count(c => c.SftpProfileId == profile.Id) is var guests and > 0)
            text += "\n\n" + Loc.T("Mb_SftpDeleteConnectionGuests", guests);
        if (!await ConfirmDeleteAsync(text)) return;

        await _store.DeleteConnectionAsync(profile.Id);
        await RefreshAsync();
        _connectionId = FirstConnection;
        FillConnection();
    }

    private async Task DeleteAccountAsync()
    {
        var account = _settings.SftpAccounts[_accountId];
        // 저장소도 막지만, 지울 수 없는 것을 먼저 묻지 않게
        if (_settings.SftpConnections.Values.Any(c => c.AccountId == account.Id))
            throw new InvalidOperationException("Sftp_AccountInUse");
        var remembered = GuestSecrets.Read(account.SecretTarget) is not null;
        if (!await ConfirmDeleteAsync(Loc.T(remembered ? "Mb_SftpDeleteAccountSecret" : "Mb_SftpDeleteAccount", account.Name, account.UserName)))
            return;

        await _store.DeleteAccountAsync(account.Id);
        _sessionSecrets.Remove(account.Id);
        await RefreshAsync();
        _accountId = FirstAccount;
        FillAccount();
    }

    private static Task<bool> ConfirmDeleteAsync(string text)
    {
        return AppServices.Dialogs.ConfirmAsync(Loc.T("FirewallWindow_M08"), text, Loc.T("Sftp_Delete"), true);
    }

    private void SelectAuthentication(SftpAuthenticationMode mode)
    {
        var index = Array.FindIndex(_authOptions, o => o.Mode == mode);
        _authentication.SelectedIndex = index < 0 ? 0 : index;
    }

    private SftpAuthenticationMode CurrentAuthentication =>
        _authentication.SelectedItem is AuthenticationOption option ? option.Mode : SftpAuthenticationMode.Password;

    private void UpdateAuthenticationControls(SftpAccountProfile? account = null)
    {
        var mode = CurrentAuthentication;
        var usesKey = mode != SftpAuthenticationMode.Password;
        _privateKeyPanel.IsVisible = mode is SftpAuthenticationMode.PrivateKey or SftpAuthenticationMode.Certificate;
        _certificatePanel.IsVisible = mode == SftpAuthenticationMode.Certificate;
        _defaultKeysHint.IsVisible = mode == SftpAuthenticationMode.DefaultKeys;
        _secretLabel.Text = Loc.T(usesKey ? "Sftp_Passphrase" : "Sftp_Password");
        _secretHint.Text = Loc.T(usesKey ? "Sftp_PassphraseHint" : "Sftp_AccountPasswordHint");
        _rememberBox.Content = Loc.T(usesKey ? "Sftp_RememberPassphrase" : "Sftp_Remember");
        _forgetSecret.Content = Loc.T(usesKey ? "Sftp_ForgetPassphrase" : "Sftp_ForgetPassword");
        ToolTip.SetTip(_forgetSecret, _forgetSecret.Content);
        var stored = account ?? _settings.SftpAccounts.GetValueOrDefault(_accountId);
        var saved = stored is not null && stored.AuthenticationMode == mode && GuestSecrets.Read(stored.SecretTarget) is not null;
        _passwordState.Text = Loc.T(usesKey
            ? saved ? "Sftp_HasSavedPassphrase" : "Sftp_NoSavedPassphrase"
            : saved ? "Sftp_HasSavedPassword" : "Sftp_NoSavedPassword");
        _forgetSecret.IsVisible = saved;
    }

    private void OnAuthenticationChanged()
    {
        if (_loading) return;
        _passwordBox.Text = string.Empty;
        _sessionSecrets.Remove(_accountId);
        var account = _settings.SftpAccounts.GetValueOrDefault(_accountId);
        _rememberBox.IsChecked = account is not null && account.AuthenticationMode == CurrentAuthentication && account.RememberSecret;
        UpdateAuthenticationControls(account);
    }

    private void ManageAccounts()
    {
        _tabs.Open("Sftp_Accounts");
        if (_accountChoice.SelectedItem is SftpAccountProfile account)
        {
            _accountId = account.Id;
            FillAccount();
        }
        else if (!_accounts.IsEditing)
        {
            AddAccount();
        }
    }

    private async Task BrowsePathAsync(TextBox target, bool certificate)
    {
        var file = await StorageFiles.PickUploadAsync(this,
            Loc.T(certificate ? "Sftp_CertificateFilter" : "Sftp_KeyFilter"),
            Loc.T(certificate ? "Sftp_CertificatePath" : "Sftp_PrivateKeyPath"));
        if (file is null) return;

        try
        {
            target.Text = await KeyFiles.LocalPathAsync(file);
        }
        catch (Exception ex) { _status.Show(Loc.T("FormDialog_FileReadFailed", ex.Message), StatusLevel.Error); }
    }

    private async Task OpenKeySetupAsync()
    {
        var mode = CurrentAuthentication;
        var path = mode is SftpAuthenticationMode.PrivateKey or SftpAuthenticationMode.Certificate
            ? _privateKeyBox.Text ?? string.Empty : string.Empty;
        var passphrase = mode != SftpAuthenticationMode.Password && _passwordBox.Text is { Length: > 0 } typed
            ? typed : null;
        var result = await SshKeySetupWindow.ShowAsync(path, passphrase, _userBox.Text?.Trim() ?? string.Empty,
            mode == SftpAuthenticationMode.Certificate, mode == SftpAuthenticationMode.DefaultKeys, Navigator.For(this));
        if (string.IsNullOrWhiteSpace(result.GeneratedPrivateKeyPath)) return;

        _sessionSecrets.Remove(_accountId);
        _passwordBox.Text = string.Empty;
        if (mode != SftpAuthenticationMode.Certificate)
            SelectAuthentication(SftpAuthenticationMode.PrivateKey);
        else
        {
            _certificateBox.Text = string.Empty;
            _status.Show(Loc.T("SshSetup_NewCertificateRequired"), StatusLevel.Warning);
        }
        _privateKeyBox.Text = result.GeneratedPrivateKeyPath;
        if (result.GeneratedPassphrase is { } generatedPassphrase) _passwordBox.Text = generatedPassphrase;
    }

    private async Task SaveConnectionAsync()
    {
        if (string.IsNullOrWhiteSpace(_connectionName.Text) || string.IsNullOrWhiteSpace(_hostBox.Text))
            throw new InvalidOperationException("Sftp_RequiredFields");
        if (!int.TryParse(_portBox.Text?.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var port) || port is < 1 or > 65535)
            throw new InvalidOperationException("Sftp_BadPort");
        if (_accountChoice.SelectedItem is not SftpAccountProfile account)
            throw new InvalidOperationException("Sftp_SelectAccount");
        await _store.SaveConnectionAsync(new SftpConnectionProfile
        {
            Id = _connectionId, Name = _connectionName.Text ?? string.Empty, Host = _hostBox.Text ?? string.Empty,
            Port = port, AccountId = account.Id
        }.Normalize());
        await RefreshAsync();
        FillConnection();
    }

    private async Task SaveAccountAsync()
    {
        if (string.IsNullOrWhiteSpace(_accountName.Text) || string.IsNullOrWhiteSpace(_userBox.Text))
            throw new InvalidOperationException("Sftp_RequiredFields");
        var mode = CurrentAuthentication;
        var password = _passwordBox.Text ?? string.Empty;
        if (password.Length > 1280)
            throw new InvalidOperationException(mode == SftpAuthenticationMode.Password ? "Sftp_PasswordLong" : "Sftp_PassphraseLong");
        if ((mode is SftpAuthenticationMode.PrivateKey or SftpAuthenticationMode.Certificate) && string.IsNullOrWhiteSpace(_privateKeyBox.Text))
            throw new InvalidOperationException("Sftp_KeyPathRequired");
        if (mode == SftpAuthenticationMode.Certificate && string.IsNullOrWhiteSpace(_certificateBox.Text))
            throw new InvalidOperationException("Sftp_CertificatePathRequired");
        var old = _settings.SftpAccounts.GetValueOrDefault(_accountId);
        var account = ((old ?? new SftpAccountProfile()) with
        {
            Id = _accountId, Name = _accountName.Text ?? string.Empty, UserName = _userBox.Text ?? string.Empty,
            AuthenticationMode = mode,
            PrivateKeyPath = mode is SftpAuthenticationMode.PrivateKey or SftpAuthenticationMode.Certificate ? LocalKeyPath(_privateKeyBox.Text ?? string.Empty) : string.Empty,
            CertificatePath = mode == SftpAuthenticationMode.Certificate ? LocalKeyPath(_certificateBox.Text ?? string.Empty) : string.Empty,
            RememberPassword = mode == SftpAuthenticationMode.Password && _rememberBox.IsChecked == true,
            RememberPassphrase = mode != SftpAuthenticationMode.Password && _rememberBox.IsChecked == true
        }).Normalize();
        if ((mode is SftpAuthenticationMode.PrivateKey or SftpAuthenticationMode.Certificate) && !File.Exists(account.PrivateKeyPath))
            throw new InvalidOperationException("Sftp_KeyFileMissing");
        if (mode == SftpAuthenticationMode.Certificate && !File.Exists(account.CertificatePath))
            throw new InvalidOperationException("Sftp_CertificateFileMissing");
        var secret = password.Length > 0 ? password : null;
        var retained = _sessionSecrets.GetValueOrDefault(account.Id);
        var canRetain = old is not null && retained is not null
            && SameAuthentication(old, account) && SameAuthentication(retained.Account, old);
        var saved = await _store.SaveAccountAsync(account, secret);
        var savedAccount = saved.SftpAccounts[account.Id];
        _sessionSecrets.Remove(account.Id);
        await RefreshAsync();
        if (!savedAccount.RememberSecret && _settings.SftpAccounts.TryGetValue(account.Id, out var current)
            && SameAuthentication(savedAccount, current))
        {
            if (secret is not null) _sessionSecrets[account.Id] = new SessionSecret(savedAccount, secret);
            else if (canRetain) _sessionSecrets[account.Id] = new SessionSecret(savedAccount, retained!.Value);
        }
        FillAccount();
        _accountChoice.SelectedItem ??= _settings.SftpAccounts.GetValueOrDefault(account.Id);
    }

    private async Task UseConnectionAsync()
    {
        await RunAsync(async () =>
        {
            await SaveConnectionAsync();
            SelectedProfileId = _connectionId;
            var account = _settings.SftpAccounts[_settings.SftpConnections[_connectionId].AccountId];
            SelectedAccount = account;
            SelectedPassword = _sessionSecrets.TryGetValue(account.Id, out var secret) && SameAuthentication(secret.Account, account)
                ? secret.Value : null;
            ConnectionSelected?.Invoke(this, EventArgs.Empty);
        });
    }

    /// <summary>탭 하나 — 저장한 것의 목록과 고른 것의 입력 칸. 저장한 것이 없으면 그 대신 안내와 [추가]를 보인다.</summary>
    private sealed class ProfilePage : Panel
    {
        private readonly Control _editor;
        private readonly EmptyNote _note;
        private readonly Button _delete;

        public ProfilePage(ListBox list, Control form, string emptyKey, string iconKey, Action add, Action delete)
        {
            var addButton = ActionBar.IconButton(Loc.T("Sftp_Add"), "IconPlus", this);
            addButton.Click += (_, _) => add();
            _delete = ActionBar.IconButton(Loc.T("Sftp_Delete"), "IconTrash", this, keepLabel: true);
            ActionBar.MarkDanger(_delete, addButton);
            _delete.Click += (_, _) => delete();
            var buttons = new WrapPanel { Margin = new Thickness(0, 0, 0, 4), Children = { addButton, _delete } };

            Control content;
            if (PlatformInfo.IsDesktop)
            {
                DockPanel.SetDock(buttons, Dock.Top);
                var side = new ColumnDefinition(2, GridUnitType.Star); // 좁으면 목록도 함께 줄어 입력 칸이 남게
                var fields = new LeftColumn(form, FormWidth);
                Grid.SetColumn(fields, 1);
                var grid = new Grid
                {
                    Margin = new Thickness(20, 12),
                    ColumnDefinitions = { side, new ColumnDefinition(3, GridUnitType.Star) },
                    Children = { new DockPanel { Margin = new Thickness(0, 0, 20, 0), Children = { buttons, list } }, fields }
                };
                TextScale.Watch(grid, _ => side.MaxWidth = TextScale.Of(ListWidth));
                content = grid;
            }
            else
            {
                list.MaxHeight = 170;
                list.Classes.Add("cards");
                content = new StackPanel { Classes = { "body" }, Margin = new Thickness(12), Spacing = 6, Children = { buttons, list, form } };
            }

            _editor = new ScrollViewer { HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Content = content, IsVisible = false };
            _note = new EmptyNote
            {
                Icon = StorageFiles.Icon(iconKey), Text = Loc.T(emptyKey), ButtonText = Loc.T("Sftp_Add"), Command = new RelayCommand(add), IsVisible = false
            };
            Children.AddRange([_editor, new LeftColumn(_note, ListWidth + FormWidth)]);
        }

        public bool IsEditing => _editor.IsVisible;

        /// <param name="editing">고르거나 새로 적는 것이 있다.</param>
        /// <param name="saved">이미 저장한 것이다 — 지울 수 있다.</param>
        public void Show(bool editing, bool saved)
        {
            _editor.IsVisible = editing;
            _note.IsVisible = !editing;
            _delete.IsEnabled = saved;
        }
    }
}
