using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using NAudio.CoreAudioApi;
using WEVG.Capture;
using WEVG.Models;
using WEVG.Recording;
using WEVG.WallpaperEngine;

namespace WEVG.Cli;

/// <summary>Runs a command without opening the window: what other programs use to drive WEVG.</summary>
public sealed class CliRunner
{
    private const int AttachParentProcess = -1;

    // Paths and titles with accents stay readable instead of turning into \u00e1.
    private static readonly JsonSerializerOptions JsonOut = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    private readonly object _writing = new();
    private bool _json;
    private int _lastPercent = -1;

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool AttachConsole(int processId);

    [DllImport("kernel32.dll")]
    private static extern IntPtr GetStdHandle(int which);

    /// <summary>
    /// WEVG is a windowed program, so it starts with no console. If the caller redirected the output
    /// (Python, a pipe), that already works; if not, borrow the console it was launched from.
    /// </summary>
    private static void OpenConsole()
    {
        const int stdOutput = -11;
        IntPtr handle = GetStdHandle(stdOutput);
        if (handle == IntPtr.Zero || handle == new IntPtr(-1)) AttachConsole(AttachParentProcess);
        var utf8 = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
        Console.SetOut(new StreamWriter(Console.OpenStandardOutput(), utf8) { AutoFlush = true });
        Console.SetError(new StreamWriter(Console.OpenStandardError(), utf8) { AutoFlush = true });
    }

    public async Task<int> RunAsync(string[] args)
    {
        OpenConsole();
        if (CliOptions.WantsHelp(args)) { Console.WriteLine(CliOptions.Help); return 0; }
        if (args[0] == "--version")
        {
            Console.WriteLine(typeof(CliRunner).Assembly.GetName().Version?.ToString(3));
            return 0;
        }

        _json = args.Contains("--json");
        using var cts = new CancellationTokenSource();
        // Ctrl+C must go through the normal cleanup: it's what gives the user their audio device and wallpaper back.
        ConsoleCancelEventHandler onCancel = (_, e) => { e.Cancel = true; cts.Cancel(); };
        Console.CancelKeyPress += onCancel;
        // A program that can't send Ctrl+C writes "cancel" to our input instead.
        if (_json && Console.IsInputRedirected) ListenForCancel(cts);
        try
        {
            var options = CliOptions.Parse(args);
            await (options.Command switch
            {
                "list" => ListAsync(options),
                "devices" => DevicesAsync(),
                "cover" => CoverAsync(options, cts.Token),
                _ => RecordAsync(options, cts.Token)
            });
            return (int)ExitCode.Ok;
        }
        catch (OperationCanceledException)
        {
            return Fail(ExitCode.Canceled, "Canceled.");
        }
        catch (CliException ex)
        {
            return Fail(ex.Code, ex.Message);
        }
        catch (Exception ex)
        {
            return Fail(ExitCode.Failed, ex.Message);
        }
        finally
        {
            Console.CancelKeyPress -= onCancel;
        }
    }

    private static void ListenForCancel(CancellationTokenSource cts)
    {
        var thread = new Thread(() =>
        {
            try
            {
                while (Console.In.ReadLine() is string line)
                    if (line.Trim() == "cancel") { cts.Cancel(); return; }
            }
            catch { /* already closing */ }
        }) { IsBackground = true };
        thread.Start();
    }

