using Avalonia.Controls;
using Avalonia.Controls.Platform;
using Avalonia.Input;
using Avalonia.Input.TextInput;
using Avalonia.Threading;
using ProxmoxClient.UI.Platform;

namespace ProxmoxClient.UI.Views.Controls;

/// <summary>
///     터미널·콘솔이 쓰는 보이지 않는 입력 칸과 화면 키보드(Android). 실기기에서 확인한 두 문제를 막는다:
///     <list type="bullet">
///         <item>한 줄 칸이면 키보드의 Enter 가 '완료'가 되어 키보드가 닫힌다 → 여러 줄 칸 + Return 키로.</item>
///         <item>키보드가 닫힌 뒤 칸에 이미 포커스가 있으면 다시 눌러도 열리지 않는다 → 포커스를 잠깐 옮겼다 돌려준다
///             (처음 키보드가 열린 것과 같은 포커스 전환).</item>
///     </list>
/// </summary>
public static class SoftKeyboard
{
    public static void Configure(TextBox input)
    {
        input.AcceptsReturn = true; // Enter 는 KeyDown 에서 가로채 보낸다 — 칸에는 줄바꿈이 남지 않는다
        TextInputOptions.SetMultiline(input, true);
        TextInputOptions.SetReturnKeyType(input, TextInputReturnKeyType.Return);
        TextInputOptions.SetAutoCapitalization(input, false);
        // Android 에서 추천을 끄면 비밀번호 칸으로 알고 한글 자판을 내놓지 않는다 — 남기지 않는 글이라고만 알려도 추천은 꺼진다
        if (PlatformInfo.NoSuggestionsMeansPassword) TextInputOptions.SetIsSensitive(input, true);
        else TextInputOptions.SetShowSuggestions(input, false);
        input.CaretBlinkInterval = TimeSpan.Zero; // 보이지 않는 칸 — 깜박이느라 화면을 자꾸 다시 그리지 않게
    }

    /// <summary>키보드 앱을 바꾼 뒤에는 '열림'이면서 높이가 0 인 때가 있다 — 자리를 차지할 때만 떠 있다고 본다.</summary>
    private static bool IsOpen(TextBox input)
    {
        return input.IsFocused &&
               TopLevel.GetTopLevel(input)?.InputPane is { State: InputPaneState.Open, OccludedRect.Height: > 0 };
    }

    /// <summary>키보드 단추 — 떠 있으면 닫는다(iPhone 의 키보드에는 닫는 키가 없다).</summary>
    public static void Toggle(TextBox input, InputElement parking)
    {
        if (IsOpen(input)) Park(parking);
        else Show(input, parking);
    }

    /// <summary>
    ///     키보드를 연다 — 이미 포커스가 있으면(키보드만 닫힌 상태) 포커스를 옮겼다가 돌려 다시 연다. 떠 있으면 그대로 둔다
    ///     (닫았다 열면 치던 글자가 끊긴다).
    /// </summary>
    public static void Show(TextBox input, InputElement parking)
    {
        if (IsOpen(input)) return;
        if (input.IsFocused)
        {
            Park(parking);
            Dispatcher.UIThread.Post(() => input.Focus(), DispatcherPriority.Input);
        }
        else
        {
            input.Focus();
        }
    }

    /// <summary>포커스를 맡겨 둔다 — 입력 칸이 되찾으면 화면이 Focusable 을 되돌린다(그대로 두면 누를 때마다 키보드가 닫힌다).</summary>
    private static void Park(InputElement parking)
    {
        parking.Focusable = true;
        parking.Focus();
    }
}
