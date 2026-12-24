using CommunityToolkit.Mvvm.ComponentModel;
using ProxmoxClient.Presentation.Shared;
using ProxmoxClient.UI.Localization;
using ProxmoxClient.UI.Services;

namespace ProxmoxClient.UI.ViewModels;

/// <summary>결과를 알리는 상태 줄이 있는 화면 — 글과 그 뜻(색)을 함께 바꾼다.</summary>
public abstract partial class StatusViewModelBase : ViewModelBase
{
    [ObservableProperty] public partial string Status { get; private set; } = string.Empty;

    [ObservableProperty] public partial StatusLevel StatusLevel { get; private set; }

    protected void ShowStatus(string text, StatusLevel level = StatusLevel.Neutral)
    {
        StatusLevel = level;
        Status = text;
    }
}

/// <summary>페이지 뷰모델 공통 — 화면 진입·이탈 알림과 오류를 대화상자로 보여 주는 실행 도우미.</summary>
public abstract partial class ViewModelBase : ObservableObject
{
    [ObservableProperty] public partial bool IsBusy { get; protected set; }

    /// <summary>화면 제목(모바일 상단 막대·데스크톱 상세 창 머리글).</summary>
    public virtual string Title => string.Empty;

    /// <summary>페이지가 스택에서 빠졌다 — 이후 알림은 무시한다.</summary>
    public bool IsRemoved { get; private set; }

    internal void NotifyAppearing()
    {
        if (!IsRemoved) OnAppearing();
    }

    internal void NotifyDisappearing(bool removed)
    {
        if (IsRemoved) return;

        IsRemoved = removed;
        OnDisappearing(removed);
    }

    /// <summary>페이지가 화면에 나타났다(처음 쌓일 때와 위 페이지가 닫혀 다시 보일 때 모두).</summary>
    public virtual void OnAppearing()
    {
    }

    /// <summary>페이지가 가려지거나 닫혔다. <paramref name="removed" /> 면 스택에서 빠져 다시 쓰지 않는다.</summary>
    public virtual void OnDisappearing(bool removed)
    {
    }

    /// <summary>창으로 알리지 않는 실패 — 작업의 실패는 작업 추적이 이미 알렸고, 화면을 떠나면 기다리던 것이 끊긴다.</summary>
    protected bool IsReported(Exception ex)
    {
        return ex is TaskFailedException || (IsRemoved && ex is OperationCanceledException);
    }

    /// <summary>
    ///     작업을 실행하고 실패하면 오류 대화상자를 띄운다. 성공하면 true.
    ///     <paramref name="cancel" /> 을 주면 진행 표시에 취소 단추가 생기고, 취소하면 조용히 false.
    /// </summary>
    protected async Task<bool> TryAsync(Func<Task> action, string? busyText = null,
        CancellationTokenSource? cancel = null)
    {
        using var busy = busyText is null ? null : AppServices.Dialogs.ShowBusy(busyText, cancel is null ? null : cancel.Cancel);
        IsBusy = true;
        try
        {
            await action();
            return true;
        }
        catch (Exception) when (cancel?.IsCancellationRequested == true)
        {
            return false; // 사용자가 진행 표시에서 취소함
        }
        catch (Core.Api.WriteCancelledException)
        {
            return false; // 사용자가 변경 확인을 거절함
        }
        catch (Exception ex) when (IsReported(ex))
        {
            return false;
        }
        catch (Exception ex)
        {
            busy?.Dispose();
            await AppServices.Dialogs.AlertAsync(L.T("Error_Title"), ErrorText.Describe(ex));
            return false;
        }
        finally
        {
            IsBusy = false;
        }
    }
}