    private async Task RecordAsync(CliOptions o, CancellationToken ct)
    {
        string audio = Path.GetFullPath(o.Audio!);
        if (!File.Exists(audio)) throw new CliException(ExitCode.BadUsage, $"There's no audio file at {audio}");
        string output = PrepareOutput(o);
        string ffmpeg = FindFfmpeg(o);
        var (install, wallpaper) = FindWallpaper(o);

        var settings = new VisualizerSettings
        {
            Width = o.Width,
            Height = o.Height,
            Fps = o.Fps,
            Quality = o.Quality,
            AudioMode = Path.GetExtension(output).Equals(".mkv", StringComparison.OrdinalIgnoreCase) ? AudioMode.Lossless : AudioMode.Aac320,
            StartSeconds = o.From,
            DurationSeconds = o.Duration,
            PlaybackDeviceId = o.Device == null ? null : FindDevice(o.Device),
            HideCaptureWindow = !o.ShowWindow,
            CloseWindowWhenDone = !o.KeepWindow
        };
        using (var reader = new NAudio.Wave.AudioFileReader(audio))
            o.SecondsToRecord(reader.TotalTime.TotalSeconds);     // complains now, not with the wallpaper already open

        settings.Encoder = o.Encoder switch
        {
            null => await FfmpegRecorder.DetectBestEncoderAsync(ffmpeg),
            "nvenc" => VideoEncoder.Nvenc,
            "qsv" => VideoEncoder.Qsv,
            "amf" => VideoEncoder.Amf,
            _ => VideoEncoder.X264
        };
        if (!await FfmpegRecorder.CanEncodeAsync(ffmpeg, settings.Encoder, o.Width, o.Height))
        {
            Warn($"The {settings.Encoder} encoder doesn't work at {o.Width}x{o.Height}: using x264.");
            settings.Encoder = VideoEncoder.X264;
        }

        // Recorded under another name: a canceled or failed run never leaves a half video where a good one is expected.
        string partial = Path.Combine(Path.GetDirectoryName(output)!, $"{Path.GetFileNameWithoutExtension(output)}.partial{Path.GetExtension(output)}");
        var session = new RecordingSession();
        try
        {
            await session.RunAsync(install, wallpaper.ProjectJsonPath, audio, settings, ffmpeg, partial,
                new Reporter<(double Fraction, string Status)>(p => Progress(p.Fraction, p.Status)), null, ct);
            File.Move(partial, output, overwrite: true);
        }
        finally
        {
            try { File.Delete(partial); } catch { /* still in use: it stays, with its .partial name */ }
        }

        if (session.Warning != null) Warn(session.Warning);
        Done(new
        {
            @event = "done",
            output,
            wallpaper = wallpaper.Title,
            encoder = settings.Encoder.ToString().ToLowerInvariant(),
            seconds = Math.Round(session.RecordedSeconds, 3),
            frames = session.RecordedFrames,
            // The share of frames the wallpaper really drew. A low number is a video that stutters.
            fresh = Math.Round(session.FreshFrames, 3),
            keptUp = session.KeptUp
        }, $"Done: {output}");
    }

    private async Task CoverAsync(CliOptions o, CancellationToken ct)
    {
        string output = PrepareOutput(o);
        var (install, wallpaper) = FindWallpaper(o);
        await new RecordingSession().CaptureScreenshotAsync(install, wallpaper.ProjectJsonPath,
            new ScreenshotSettings
            {
                Width = o.Width,
                Height = o.Height,
                HideCaptureWindow = !o.ShowWindow,
                CloseWindowWhenDone = !o.KeepWindow
            },
            output, new Reporter<string>(s => Progress(0, s)), ct);
        Done(new { @event = "done", output, wallpaper = wallpaper.Title }, $"Done: {output}");
    }

    private Task ListAsync(CliOptions o)
    {
        foreach (var w in WallpaperEngineLocator.EnumerateInstalledWallpapers(FindInstall()))
        {
            bool workshop = CliOptions.IsFromWorkshop(w.ProjectJsonPath);
            Write(_json ? JsonSerializer.Serialize(new { @event = "wallpaper", title = w.Title, type = w.Type, project = w.ProjectJsonPath, workshop }, JsonOut)
                        : $"{w.Title}{(workshop ? "  [Workshop]" : "")}\n    {w.ProjectJsonPath}");
        }
        return Task.CompletedTask;
    }

