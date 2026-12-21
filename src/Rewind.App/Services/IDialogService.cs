using Avalonia.Controls;
using Avalonia.Platform.Storage;

namespace Rewind.App.Services;

public interface IDialogService
{
    Task<string?> PickFolderAsync(string title, string? startFolder);

    Task<string?> PickVideoFileAsync(string title, string? startFolder);
}

public sealed class WindowDialogService(Window window) : IDialogService
{
    public async Task<string?> PickFolderAsync(string title, string? startFolder)
    {
        var storage = window.StorageProvider;
        var options = new FolderPickerOpenOptions { Title = title, AllowMultiple = false };
        if (!string.IsNullOrEmpty(startFolder) && Directory.Exists(startFolder))
            options.SuggestedStartLocation = await storage.TryGetFolderFromPathAsync(startFolder);
        var result = await storage.OpenFolderPickerAsync(options);
        return result.Count > 0 ? result[0].TryGetLocalPath() : null;
    }

    public async Task<string?> PickVideoFileAsync(string title, string? startFolder)
    {
        var storage = window.StorageProvider;
        var options = new FilePickerOpenOptions
        {
            Title = title,
            AllowMultiple = false,
            FileTypeFilter =
            [
                new FilePickerFileType("Video") { Patterns = ["*.mkv", "*.mp4", "*.m4v", "*.avi", "*.ts", "*.m2ts", "*.iso"] },
                FilePickerFileTypes.All,
            ],
        };
        if (!string.IsNullOrEmpty(startFolder) && Directory.Exists(startFolder))
            options.SuggestedStartLocation = await storage.TryGetFolderFromPathAsync(startFolder);
        var result = await storage.OpenFilePickerAsync(options);
        return result.Count > 0 ? result[0].TryGetLocalPath() : null;
    }
}
