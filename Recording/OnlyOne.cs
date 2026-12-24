using System.IO;

namespace WEVG.Recording;

/// <summary>
/// One recording at a time per user, whether it comes from the window or from the command line: two of them would
/// share the same recording window and would each "restore" the audio device the other one had set.
/// It's a file kept open, so Windows releases it by itself if WEVG is killed.
/// </summary>
public sealed class OnlyOne : IDisposable
{
    public static string Folder => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "WEVG");

    private readonly FileStream _lock;

    private OnlyOne(FileStream held) => _lock = held;

    /// <summary>Null if another WEVG is recording right now.</summary>
    public static OnlyOne? TryEnter(string? folder = null)
    {
        folder ??= Folder;
        Directory.CreateDirectory(folder);
        try { return new OnlyOne(new FileStream(Path.Combine(folder, "recording.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None)); }
        catch (IOException) { return null; }
    }

    public static OnlyOne Enter() => TryEnter()
        ?? throw new InvalidOperationException("Another WEVG is recording on this PC. Wait for it to finish, or cancel it.");

    public void Dispose() => _lock.Dispose();
}
