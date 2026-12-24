using Avalonia;
using Avalonia.Controls;
using Avalonia.Platform.Storage;
using ProxmoxClient.UI.Localization;
using ProxmoxClient.UI.Services;

namespace ProxmoxClient.UI.Views.Shared;

/// <summary>글을 사용자가 고른 파일로 저장한다(휴대폰은 시스템 파일 선택기). 저장할 수 없는 기기면 클립보드로.</summary>
internal static class TextFile
{
    /// <param name="name">권하는 파일 이름(확장자 없이) — 파일 이름에 못 쓰는 글자는 바꾼다.</param>
    /// <returns>저장했거나, 저장할 수 없는 기기라 복사했으면 true.</returns>
    public static async Task<bool> SaveAsync(Visual owner, string text, string name, string extension = "txt")
    {
        if (TopLevel.GetTopLevel(owner)?.StorageProvider is not { CanSave: true } provider)
        {
            await ClipboardHelper.SetTextAsync(text);
            return true;
        }

        try
        {
            var file = await provider.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                SuggestedFileName = string.Join('-', name.Split('\\', '/', ':', '*', '?', '"', '<', '>', '|', ' ')) + "." + extension,
                DefaultExtension = extension,
                FileTypeChoices = [extension == "txt" ? FilePickerFileTypes.TextPlain : FilePickerFileTypes.All]
            });
            if (file is null) return false;

            await using (var writer = new StreamWriter(await file.OpenWriteAsync()))
                await writer.WriteAsync(text);
            AppServices.Dialogs.Toast(L.T("Tables_FileSaved"));
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppServices.Dialogs.Toast(L.T("Tables_FileSaveFailed", ex.Message));
            return false;
        }
    }
}
