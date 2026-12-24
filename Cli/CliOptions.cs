using System.Globalization;
using System.IO;

namespace WEVG.Cli;

/// <summary>What went wrong, as a process exit code. Scripts rely on these: don't renumber them.</summary>
public enum ExitCode
{
    Ok = 0,
    Failed = 1,
    BadUsage = 2,
    WallpaperEngineMissing = 3,
    WallpaperNotFound = 4,
    WorkshopRefused = 5,
    FfmpegMissing = 6,
    Canceled = 130
}

/// <summary>An error the caller can act on: a message and the exit code that goes with it.</summary>
public sealed class CliException(ExitCode code, string message) : Exception(message)
{
    public ExitCode Code { get; } = code;
}

/// <summary>
/// The command line, parsed and validated. No WPF and no Windows calls in here, so it can be
/// tested anywhere (see tests/).
/// </summary>
public sealed class CliOptions
{
    public static readonly string[] Commands = ["record", "cover", "list", "devices"];

    public string Command { get; private set; } = "";
    public string? Wallpaper { get; private set; }
    public string? Audio { get; private set; }
    public string? Output { get; private set; }
    public int Width { get; private set; } = 1920;
    public int Height { get; private set; } = 1080;
    public int Fps { get; private set; } = 60;
    /// <summary>null = probe the GPU encoders and use the best one that works.</summary>
    public string? Encoder { get; private set; }
    public int Quality { get; private set; } = 16;
    public double From { get; private set; }
    /// <summary>null = to the end of the song.</summary>
    public double? Duration { get; private set; }
    public string? Device { get; private set; }
    public string? Ffmpeg { get; private set; }
    public bool ShowWindow { get; private set; }
    public bool KeepWindow { get; private set; }
    public bool AllowWorkshop { get; private set; }
    public bool Overwrite { get; private set; }
    public bool Json { get; private set; }

    public const string Help = """
        WEVG — records a Wallpaper Engine wallpaper with a song.

        With no arguments, WEVG opens its window. With a command, it works without one:

          WEVG record --wallpaper W --audio SONG --out VIDEO   record the wallpaper while the song plays
          WEVG cover  --wallpaper W --out IMAGE.png            save one frame
          WEVG list                                            installed wallpapers
          WEVG devices                                         playback devices, for --device

        --wallpaper W      a project.json, its folder, or the exact title of an installed wallpaper
        --audio SONG       .wav or .mp3
        --out FILE         .mp4 (AAC 320), .mkv (lossless audio) or, for cover, .png
        --size 1920x1080   also 1080x1920, 1080x1080, 3840x2160...
        --fps 60           from 1 to 240
        --encoder NAME     auto (default), x264, nvenc, qsv or amf
        --quality 16       0 to 51; lower is better
        --from S           start at this second of the song
        --duration S       record this many seconds
        --device NAME      play the song through this device (name or id) while recording
        --ffmpeg PATH      ffmpeg.exe to use; by default, next to WEVG.exe or on PATH
        --show-window      don't hide the recording window: some systems slow hidden windows down
        --keep-window      leave the recording window open when done
        --allow-workshop   accept a wallpaper downloaded from the Workshop: only for private use, or with its author's permission
        --overwrite        replace the output file if it exists
        --json             one JSON object per line, for other programs

        The song really plays, and it takes as long as it lasts: that's what the wallpaper listens to.
        Only one recording at a time. With --json, closing WEVG's input cancels too: keep it open until it's done.
        WEVG is a windowed program, so PowerShell doesn't wait for it on its own:
          Start-Process WEVG.exe -Wait -NoNewWindow -ArgumentList 'list'

        Exit codes: 0 done, 1 recording failed, 2 wrong command line, 3 Wallpaper Engine not found,
        4 wallpaper not found or not recordable, 5 Workshop wallpaper refused, 6 ffmpeg not found, 130 canceled.
        """;

    /// <summary>
    /// True when the arguments ask for the command line and not for the window. Only files or folders is someone
    /// dropping them on WEVG.exe, which has always opened the window.
    /// </summary>
    public static bool IsCli(IReadOnlyList<string> args) =>
        args.Any(a => !Path.Exists(a));

    public static bool WantsHelp(IReadOnlyList<string> args) =>
        args.Any(a => a is "--help" or "-h") || (args.Count > 0 && args[0] is "help" or "-?" or "/?");

