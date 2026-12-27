using Avalonia;
using Avalonia.Automation.Peers;
using Avalonia.Automation.Provider;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using Avalonia.VisualTree;
using ProxmoxClient.UI.Platform;
using ProxmoxClient.UI.Views.Shared;

namespace ProxmoxClient.UI.Views;

/// <summary>
///     대화상자의 키보드 — 떠 있는 동안 포커스는 맨 위의 것 안에만 있고(Tab 도 그 안에서 돈다) 닫히면 있던 자리로 돌아간다.
///     그래서 뒤 화면(목록·콘솔·터미널)은 키를 받지 않는다. Esc = 취소, Enter = 기본 단추.
/// </summary>
public partial class DialogLayer
{
    /// <summary>덮인 것마다 마지막 포커스 — 위의 것이 닫히면 돌려준다. 뒤 화면의 것은 이 층을 키로 둔다.</summary>
    private readonly Dictionary<object, InputElement> _covered = [];

    /// <summary>지금 포커스를 가진 것(대화상자·시트·진행 표시, 없으면 null).</summary>
    private object? _modal;

    /// <summary>마지막 포커스 — 누른 단추는 작업하는 동안 꺼져서, 대화상자가 뜰 때는 이미 포커스를 잃었을 수 있다.</summary>
    private InputElement? _lastFocused;

    /// <summary>누르고 있는 키 — 창마다 두면, 누른 키가 새 창을 열었을 때 떼는 것을 그 창이 받아 다음에 누른 것을 놓친다.</summary>
    private static Key _pressed;

    private static bool _ignoreHeld;
    private bool _byKeyboard;
    private bool _typing; // 화면 키보드가 떠 있다

    private object? TopModal => (object?)_dialog ?? (object?)_sheet ?? (_busy ? BusyOverlay : null);

    private Button DefaultButton => _dialog!.IsDestructive ? CancelButton : ConfirmButton;

    private bool HasDefault => _modal is not null || DialogFooter.DefaultUnder(this) is not null;

    private InputElement? Focused => _top?.FocusManager?.GetFocusedElement() as InputElement;

    private void WatchKeys(TopLevel top)
    {
        top.AddHandler(KeyDownEvent, OnPreviewKeyDown, RoutingStrategies.Tunnel, true);
        top.AddHandler(KeyUpEvent, OnPreviewKeyUp, RoutingStrategies.Tunnel, true);
        top.AddHandler(KeyDownEvent, OnModalKeyDown);
        top.AddHandler(PointerPressedEvent, OnPreviewPointer, RoutingStrategies.Tunnel, true);
        top.AddHandler(GettingFocusEvent, OnGettingFocus);
        top.AddHandler(GotFocusEvent, OnFocused);
        if (top is not Window window) return;

        window.Activated += OnWindowActivated;
        window.Deactivated += OnWindowDeactivated;
    }

    private void UnwatchKeys(TopLevel top)
    {
        top.RemoveHandler(KeyDownEvent, OnPreviewKeyDown);
        top.RemoveHandler(KeyUpEvent, OnPreviewKeyUp);
        top.RemoveHandler(KeyDownEvent, OnModalKeyDown);
        top.RemoveHandler(PointerPressedEvent, OnPreviewPointer);
        top.RemoveHandler(GettingFocusEvent, OnGettingFocus);
        top.RemoveHandler(GotFocusEvent, OnFocused);
        if (top is not Window window) return;

        window.Activated -= OnWindowActivated;
        window.Deactivated -= OnWindowDeactivated;
    }

    private void OnWindowActivated(object? sender, EventArgs e)
    {
        Layers.Remove(this);
        Layers.Add(this);
        Dispatcher.UIThread.Post(UpdateFocus, DispatcherPriority.Input); // 창이 자기 포커스를 되살린 다음
    }

    /// <summary>떼는 것은 다른 프로그램(파일 고르기 창 등)이 받는다.</summary>
    private static void OnWindowDeactivated(object? sender, EventArgs e)
    {
        _pressed = Key.None;
    }

