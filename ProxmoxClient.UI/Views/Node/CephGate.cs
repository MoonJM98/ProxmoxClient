using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using ProxmoxClient.Core.Api;
using ProxmoxClient.Core.Models;
using ProxmoxClient.UI.Localization;
using ProxmoxClient.UI.Services;
using ProxmoxClient.UI.Views.Controls;
using ProxmoxClient.UI.Views.Shared;

namespace ProxmoxClient.UI.Views.Node;

/// <summary>
///     Ceph 화면 앞의 확인 — Ceph 가 설치되지 않았거나(서버가 "binary not installed" HTTP 500) 아직 설정하지 않았으면 원문 오류
///     대신 웹 UI 처럼 가운데에 할 일 하나를 띄운다. 설치는 root@pam 만 할 수 있으므로 root 에게만 설치 버튼을, 다른 사용자에게는
///     root 로 로그인하라고 알린다. 다 돼 있으면 원래 화면을 그대로 만든다.
/// </summary>
internal static class CephGate
{
    /// <param name="canEdit">첫 설정을 할 수 있는가.</param>
    /// <param name="probe">설치 여부를 확인할 가벼운 조회(설치 안 됐으면 500 "not installed").</param>
    public static Control Wrap(ProxmoxApiClient api, string node, bool canEdit, Func<Task> probe, Func<Control> content)
    {
        // 확인하는 동안 빈 화면으로 두지 않는다 — 결과가 오면 Show 가 갈아 끼운다
        var host = new Grid { Children = { new ProgressBar { IsIndeterminate = true, VerticalAlignment = VerticalAlignment.Top } } };
        Control? built = null;
        var probing = false;
        host.Loaded += async (_, _) => await CheckAsync();
        return host;

        // 안내가 떠 있으면 이 화면을 다시 열거나 단추의 일을 마칠 때 다시 확인한다
        async Task CheckAsync()
        {
            // 확인 중에 탭을 오가면 Loaded 가 다시 온다 — 화면을 두 번 만들지 않게 한 번만 확인한다
            if (built is not null || probing) return;
            probing = true;
            try
            {
                await probe();
            }
            catch (ProxmoxApiException ex) when (CephTabs.IsNotInstalled(ex))
            {
                // 설치 마법사는 노드 셸(터미널)에서 돈다 — 확인을 받고 연다
                Show(api.IsRoot
                    ? Notice("CephGate_NotInstalledRoot", "CephTab_Install", "IconTerminal",
                        () => AvaloniaAppParts.OpenCephInstallerAsync(api, node), CheckAsync)
                    : Notice("CephGate_NotInstalledUser"));
                return;
            }
            catch (ProxmoxApiException ex) when (CephTabs.IsNotSetUp(ex))
            {
                Show(canEdit
                    ? Notice("St_CephSetupOffer", "CephInit_Action", "IconSettings",
                        () => ActionRunner.RunAsync(CephSetup.Action(api, node), null, host), CheckAsync)
                    : Notice("St_CephSetupDenied"));
                return;
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                // 다른 오류(연결 끊김 등)는 원래 화면이 자기 상태 줄에 알린다
                Debug.WriteLine($"[Ceph] 설치 확인 실패: {ex.Message}");
            }
            finally
            {
                probing = false;
            }

            Show(built = content());
        }

        void Show(Control control)
        {
            host.Children.Clear();
            host.Children.Add(control);
        }
    }

    private static Border Notice(string textKey)
    {
        return new Border
        {
            Child = new StackPanel
            {
                HorizontalAlignment = HorizontalAlignment.Center, Spacing = 12,
                Children =
                {
                    new TextBlock
                    {
                        Text = Loc.T(textKey), TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center, MaxWidth = 380
                    }
                }
            },
            Margin = new Thickness(16), Padding = new Thickness(22, 16), CornerRadius = new CornerRadius(4),
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
            Classes = { "FormPanel" }
        };
    }

    /// <param name="done">단추의 일이 끝난 뒤(취소·실패 포함).</param>
    private static Border Notice(string textKey, string buttonKey, string icon, Func<Task> run, Func<Task> done)
    {
        var button = new Button { Content = Loc.T(buttonKey), HorizontalAlignment = HorizontalAlignment.Center, Classes = { "AccentButton" } };
        IconAssist.SetIcon(button, RowDetailSheet.Icon(icon));
        button.Click += async (_, _) =>
        {
            button.IsEnabled = false; // 첫 모니터를 만드는 동안 다시 누르지 않게
            var tracker = TaskTracker.Current;
            if (tracker is not null) tracker.Changed += ShowTask;
            try
            {
                await run();
            }
            catch (Exception ex)
            {
                await Ask.ErrorAsync(ErrorText.Describe(ex));
            }

            if (tracker is not null) tracker.Changed -= ShowTask;
            button.Content = Loc.T(buttonKey);
            button.IsEnabled = true;
            await done();
        };
        var notice = Notice(textKey);
        ((StackPanel)notice.Child!).Children.Add(button);
        return notice;

        void ShowTask(PveTask task)
        {
            if (task is { IsRunning: true, Type: "cephcreatemon" }) button.Content = Loc.T("St_CephSetupRunning");
        }
    }
}
