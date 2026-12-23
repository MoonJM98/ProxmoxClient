using Avalonia;
using Avalonia.Controls;
using Avalonia.Platform.Storage;
using ProxmoxClient.UI.Localization;
using ProxmoxClient.UI.Services;

namespace ProxmoxClient.UI.Views.Console;

/// <summary>저장할 곳을 묻고 쓴 뒤 결과를 알린다 — 콘솔 화면(그림)·터미널 출력(글).</summary>
internal static class FileSaver
{
    /// <param name="name">파일 이름 앞부분 — 뒤에 날짜·시각이 붙는다.</param>
    public static async Task SaveAsync(Visual owner, string name, FilePickerFileType type, string extension, Action<Stream> write)
    {
        try
        {
            var file = await TopLevel.GetTopLevel(owner)!.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                SuggestedFileName = $"{name}-{DateTime.Now:yyyyMMdd-HHmmss}.{extension}",
                DefaultExtension = extension,
                FileTypeChoices = [type]
            });
            if (file is null) return;

            await using (var stream = await file.OpenWriteAsync()) write(stream);
            AppServices.Dialogs.Toast(L.T("Con_Saved"));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppServices.Dialogs.Toast(L.T("Con_SaveFailed", ex.Message));
        }
    }
}