    /// <summary>키·마우스가 들어왔으면 지금 쓰는 창이다 — Linux 는 창이 포커스를 받아도 Activated 가 오지 않기도 한다.</summary>
    private void OnInput(bool byKeyboard)
    {
        _byKeyboard = byKeyboard;
        if (!IsInUse) OnWindowActivated(null, EventArgs.Empty);
    }

    /// <summary>맨 위에 뜬 것이 바뀌었으면 포커스를 그 안으로 옮기거나, 덮였던 자리로 돌려준다.</summary>
    private void UpdateFocus()
    {
        // 다른 창을 쓰는 중이면 뺏지 않는다 — 이 창으로 돌아올 때 옮긴다
        if (!IsInUse) return;

        var modal = TopModal;
        if (modal == _modal)
        {
            if (modal is not null && LevelOf(Focused) != modal) FocusDefault();
            return;
        }

        if (_lastFocused is not null && LevelOf(_lastFocused) == _modal) _covered[_modal ?? this] = OutOfPopup(_lastFocused);
        _covered.Remove(modal ?? this, out var back);
        _modal = modal;
        _ignoreHeld = true;
        if (modal is null)
        {
            _covered.Clear();
            Announce(null);
            GiveBack(back);
            return;
        }

        UpdateLayout(); // 처음 뜨는 시트는 이때 내용이 만들어진다
        // 낭독기는 포커스를 받은 단추만 읽는다 — 무엇을 묻는지도 읽어 준다
        Announce(_dialog is not null ? $"{_dialog.Title}. {_dialog.Message}"
            : _sheet is not null ? _sheet.GetVisualDescendants().OfType<TextBlock>().FirstOrDefault()?.Text
            : _dialogs.BusyText);
        if (back?.Focus() == true) return;
        // 스스로 포커스를 잡는 시트(2단계 인증 코드 칸)는 그대로 둔다
        if (_dialog is not null || LevelOf(Focused) != modal) FocusDefault();
    }

    private void FocusDefault()
    {
        InputElement target = _dialog is { HasInput: true } ? DialogInput
            : _dialog is not null ? DefaultButton
            : _sheet is not null ? FirstInput() ?? SheetAnchor
            : BusyOverlay;
        // Tab 으로 온 것처럼 — 글자 칸은 모두 고르고, 단추는 테두리를 그려 Enter 가 무엇을 누를지 보인다.
        // 마우스로 연 확인은 강조색이면 충분하다(위험한 작업은 강조색이 아닌 취소가 받으므로 늘 보인다)
        var asTab = target is TextBox || _byKeyboard || (_dialog is { IsDestructive: true } && !PlatformInfo.IsTouch);
        target.Focus(asTab ? NavigationMethod.Tab : NavigationMethod.Unspecified);
    }

    /// <summary>시트의 첫 입력 칸 — 손가락 화면에서는 키보드가 폼을 가리므로 직접 누를 때까지 두지 않는다.</summary>
    private InputElement? FirstInput()
    {
        return PlatformInfo.IsTouch
            ? null
            : _sheet!.GetVisualDescendants().OfType<InputElement>().FirstOrDefault(c =>
                c is TextBox or ComboBox or CheckBox && c.Focusable && c.IsEffectivelyEnabled && c.IsEffectivelyVisible);
    }

    /// <summary>닫은 뒤 원래 자리로 — 작업하는 동안 꺼져 있는 단추면 다시 켜질 때 돌려준다.</summary>
    private void GiveBack(InputElement? target)
    {
        _lastFocused = target;
        if (target is null || target.Focus() || target.IsEffectivelyEnabled) return;

        target.PropertyChanged += OnEnabled;

        void OnEnabled(object? sender, AvaloniaPropertyChangedEventArgs e)
        {
            if (e.Property != IsEffectivelyEnabledProperty) return;

            target.PropertyChanged -= OnEnabled;
            if (_modal is null && Focused is null) target.Focus();
        }
    }

