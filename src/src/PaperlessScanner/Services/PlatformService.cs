using System.Diagnostics;
using Avalonia.Controls;
using Avalonia.Platform.Storage;
using PaperlessScanner.Core.ViewModels;

namespace PaperlessScanner.Services;

// Native file dialogs and shell integration for the view models.
public sealed class PlatformService(Window owner) : IPlatformService
{
    private static readonly FilePickerFileType Documents = new("Documents and images")
    {
        Patterns = ["*.pdf", "*.jpg", "*.jpeg", "*.png", "*.tif", "*.tiff", "*.bmp", "*.webp", "*.gif"],
        MimeTypes = ["application/pdf", "image/*"],
        AppleUniformTypeIdentifiers = ["com.adobe.pdf", "public.image"],
    };

    private static readonly FilePickerFileType Pdf = new("PDF document")
    {
        Patterns = ["*.pdf"],
        MimeTypes = ["application/pdf"],
        AppleUniformTypeIdentifiers = ["com.adobe.pdf"],
    };

    public async Task<string?> PickDocumentAsync()
    {
        var files = await owner.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Choose a document to upload",
            AllowMultiple = false,
            FileTypeFilter = [Documents, FilePickerFileTypes.All],
        });
        return files.Count > 0 ? files[0].TryGetLocalPath() : null;
    }

    public async Task<string?> PickSavePathAsync(string suggestedFileName)
    {
        var file = await owner.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "Save scan as PDF",
            SuggestedFileName = suggestedFileName,
            DefaultExtension = "pdf",
            FileTypeChoices = [Pdf],
            ShowOverwritePrompt = true,
        });
        return file?.TryGetLocalPath();
    }

    public void OpenFolder(string folderPath)
    {
        try
        {
            Directory.CreateDirectory(folderPath);
            Process.Start(new ProcessStartInfo(folderPath) { UseShellExecute = true });
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            // Nothing useful to do if the file manager can't be launched; the path is shown on screen anyway.
        }
    }
}
