using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Net.Codecrete.QrCodeGenerator;
using ProxmoxClient.Core.Api;
using ProxmoxClient.UI.Localization;
using ProxmoxClient.UI.Platform;
using ProxmoxClient.UI.Services;
using ProxmoxClient.UI.Views.Shared;
using static ProxmoxClient.Presentation.Shared.FormHelpers;

namespace ProxmoxClient.UI.Views.Datacenter;

/// <summary>
///     인증 앱(TOTP) 등록 — QR·비밀 값과 확인 코드를 한 창에 둔다. 서버가 거절해도 비밀 값은 그대로라 새 코드만 적으면 된다.
/// </summary>
internal sealed class TotpSheet : FormSheet
{
    private const double QrSide = 220;

    private readonly ProxmoxApiClient _api;
    private readonly string _issuer;
    private readonly string _secret = TfaRegistration.NewSecret();
    private readonly QrCodeView _qr = new();
    private readonly List<FormInput> _inputs;

    private TotpSheet(ProxmoxApiClient api, FormField user, string issuer) : base(L.T("DcTfa_AddTotp"), "Gs_TotpRegister")
    {
        _api = api;
        _issuer = issuer;
        _inputs = new List<FormField>
        {
            user,
            new() { Key = "description", LabelKey = "Table_Description", Initial = "TOTP", Required = true },
            new() { Key = "value", LabelKey = "DcTfa_Code", Required = true, Number = new NumberRange(0, 999_999),
                Check = code => code.Length == 6 ? null : L.T("DcTfa_CodeInvalid") },
            new() { Key = "password", LabelKey = "DcUsers_MyPassword", Kind = FormFieldKind.Password, Required = true }
        }.Where(field => field.Key != "password" || !api.IsRoot) // 서버가 root@pam 에게는 묻지 않는다
            .Select(field => new FormInput(field, Values)).ToList();
        _inputs[0].Changed += ShowQr;
        ShowQr();

        var hint = new TextBlock { Text = L.T("Gs_TotpHint"), TextWrapping = TextWrapping.Wrap };
        var secret = CopyBox.Create("DcTfa_SecretManual", _secret);
        if (PlatformInfo.IsDesktop)
        {
            _qr.VerticalAlignment = VerticalAlignment.Top;
            Body.Add(Columns("*,12,*", _inputs[0], _inputs[1]));
            Body.Add(Columns($"{QrSide},16,*", _qr, Stack([hint, secret, .. _inputs.Skip(2)])));
        }
        else
        {
            // 제 화면은 찍을 수 없으니 QR 은 접어 둔다
            var fold = new Expander { Header = L.T("Gs_TotpOtherDevice"), Content = _qr, HorizontalAlignment = HorizontalAlignment.Stretch };
            Body.AddRange([_inputs[0], _inputs[1], hint, OpenAppButton(), secret, fold, .. _inputs.Skip(2)]);
        }
    }

    /// <summary>창을 띄우고 등록할 때까지 기다린다 — 취소하면 false.</summary>
    /// <param name="user">누구의 인증 앱인지 고르는 칸.</param>
    public static async Task<bool> ShowAsync(ProxmoxApiClient api, FormField user)
    {
        return await new TotpSheet(api, user, $"Proxmox VE - {await ServerNameAsync(api)}").RunAsync();
    }

    /// <summary>인증 앱의 목록에서 다른 서버와 구별되는 이름 — 클러스터, 없으면 노드.</summary>
    private static async Task<string> ServerNameAsync(ProxmoxApiClient api)
    {
        try
        {
            var rows = await api.Cluster.StatusAsync();
            return Value(rows.FirstOrDefault(row => Value(row, "type") == "cluster") ?? rows.First(row => Value(row, "local") == "1"), "name");
        }
        catch (ProxmoxApiException)
        {
            return api.Profile.Host; // 볼 권한이 없다
        }
    }

    /// <summary>코드까지 적었으면 앱에 이미 넣은 것이다 — 닫으면 처음부터 다시 해야 한다.</summary>
    protected override bool HasDraft => _inputs[2].Value.Length > 0;

    private string Address => TfaRegistration.TotpUri(_issuer, _inputs[0].Value, _secret);

    private void ShowQr() => _qr.Text = Address;

    protected override bool Check()
    {
        var wrong = _inputs.Where(input => !input.Check()).ToList();
        if (wrong.Count > 0) Focus(wrong[0]);
        return wrong.Count == 0;
    }