    /// <summary>메뉴 항목은 곧 사라진다 — 그 메뉴를 연 단추로.</summary>
    private static InputElement OutOfPopup(InputElement element)
    {
        var popup = element.GetLogicalAncestors().OfType<Popup>().LastOrDefault();
        return popup?.GetLogicalAncestors().OfType<InputElement>().FirstOrDefault(p => p.Focusable) ?? element;
    }

    /// <summary>이 컨트롤이 어디에 속하나 — 펼친 목록·메뉴도 논리 부모를 따라 찾는다. 뒤 화면이면 null.</summary>
    private object? LevelOf(InputElement? element)
    {
        foreach (var parent in element?.GetSelfAndLogicalAncestors() ?? [])
        {
            if (parent == DialogOverlay) return _dialog;
            if (parent == SheetOverlay) return _sheet;
            if (parent == BusyOverlay) return BusyOverlay;
        }

        return null;
    }

    /// <summary>덮인 화면이 포커스를 가져가려 하면(메뉴가 닫히며 되돌리는 등) 막고, 닫은 뒤 돌려줄 자리로 적어 둔다.</summary>
    private void OnGettingFocus(object? sender, FocusChangingEventArgs e)
    {
        if (_modal is null || e.NewFocusedElement is not InputElement target) return;

        var level = LevelOf(target);
        if (level != _modal && e.TryCancel()) _covered[level ?? this] = target;
    }

    private void OnFocused(object? sender, FocusChangedEventArgs e)
    {
        _lastFocused = e.NewFocusedElement as InputElement;
    }

    private void OnPreviewPointer(object? sender, PointerPressedEventArgs e)
    {
        OnInput(false);
    }

    private void OnPreviewKeyDown(object? sender, KeyEventArgs e)
    {
        OnInput(true);
        if (e.Key != _pressed)
        {
            _pressed = e.Key;
            _ignoreHeld = e.Handled; // 단축키가 이미 쓴 키
        }
        else if (_ignoreHeld ? e.Key is Key.Enter or Key.Escape : e.Key == Key.Enter && HasDefault && e.Source is not TextBox { AcceptsReturn: true })
        {
            // 누르고 있던 키의 반복 — 대화상자를 열거나 목록에서 고른 Enter 가 주 단추까지 누르거나, 닫은 Esc 가 뒤 화면으로 가지 않게
            e.Handled = true;
        }

        // 확인란은 스페이스로 켜고 끄고, 고르는 칸은 스페이스로 편다 — Enter 는 어디서나 확인
        if (e is { Handled: false, Key: Key.Enter, Source: CheckBox or ComboBox { IsDropDownOpen: false } } && PressDefault()) e.Handled = true;
    }

    private void OnPreviewKeyUp(object? sender, KeyEventArgs e)
    {
        if (e.Key != _pressed) return;

        if (_ignoreHeld) e.Handled = true;
        _pressed = Key.None;
        _ignoreHeld = false;
    }

    private void OnModalKeyDown(object? sender, KeyEventArgs e)
    {
        if (_modal is null) return;

        if (e.Key == Key.Escape) GoBack();
        else if (e.Key == Key.Enter && _typing && _modal == _sheet) SheetAnchor.Focus(); // 화면 키보드의 [완료] — 다 적기 전에 보내지 않고 키보드만 내린다
        else if (e.Key == Key.Enter) PressDefault();
        else return;

        e.Handled = true;
    }

    /// <summary>Enter — 대화상자는 확인(위험한 작업은 취소), 시트는 강조 단추, 화면은 확인 줄의 주 단추.</summary>
    /// <returns>누를 단추가 있는가.</returns>
    private bool PressDefault()
    {
        var button = _dialog is not null
            ? DefaultButton
            : _sheet is not null
                ? _sheet.GetVisualDescendants().OfType<Button>().FirstOrDefault(b => b.Classes.Contains("accent") && b.IsEffectivelyVisible)
                : _busy ? null : DialogFooter.DefaultUnder(this);
        if (button is { IsEffectivelyEnabled: true })
            ((IInvokeProvider)ControlAutomationPeer.CreatePeerForElement(button)).Invoke();
        return button is not null;
    }
}
