using CommunityToolkit.Mvvm.ComponentModel;

namespace PaperlessScanner.Core.ViewModels;

public enum NoticeKind
{
    Info,
    Success,
    Warning,
    Error,
}

// An inline, dismissible message shown at the top of a page instead of a modal dialog.
public sealed record Notice(NoticeKind Kind, string Title, string? Message = null)
{
    public bool IsInfo => Kind == NoticeKind.Info;
    public bool IsSuccess => Kind == NoticeKind.Success;
    public bool IsWarning => Kind == NoticeKind.Warning;
    public bool IsError => Kind == NoticeKind.Error;
    public bool HasMessage => !string.IsNullOrEmpty(Message);
}

public enum ConnectionState
{
    NotConfigured,
    Checking,
    Connected,
    Failed,
}

public enum TestState
{
    Idle,
    Running,
    Passed,
    Failed,
}

// A labelled choice for combo boxes and option lists.
public sealed record Option<T>(T Value, string Label, string? Description = null)
{
    // Lets list controls show the label without needing a generic-aware data template.
    public override string ToString() => Label;
}

// Things only the UI shell can do, kept behind an interface so view models stay testable.
public interface IPlatformService
{
    Task<string?> PickDocumentAsync();

    Task<string?> PickSavePathAsync(string suggestedFileName);

    void OpenFolder(string folderPath);
}

public sealed partial class PageItem(byte[] image, int number) : ObservableObject
{
    [ObservableProperty]
    private byte[] _image = image;

    [ObservableProperty]
    private int _number = number;
}

public static class FileNames
{
    private static readonly HashSet<char> Invalid =
        [.. Path.GetInvalidFileNameChars(), '<', '>', ':', '"', '/', '\\', '|', '?', '*'];

    // Turns a document title into a file name (without extension) that is valid on Windows and macOS.
    public static string FromTitle(string? title)
    {
        var cleaned = new string((title ?? "").Select(c => Invalid.Contains(c) || char.IsControl(c) ? ' ' : c).ToArray());
        cleaned = string.Join(' ', cleaned.Split(' ', StringSplitOptions.RemoveEmptyEntries)).Trim('.', ' ');
        if (cleaned.Length > 80)
        {
            cleaned = cleaned[..80].TrimEnd('.', ' ');
        }

        return cleaned.Length == 0 ? "scan" : cleaned;
    }
}
