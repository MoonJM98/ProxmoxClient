using Avalonia.Controls;
using ProxmoxClient.UI.Services;

namespace ProxmoxClient.UI.Views;

/// <summary>창이 여럿일 때(PC 콘솔 창) 창 쪽에서 쓰는 도우미 — 어느 창에 그릴지는 <see cref="Assign" /> 가 정한다.</summary>
public partial class DialogLayer
{
    static DialogLayer()
    {
        // 다른 창의 대화상자에 먼저 답해야 한다 — 눌러도 아무 일이 없는 것처럼 보이지 않게 그 창을 앞으로
        AppServices.Dialogs.Waiting += () =>
        {
            if (Layers.Find(l => l._dialog is not null || l._sheet is not null)?._top is Window window) BringToFront(window);
        };
    }

    /// <summary>창을 앞으로 가져온다 — 이어서 여는 대화상자도 이 창에 뜬다(활성화 알림은 늦게 온다).</summary>
    public static void BringToFront(Window window)
    {
        if (window.WindowState == WindowState.Minimized) window.WindowState = WindowState.Normal;
        window.Activate();
        Layers.Find(l => l._top == window)?.OnWindowActivated(null, EventArgs.Empty);
    }

    /// <summary>이 창에 대화상자·시트가 떠 있다.</summary>
    public static bool IsOpenIn(Window window)
    {
        return Layers.Exists(l => l._top == window && (l._dialog is not null || l._sheet is not null));
    }
}
