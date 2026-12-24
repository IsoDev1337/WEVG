using System.Diagnostics;
using System.IO;
using System.Text.Json;
using WEVG.Native;
using WEVG.WallpaperEngine;

namespace WEVG.Recording;

/// <summary>
/// What a recording changes on the PC, written down BEFORE changing it. A normal end or a cancel puts everything back
/// and deletes the note. If WEVG is killed or the PC loses power, the note stays, and the next start puts it back.
/// </summary>
internal sealed class PutBack
{
    /// <summary>The silent device the recording made the default.</summary>
    public string? RecordingDevice { get; set; }
    /// <summary>The default device of each role before that (Console, Multimedia, Communications).</summary>
    public Dictionary<ERole, string> Devices { get; set; } = new();
    /// <summary>Programs that were pinned to the real device so they kept sounding.</summary>
    public List<string> PinnedApps { get; set; } = new();
    public Dictionary<int, string> Wallpapers { get; set; } = new();

    private static string FilePath => Path.Combine(OnlyOne.Folder, "put-back.json");

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(OnlyOne.Folder);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(this));
        }
        catch { /* the note is a safety net: it must never stop a recording */ }
    }

    public static void Forget()
    {
        try { File.Delete(FilePath); } catch { }
    }

    /// <summary>Puts back what an earlier WEVG couldn't. Call it only while holding <see cref="OnlyOne"/>.</summary>
    public static void FromLastTime()
    {
        PutBack? note;
        try
        {
            if (!File.Exists(FilePath)) return;
            note = JsonSerializer.Deserialize<PutBack>(File.ReadAllText(FilePath));
        }
        catch { note = null; }

        if (note != null)
        {
            // Only if the default is still the one the recording set: if the user has chosen another since, it's theirs.
            if (note.RecordingDevice != null) DefaultAudioDeviceScope.Restore(note.Devices, note.RecordingDevice);
            KeepAppsAudibleScope.Release(note.PinnedApps);
            // The recording window is the sign that Wallpaper Engine is still as the recording left it.
            if (WallpaperEngineLocator.FindInstall() is { } we)
                RecordingSession.CloseLeftoverWindow(we, note.Wallpapers.Select(w => (w.Key, w.Value)).ToList());
        }
        Forget();
    }

    /// <summary>The same, when WEVG starts: nobody should have to record again to get their speakers back.</summary>
    public static void AtStart()
    {
        try
        {
            if (!File.Exists(FilePath)) return;
            using var only = OnlyOne.TryEnter();
            if (only != null) FromLastTime();     // null: the note belongs to a recording that is still going
        }
        catch { /* WEVG has to open anyway */ }
    }

    public static string? NameOf(uint pid)
    {
        try { using var p = Process.GetProcessById((int)pid); return p.ProcessName; }
        catch { return null; }
    }
}
