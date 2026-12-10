using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Platform.Storage;
using HJ212.Application.Ports;

namespace HJ212.Presentation.Avalonia.Services;

/// <summary>
/// 日志导出的系统交互实现：调用原生目录选择对话框与系统剪贴板。
/// </summary>
public sealed class AvaloniaLogExportService : ILogExportService
{
    private static Window? MainWindow =>
        (global::Avalonia.Application.Current?.ApplicationLifetime as IClassicDesktopStyleApplicationLifetime)?.MainWindow;

    public async Task<string?> PickDirectoryAsync(string? initialDirectory = null)
    {
        var owner = MainWindow;
        if (owner is null) return null;

        var options = new FolderPickerOpenOptions
        {
            Title = "选择日志导出目录",
            AllowMultiple = false
        };
        if (!string.IsNullOrWhiteSpace(initialDirectory) && Directory.Exists(initialDirectory))
            options.SuggestedStartLocation =
                await owner.StorageProvider.TryGetFolderFromPathAsync(initialDirectory);

        var folders = await owner.StorageProvider.OpenFolderPickerAsync(options);
        var folder = folders.FirstOrDefault();
        if (folder is null) return null;

        return folder.TryGetLocalPath() ?? (folder.Path.IsFile ? null : folder.Path.LocalPath);
    }

    public async Task CopyToClipboardAsync(string text)
    {
        var clipboard = MainWindow?.Clipboard;
        if (clipboard is null)
            throw new InvalidOperationException("当前平台无法访问系统剪贴板。");

        await clipboard.SetTextAsync(text);
    }
}