    protected override async Task SendAsync()
    {
        var form = Values();
        form.Remove("userid", out var user);
        form["type"] = "totp";
        form["totp"] = Address;
        using var flow = WriteConfirmation.Begin(Title, changes: _ => FormChanges.Lines([_inputs[0].Field, _inputs[1].Field], Values(), changedOnly: false));
        await _api.Tfa.AddAsync(user!, form);
    }

    protected override void ShowRefusal(ProxmoxApiException ex)
    {
        base.ShowRefusal(ex);
        if (!ex.Message.Contains("TOTP")) return; // 암호나 권한 탓이면 코드는 그대로 둔다

        Error.Text += "\n" + L.T("Gs_TotpNewCode");
        _inputs[2].Fill(string.Empty);
        Focus(_inputs[2]);
    }

    private Dictionary<string, string> Values()
    {
        return _inputs.ToDictionary(input => input.Field.Key, input => input.Value, StringComparer.Ordinal);
    }

    /// <summary>손가락 화면에서는 키보드가 까닭을 가리므로 옮기지 않는다.</summary>
    private static void Focus(FormInput input)
    {
        if (!PlatformInfo.IsTouch) Dispatcher.UIThread.Post(input.FocusEditor);
    }

    /// <summary>이 기기의 인증 앱에 바로 넣는다.</summary>
    private Button OpenAppButton()
    {
        var open = new Button { Content = L.T("Gs_TotpOpenApp"), Classes = { "wide" } };
        open.Click += async (_, _) =>
        {
            if (TopLevel.GetTopLevel(this)?.Launcher is not { } launcher || !await launcher.LaunchUriAsync(new Uri(Address)))
                AppServices.Dialogs.Toast(L.T("Gs_TotpNoApp"));
        };
        return open;
    }

    private static StackPanel Stack(IEnumerable<Control> items)
    {
        var stack = new StackPanel { Spacing = 10 };
        stack.Children.AddRange(items);
        return stack;
    }

    private static Grid Columns(string widths, Control left, Control right)
    {
        Grid.SetColumn(right, 2);
        return new Grid { ColumnDefinitions = ColumnDefinitions.Parse(widths), Children = { left, right } };
    }
}

/// <summary>
///     QR 모듈을 흰 여백과 함께 검은 사각형으로 그리는 컨트롤. 화면 폭에 맞춰 줄어들고(최대 260px), 한 번 만든
///     기하 도형을 다시 쓴다. 비트맵이 아니라서 배율과 무관하게 또렷하다.
/// </summary>
public sealed class QrCodeView : Control
{
    private const int QuietZone = 4;
    private const double MaxSide = 260;

    private QrCode _qr = QrCode.EncodeText(string.Empty, QrCode.Ecc.Medium);
    private StreamGeometry? _modules;

    public string Text
    {
        set
        {
            _qr = QrCode.EncodeText(value, QrCode.Ecc.Medium);
            _modules = null;
            InvalidateVisual();
        }
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        var side = Math.Min(MaxSide, double.IsFinite(availableSize.Width) ? availableSize.Width : MaxSide);
        return new Size(side, side);
    }

    public override void Render(DrawingContext context)
    {
        var side = Math.Min(Bounds.Width, Bounds.Height);
        if (side <= 0) return;

        var total = _qr.Size + QuietZone * 2;
        var cell = side / total;
        context.FillRectangle(Brushes.White, new Rect(0, 0, side, side));
        context.DrawGeometry(Brushes.Black, null, Modules(cell));
    }

    /// <summary>검은 모듈 하나를 사각형 하나로 — 한 기하 도형에 모아 그린다.</summary>
    private StreamGeometry Modules(double cell)
    {
        if (_modules is not null && Math.Abs(_cell - cell) < 0.0001) return _modules;

        var geometry = new StreamGeometry();
        using (var ctx = geometry.Open())
        {
            for (var y = 0; y < _qr.Size; y++)
            for (var x = 0; x < _qr.Size; x++)
            {
                if (!_qr.GetModule(x, y)) continue;
                var left = (x + QuietZone) * cell;
                var top = (y + QuietZone) * cell;
                ctx.BeginFigure(new Point(left, top), true);
                ctx.LineTo(new Point(left + cell, top));
                ctx.LineTo(new Point(left + cell, top + cell));
                ctx.LineTo(new Point(left, top + cell));
                ctx.EndFigure(true);
            }
        }

        _modules = geometry;
        _cell = cell;
        return geometry;
    }

    private double _cell;
}
