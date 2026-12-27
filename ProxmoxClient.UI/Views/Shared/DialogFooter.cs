using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.VisualTree;
using ProxmoxClient.UI.Platform;
using ProxmoxClient.UI.Services;

namespace ProxmoxClient.UI.Views.Shared;

/// <summary>
///     화면 맨 아래(스크롤 밖)의 확인 줄. PC·태블릿은 입력 칸의 오른쪽 끝에 맞춘 [취소][주 단추]이고 Esc·Enter 가 누른다.
///     휴대폰은 주 단추가 폭을 채운다.
/// </summary>
public sealed class DialogFooter : Border
{
    /// <summary>화면에 붙은 것들 — 남는 알림이 이 위로 비킨다.</summary>
    private static readonly List<Control> Attached = [];

    private TopLevel? _top;

    public DialogFooter()
    {
        Track(this);
    }

    public Button? Primary { get; set; }

    /// <summary>휴대폰은 뒤로 가기가 있어 감춘다 — 뜻이 다른 단추로 바뀔 때는 화면이 다시 보인다.</summary>
    public Button? Cancel { get; set; }

    /// <summary>단계가 있는 화면의 [이전] — 주 단추 옆에 오고, 취소는 왼쪽 끝으로 간다.</summary>
    public Button? Previous { get; set; }

    /// <summary>단추 줄의 왼쪽에 둘 것(되돌리기·고급).</summary>
    public List<Control> Left { get; } = [];

    /// <summary>안내와 결과 글(DialogStatus) — PC 는 단추 왼쪽에, 그 자리에 다른 것이 있거나 휴대폰이면 단추 위에.</summary>
    public TextBlock? Status { get; set; }

    /// <summary>입력 칸의 폭(<see cref="LeftColumn" />).</summary>
    public int FormWidth { get; set; } = LeftColumn.Wide;

    /// <summary>입력 칸을 가운데에 둔 화면(로그인에서 이어지는 것) — 단추도 가운데로 모은다.</summary>
    public bool Centered { get; set; }

    protected override Type StyleKeyOverride => typeof(Border);

    /// <summary>남는 알림이 이 줄 위로 비키게 한다.</summary>
    internal static void Track(Control footer)
    {
        footer.AttachedToVisualTree += (_, _) => Attached.Add(footer);
        footer.DetachedFromVisualTree += (_, _) => Attached.Remove(footer);
    }

    /// <summary><paramref name="layer" /> 뒤의 화면에서 확인 줄이 차지한 높이(아래 끝부터). 없으면 0.</summary>
    internal static double HeightUnder(Visual layer)
    {
        return Under(layer).Select(footer => footer.TranslatePoint(default, layer)).OfType<Point>()
            .Select(corner => layer.Bounds.Height - corner.Y).DefaultIfEmpty().Max();
    }

    /// <summary><paramref name="layer" /> 뒤의 화면에서 Enter 가 누르는 단추.</summary>
    internal static Button? DefaultUnder(Visual layer)
    {
        return Under(layer).OfType<DialogFooter>().Select(footer => footer.Primary).FirstOrDefault(button => button is { IsDefault: true });
    }

    /// <summary>같은 창의 것만 — 시트는 알림을 덮으므로 그 안의 것은 뺀다.</summary>
    private static IEnumerable<Control> Under(Visual layer)
    {
        return Attached.Where(footer => TopLevel.GetTopLevel(footer) == TopLevel.GetTopLevel(layer) && footer.IsEffectivelyVisible && !layer.IsVisualAncestorOf(footer));
    }

    /// <summary>확인 단추의 크기 — 입력 시트와 함께 쓴다. 손가락 화면의 높이(48 이상)는 테마가 정한다.</summary>
    internal static Button Fit(Button button)
    {
        button.MinWidth = 88;
        if (!PlatformInfo.IsTouch) button.MinHeight = 40;
        return button;
    }

    protected override void OnInitialized()
    {
        base.OnInitialized();
        Classes.Add("DialogFooter");
        var desktop = PlatformInfo.IsDesktop;
        Control?[] controls = [Cancel, .. Left, Previous, Primary];
        foreach (var button in controls.OfType<Button>().Where(button => button is not ToggleButton)) Fit(button);

        Primary?.Classes.AddRange(desktop ? ["accent"] : ["accent", "wide"]);
        if (Cancel is not null)
        {
            Cancel.IsVisible = Cancel.IsCancel = desktop;
            if (desktop && Primary is not null) Primary.IsDefault = true; // 휴대폰은 화면이 정한다 — Enter 가 화면 키보드의 [완료]라 적다가 눌린다
        }

        Status?.Bind(IsVisibleProperty, Status.GetObservable(TextBlock.TextProperty, text => !string.IsNullOrEmpty(text)));

        // 놓은 순서 = Tab 순서. 마지막 것이 남은 폭을 쓴다
        var row = new DockPanel { HorizontalSpacing = 8 };
        var beside = desktop && Left.Count == 0 && Previous is null;
        if (desktop)
        {
            if (Previous is not null) Add(Cancel, Dock.Left);
            foreach (var control in Left) Add(control, Dock.Left);
            var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right };
            buttons.Children.AddRange(new[] { Previous ?? Cancel, Primary }.OfType<Button>());
            Add(buttons, Dock.Right);
            if (beside) Add(Status, Dock.Left);
        }
        else
        {
            foreach (var control in controls) Add(control, Dock.Left);
        }

        Control content = beside || Status is null ? row : new StackPanel { Spacing = 8, Children = { Status, row } };
        if (Centered) content[!MaxWidthProperty] = TextScale.Size(FormWidth);
        Child = Centered ? content : new LeftColumn(content, FormWidth);

        void Add(Control? control, Dock dock)
        {
            if (control is null) return;

            DockPanel.SetDock(control, dock);
            row.Children.Add(control);
        }
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        if (Cancel is null) return;

        _top = TopLevel.GetTopLevel(this);
        _top?.AddHandler(KeyDownEvent, OnTopKeyDown);
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        _top?.RemoveHandler(KeyDownEvent, OnTopKeyDown);
        _top = null;
        base.OnDetachedFromVisualTree(e);
    }

    /// <summary>
    ///     Esc 는 [취소]와 달리 실수로 누르기 쉽다 — 고친 것이 있으면 뒤로 가기처럼 묻는다.
    ///     휴대폰은 [취소]를 감췄어도, 이어 둔 키보드의 Esc 로 나간다.
    /// </summary>
    private void OnTopKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape || !IsEffectivelyVisible) return;

        var navigator = Navigator.For(this);
        if (Cancel is { IsCancel: true } && !navigator.IsUnsaved) return; // [취소]가 눌린다

        e.Handled = true;
        _ = navigator.GoBackAsync();
    }
}