    public static CliOptions Parse(IReadOnlyList<string> args)
    {
        if (args.Count == 0 || !Commands.Contains(args[0]))
            throw Bad($"Unknown command: {(args.Count == 0 ? "(none)" : args[0])}. Commands: {string.Join(", ", Commands)}. See WEVG --help");

        var o = new CliOptions { Command = args[0] };
        for (int i = 1; i < args.Count; i++)
        {
            string name = args[i];
            string Value() => ++i < args.Count && !args[i].StartsWith("--", StringComparison.Ordinal)
                ? args[i]
                : throw Bad($"{name} needs a value");

            switch (name)
            {
                case "--wallpaper": o.Wallpaper = Value(); break;
                case "--audio": o.Audio = Value(); break;
                case "--out": o.Output = Value(); break;
                case "--size": (o.Width, o.Height) = ParseSize(Value()); break;
                case "--fps": o.Fps = ParseInt(name, Value(), 1, 240); break;
                case "--encoder": o.Encoder = ParseEncoder(Value()); break;
                case "--quality": o.Quality = ParseInt(name, Value(), 0, 51); break;
                case "--from": o.From = ParseSeconds(name, Value(), allowZero: true); break;
                case "--duration": o.Duration = ParseSeconds(name, Value(), allowZero: false); break;
                case "--device": o.Device = Value(); break;
                case "--ffmpeg": o.Ffmpeg = Value(); break;
                case "--show-window": o.ShowWindow = true; break;
                case "--keep-window": o.KeepWindow = true; break;
                case "--allow-workshop": o.AllowWorkshop = true; break;
                case "--overwrite": o.Overwrite = true; break;
                case "--json": o.Json = true; break;
                default: throw Bad($"Unknown option: {name}. See WEVG --help");
            }
        }

        if (o.Command is "record" or "cover")
        {
            if (string.IsNullOrWhiteSpace(o.Wallpaper)) throw Bad("--wallpaper is required");
            if (string.IsNullOrWhiteSpace(o.Output)) throw Bad("--out is required");
            string ext = Path.GetExtension(o.Output).ToLowerInvariant();
            if (o.Command == "cover" && ext != ".png") throw Bad("For cover, --out is a .png file");
            if (o.Command == "record" && ext is not (".mp4" or ".mkv")) throw Bad("For record, --out is an .mp4 or .mkv file");
        }
        if (o.Command == "record")
        {
            if (string.IsNullOrWhiteSpace(o.Audio)) throw Bad("--audio is required");
            if (Path.GetExtension(o.Audio).ToLowerInvariant() is not (".wav" or ".mp3")) throw Bad("--audio is a .wav or .mp3 file");
        }
        return o;
    }

    /// <summary>
    /// Workshop downloads belong to their authors, so automated recording refuses them unless told otherwise.
    /// Everything Steam downloads for Wallpaper Engine lives under workshop\content\431960.
    /// </summary>
    public static bool IsFromWorkshop(string path)
    {
        var parts = path.Split(new[] { '\\', '/' }, StringSplitOptions.RemoveEmptyEntries);
        for (int i = 0; i + 2 < parts.Length; i++)
            if (parts[i].Equals("workshop", StringComparison.OrdinalIgnoreCase)
                && parts[i + 1].Equals("content", StringComparison.OrdinalIgnoreCase)
                && parts[i + 2] == "431960")
                return true;
        return false;
    }

    /// <summary>How many seconds get recorded, given how long the song is.</summary>
    public double SecondsToRecord(double songSeconds)
    {
        double left = songSeconds - From;
        if (left <= 0)
            throw Bad(FormattableString.Invariant($"--from {From:0.###} is past the end of the song ({songSeconds:0.#} s)"));
        return Duration is double d ? Math.Min(d, left) : left;
    }

    private static (int, int) ParseSize(string text)
    {
        var parts = text.ToLowerInvariant().Split('x');
        if (parts.Length == 2 && int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out int w)
            && int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out int h)
            && w is >= 64 and <= 7680 && h is >= 64 and <= 7680 && w % 2 == 0 && h % 2 == 0)
            return (w, h);
        throw Bad($"--size is WIDTHxHEIGHT, with even numbers from 64 to 7680: 1920x1080, not {text}");
    }

    private static int ParseInt(string name, string text, int min, int max) =>
        int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out int n) && n >= min && n <= max
            ? n
            : throw Bad($"{name} goes from {min} to {max}, not {text}");

    // Always with a point: "1.5" must mean the same on a PC set to Spanish.
    private static double ParseSeconds(string name, string text, bool allowZero) =>
        double.TryParse(text, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out double s)
        && double.IsFinite(s) && (allowZero ? s >= 0 : s > 0)
            ? s
            : throw Bad($"{name} is a number of seconds, like 12.5, not {text}");

    private static string? ParseEncoder(string text) => text.ToLowerInvariant() switch
    {
        "auto" => null,
        "x264" or "nvenc" or "qsv" or "amf" => text.ToLowerInvariant(),
        _ => throw Bad($"--encoder is auto, x264, nvenc, qsv or amf, not {text}")
    };

    private static CliException Bad(string message) => new(ExitCode.BadUsage, message);
}