    private Task DevicesAsync()
    {
        using var devices = new MMDeviceEnumerator();
        foreach (var d in devices.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active))
            Write(_json ? JsonSerializer.Serialize(new { @event = "device", name = d.FriendlyName, id = d.ID }, JsonOut)
                        : d.FriendlyName);
        return Task.CompletedTask;
    }

    private static WallpaperEngineInstall FindInstall() =>
        WallpaperEngineLocator.FindInstall()
        ?? throw new CliException(ExitCode.WallpaperEngineMissing, "Wallpaper Engine isn't in any Steam library on this PC.");

    private static (WallpaperEngineInstall, WallpaperInfo) FindWallpaper(CliOptions o)
    {
        if (!WindowCapture.IsSupported())
            throw new CliException(ExitCode.Failed, "This Windows can't capture windows: it takes Windows 10 1903 or later.");
        var install = FindInstall();
        string asked = o.Wallpaper!;
        string? project = null;
        if (File.Exists(asked) && Path.GetFileName(asked).Equals("project.json", StringComparison.OrdinalIgnoreCase)) project = Path.GetFullPath(asked);
        else if (Directory.Exists(asked) && File.Exists(Path.Combine(asked, "project.json"))) project = Path.GetFullPath(Path.Combine(asked, "project.json"));

        WallpaperInfo info;
        if (project != null) info = WallpaperEngineLocator.ReadProjectInfo(project);
        else
        {
            var same = WallpaperEngineLocator.EnumerateInstalledWallpapers(install)
                .Where(w => w.Title.Equals(asked, StringComparison.OrdinalIgnoreCase)).ToList();
            if (same.Count == 0)
                throw new CliException(ExitCode.WallpaperNotFound, $"No project.json at \"{asked}\", and no installed wallpaper has that title.");
            if (same.Count > 1)
                throw new CliException(ExitCode.WallpaperNotFound, $"{same.Count} wallpapers are called \"{asked}\". Use the path of one: {string.Join(" | ", same.Select(w => w.ProjectJsonPath))}");
            info = same[0];
        }

        if (!o.AllowWorkshop && CliOptions.IsFromWorkshop(RealPath(info.ProjectJsonPath)))
            throw new CliException(ExitCode.WorkshopRefused,
                $"\"{info.Title}\" was downloaded from the Workshop and belongs to its author. For private use, or with their permission, add --allow-workshop.");
        if (string.Equals(info.Type, "application", StringComparison.OrdinalIgnoreCase))
            throw new CliException(ExitCode.WallpaperNotFound, $"\"{info.Title}\" is an application wallpaper, and those can't be opened in a window.");
        return (install, info);
    }

    /// <summary>The folder may be a link to one in the Workshop: what counts is where it really is.</summary>
    private static string RealPath(string path)
    {
        for (var dir = new DirectoryInfo(Path.GetDirectoryName(path)!); dir != null; dir = dir.Parent)
        {
            try
            {
                if (dir.ResolveLinkTarget(returnFinalTarget: true) is { } target)
                    return Path.Combine(target.FullName, Path.GetRelativePath(dir.FullName, path));
            }
            catch (IOException) { /* not a link we can read */ }
        }
        return path;
    }

    private static string FindFfmpeg(CliOptions o)
    {
        if (o.Ffmpeg == null)
            return FfmpegRecorder.FindFfmpeg()
                   ?? throw new CliException(ExitCode.FfmpegMissing, "ffmpeg.exe isn't next to WEVG.exe or on PATH. Say where it is with --ffmpeg.");
        string path = Path.GetFullPath(o.Ffmpeg);
        return File.Exists(path) ? path : throw new CliException(ExitCode.FfmpegMissing, $"There's no ffmpeg at {path}");
    }

    private static string FindDevice(string asked)
    {
        using var devices = new MMDeviceEnumerator();
        var all = devices.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active).ToList();
        var found = all.FirstOrDefault(d => d.ID == asked)
                    ?? all.FirstOrDefault(d => d.FriendlyName.Equals(asked, StringComparison.OrdinalIgnoreCase));
        return found?.ID ?? throw new CliException(ExitCode.BadUsage,
            $"No playback device is called \"{asked}\". There are: {string.Join(", ", all.Select(d => d.FriendlyName))}");
    }

    private static string PrepareOutput(CliOptions o)
    {
        string output = Path.GetFullPath(o.Output!);
        if (File.Exists(output) && !o.Overwrite)
            throw new CliException(ExitCode.BadUsage, $"{output} already exists. To replace it, add --overwrite.");
        Directory.CreateDirectory(Path.GetDirectoryName(output)!);
        return output;
    }

    private void Progress(double fraction, string status)
    {
        int percent = (int)(100 * fraction);
        lock (_writing)
        {
            // Once per percent is plenty to follow it, and keeps a four-minute song from printing 240 lines.
            if (percent == _lastPercent && percent > 0) return;
            _lastPercent = percent;
        }
        Write(_json ? JsonSerializer.Serialize(new { @event = "progress", fraction = Math.Round(fraction, 4), status }, JsonOut) : $"{percent,3}%  {status}");
    }

    private void Warn(string message) =>
        Write(_json ? JsonSerializer.Serialize(new { @event = "warning", message }, JsonOut) : $"Warning: {message}");

    private void Done(object result, string text) => Write(_json ? JsonSerializer.Serialize(result, JsonOut) : text);

    private int Fail(ExitCode code, string message)
    {
        if (_json) Write(JsonSerializer.Serialize(new { @event = "error", code = (int)code, message }, JsonOut));
        else lock (_writing) Console.Error.WriteLine(message);
        return (int)code;
    }

    private void Write(string line)
    {
        lock (_writing) Console.Out.WriteLine(line);
    }

    /// <summary>Unlike Progress&lt;T&gt;, reports right away and in order, with no message loop in between.</summary>
    private sealed class Reporter<T>(Action<T> action) : IProgress<T>
    {
        public void Report(T value) => action(value);
    }
}
