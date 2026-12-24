using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using WEVG.Capture;
using WEVG.Models;
using WEVG.Native;
using WEVG.WallpaperEngine;

namespace WEVG.Recording;

/// <summary>
/// Orchestrates a full recording: opens the wallpaper in a window (optionally hidden
/// off-screen), captures it, plays the song and feeds frames to FFmpeg at a fixed cadence.
/// </summary>
public sealed class RecordingSession
{
    private const string CaptureWindowTitle = "WEVGCapture";

    private WallpaperEngineInstall? _we;
    private IntPtr _hwnd;
    private List<(int MonitorIndex, string ProjectJsonPath)> _desktopWallpapers = new();

    /// <summary>Non-null after a run if something noteworthy happened (e.g. audio fallback).</summary>
    public string? Warning { get; private set; }

    /// <summary>What the last run recorded: seconds, frames, the share of frames that were new
    /// (not a repeat of the one before) and whether the encoder kept up.</summary>
    public double RecordedSeconds { get; private set; }
    public long RecordedFrames { get; private set; }
    public double FreshFrames { get; private set; }
    public bool KeptUp { get; private set; } = true;

    public async Task RunAsync(
        WallpaperEngineInstall we,
        string projectJsonPath,
        string audioPath,
        VisualizerSettings settings,
        string ffmpegPath,
        string outputPath,
        IProgress<(double Fraction, string Status)> progress,
        IProgress<ImageSource>? preview,
        CancellationToken ct)
    {
        _we = we;
        // Snapshot what's on each monitor BEFORE touching anything, to restore it later.
        _desktopWallpapers = WallpaperEngineLocator.GetCurrentWallpapers(we);

        using var ffmpeg = new FfmpegRecorder();
        WindowCapture? capture = null;
        AudioPlayer? audio = null;
        DefaultAudioDeviceScope? audioRoute = null;
        KeepAppsAudibleScope? keepApps = null;
        bool succeeded = false;

        try
        {
            // 0. Route audio FIRST: Wallpaper Engine hooks its audio capture to the
            //    default device at the moment the wallpaper window is created, so the
            //    switch must already be in effect when the window opens — switching
            //    afterwards leaves the wallpaper listening to the old device (no reaction).
            string? playDeviceId = settings.PlaybackDeviceId;
            if (playDeviceId != null)
            {
                // Pin the apps currently playing to the user's REAL device first, so
                // they keep sounding there when the default flips to the silent one.
                keepApps = new KeepAppsAudibleScope();
                audioRoute = new DefaultAudioDeviceScope(playDeviceId);

                if (audioRoute.Switched)
                {
                    await Task.Delay(300, ct); // let Windows propagate the device change
                }
                else
                {
                    // The system refused the default-device switch, so Wallpaper Engine
                    // would keep listening to the old device and the song there would be
                    // inaudible to it. Fall back to the REAL default: the wallpaper reacts
                    // (audible), which beats a silent, motionless video.
                    audioRoute.Dispose(); audioRoute = null;
                    keepApps.Dispose(); keepApps = null;
                    playDeviceId = null;
                    Warning = "Couldn't switch to the chosen audio output, so the song played on your " +
                              "default device (you heard it). Tip: set Wallpaper Engine's audio device " +
                              "to \"Default\" in its settings for silent recording to work.";
                }
            }

            // 1-2. Open the wallpaper in its own borderless window (hidden off-screen).
            progress.Report((0, "Setting up the wallpaper..."));
            await OpenAndPositionWindowAsync(projectJsonPath, settings.Width, settings.Height,
                settings.HideCaptureWindow, ct);

            // 3. Start capturing (at the window's REAL size) and wait for the first frame.
            progress.Report((0, "Starting capture..."));
            capture = new WindowCapture(_hwnd);
            var warmup = Stopwatch.StartNew();
            while (!capture.HasFrame)
            {
                if (warmup.Elapsed > TimeSpan.FromSeconds(10))
                    throw new InvalidOperationException("Capture produced no frames (window minimized?).");
                await Task.Delay(30, ct);
            }

            // 4. The song's duration fixes the video's total frame count, so audio and
            //    video always end up exactly the same length.
            audio = new AudioPlayer(audioPath, playDeviceId);
            double seconds = Math.Max(0, audio.Duration.TotalSeconds - settings.StartSeconds);
            if (settings.DurationSeconds is double wanted) seconds = Math.Min(seconds, wanted);
            if (seconds <= 0) throw new InvalidOperationException("The recording would start after the end of the song.");
            if (settings.StartSeconds > 0) audio.SeekTo(TimeSpan.FromSeconds(settings.StartSeconds));
            var length = TimeSpan.FromSeconds(seconds);
            long totalFrames = (long)Math.Ceiling(seconds * settings.Fps);
            ffmpeg.Start(ffmpegPath, settings, audioPath, outputPath, capture.Width, capture.Height);

            // Bounded frame queue between the sampler (fixed cadence) and the writer
            // (FFmpeg's stdin): brief encoder hiccups no longer disturb frame timing.
            // Capacity is capped at ~64 MB so 4K doesn't eat RAM.
            int frameBytes = capture.Stride * capture.Height;
            int queueCapacity = Math.Clamp((int)(64L * 1024 * 1024 / frameBytes), 2, 8);
            using var queue = new BlockingCollection<byte[]>(queueCapacity);
            var spare = new ConcurrentBag<byte[]>(); // recycled buffers

            // 5. Audio and the video clock start at the same instant. Playback exists
            //    only so audio-reactive wallpapers can "hear" the music: the video gets
            //    the original file muxed in, never what comes out of the speakers.
            audio.Play();
            var clock = Stopwatch.StartNew();

            NativeMethods.TimeBeginPeriod(1); // 1 ms clock: no cadence micro-stutter
            long lastFrame = capture.FramesArrived, fresh = 0;
            using var pump = CancellationTokenSource.CreateLinkedTokenSource(ct);
            Exception? writerError = null;

            var writer = Task.Run(() =>
            {
                Thread.CurrentThread.Priority = ThreadPriority.AboveNormal;
                try
                {
                    foreach (var buf in queue.GetConsumingEnumerable())
                    {
                        ffmpeg.WriteFrame(buf);
                        spare.Add(buf);
                    }
                }
                catch (Exception ex)
                {
                    writerError = ex;
                    pump.Cancel(); // unblock the sampler right away
                }
            });

            try
            {
                await Task.Run(() =>
                {
                    try
                    {
                        Thread.CurrentThread.Priority = ThreadPriority.Highest;
                        var token = pump.Token;
                        double frameMs = 1000.0 / settings.Fps;
                        bool behindWarned = false;
                        double lastPreviewMs = -1000;

                        for (long i = 0; i < totalFrames; i++)
                        {
                            token.ThrowIfCancellationRequested();

                            if (!spare.TryTake(out var buf)) buf = new byte[frameBytes];
                            capture.TryCopyLatest(buf); // no new frame -> repeat the last one
                            long arrived = capture.FramesArrived;
                            if (arrived != lastFrame) { fresh++; lastFrame = arrived; }

                            // Live preview: downscaled snapshot ~5×/s so the user can SEE
                            // what's being recorded and cancel early if it's not reacting.
                            if (preview != null && clock.Elapsed.TotalMilliseconds - lastPreviewMs >= 200)
                            {
                                lastPreviewMs = clock.Elapsed.TotalMilliseconds;
                                preview.Report(BuildPreview(buf, capture.Width, capture.Height, capture.Stride));
                            }

                            queue.Add(buf, token);      // blocks only if the encoder is truly saturated

                            double aheadMs = (i + 1) * frameMs - clock.Elapsed.TotalMilliseconds;

                            if (i % settings.Fps == 0)
                            {
                                var done = TimeSpan.FromSeconds(i / (double)settings.Fps);
                                // If the encoder can't keep up the video will judder — warn.
                                if (aheadMs < -1000) { behindWarned = true; KeptUp = false; }
                                string warn = behindWarned
                                    ? "  ⚠ your PC can't keep up — try a GPU encoder or lower resolution/FPS"
                                    : "";
                                progress.Report(((double)i / totalFrames,
                                    $"Recording... {done:mm\\:ss} / {length:mm\\:ss}{warn}"));
                            }

                            // Fixed cadence: sleep until the next frame's theoretical instant.
                            if (aheadMs > 1) Thread.Sleep((int)aheadMs);
                        }
                    }
                    finally
                    {
                        queue.CompleteAdding(); // always lets the writer drain and finish
                    }
                }, CancellationToken.None);
            }
            catch (OperationCanceledException)
            {
                // Either the user canceled or the writer faulted — resolved below.
            }
            finally
            {
                NativeMethods.TimeEndPeriod(1);
            }

            await writer;
            if (writerError != null)
                throw writerError as IOException != null
                    ? new InvalidOperationException("FFmpeg closed the pipe:\n" + ffmpeg.TailLog(15))
                    : writerError;

            // 6. Closing stdin makes FFmpeg finalize the container; -shortest trims to the
            //    captured length. We do this even on cancel, so a kept partial file is a
            //    real, playable video (not a truncated mp4 with no moov atom).
            bool canceled = ct.IsCancellationRequested;
            progress.Report((1, canceled ? "Finishing the partial file..." : "Finalizing file..."));
            audio.Stop();
            int exitCode = ffmpeg.Finish(TimeSpan.FromMinutes(2));

            if (canceled)
                throw new OperationCanceledException(ct); // file is finalized; caller decides keep/delete
            if (exitCode != 0)
                throw new InvalidOperationException("FFmpeg exited with an error:\n" + ffmpeg.TailLog(15));

            RecordedSeconds = seconds;
            RecordedFrames = totalFrames;
            FreshFrames = totalFrames > 0 ? (double)fresh / totalFrames : 0;
            progress.Report((1, "Done!"));
            succeeded = true;
        }
        finally
        {
            try { audio?.Stop(); } catch { }
            audio?.Dispose();
            audioRoute?.Dispose(); // restore the user's default audio device...
            keepApps?.Dispose();   // ...then release the pins (apps follow it again)
            capture?.Dispose();
            // Clean up the window on failure/cancel; on success, honor the user's choice.
            // Runs off the UI thread because it waits for WE to process the command.
            if (!succeeded || settings.CloseWindowWhenDone)
                await Task.Run(CloseWindowAndRestoreDesktop);
        }
    }

    /// <summary>
    /// Captures a single frame of the wallpaper and saves it as a PNG, center-cropped
    /// to the chosen aspect ratio (largest rectangle that fits — no scaling, no bars).
    /// </summary>
    public async Task CaptureScreenshotAsync(
        WallpaperEngineInstall we,
        string projectJsonPath,
        ScreenshotSettings settings,
        string outputPath,
        IProgress<string> progress,
        CancellationToken ct)
    {
        _we = we;
        _desktopWallpapers = WallpaperEngineLocator.GetCurrentWallpapers(we);

        WindowCapture? capture = null;
        bool succeeded = false;
        try
        {
            progress.Report("Setting up the wallpaper...");
            await OpenAndPositionWindowAsync(projectJsonPath, settings.Width, settings.Height,
                settings.HideCaptureWindow, ct);

            progress.Report("Capturing...");
            capture = new WindowCapture(_hwnd);
            var warmup = Stopwatch.StartNew();
            while (!capture.HasFrame)
            {
                if (warmup.Elapsed > TimeSpan.FromSeconds(10))
                    throw new InvalidOperationException("Capture produced no frames (window minimized?).");
                await Task.Delay(30, ct);
            }
            await Task.Delay(800, ct); // let a few frames render for a clean, non-loading shot

            byte[] frame = new byte[capture.Stride * capture.Height];
            capture.TryCopyLatest(frame);
            int w = capture.Width, h = capture.Height, stride = capture.Stride;
            await Task.Run(() => SaveCroppedPng(frame, w, h, stride, settings.TargetRatio, outputPath), ct);
            succeeded = true;
        }
        finally
        {
            capture?.Dispose();
            if (!succeeded || settings.CloseWindowWhenDone)
                await Task.Run(CloseWindowAndRestoreDesktop);
        }
    }

    /// <summary>
    /// Opens the wallpaper in a borderless window sized exactly to width×height and
    /// positions it (off-screen when hidden). Shared by recording and screenshots.
    /// Windows Graphics Capture composes the window via DWM even off-screen — it only
    /// fails when minimized.
    /// </summary>
    private async Task OpenAndPositionWindowAsync(string projectJsonPath, int width, int height,
        bool hide, CancellationToken ct)
    {
        RunWeCommand(_we!,
            $"-control openWallpaper -file \"{projectJsonPath}\" " +
            $"-playInWindow \"{CaptureWindowTitle}\" -width {width} -height {height}");

        _hwnd = await WaitForWindowAsync(CaptureWindowTitle, TimeSpan.FromSeconds(20), ct)
               ?? throw new InvalidOperationException(
                   "Wallpaper Engine didn't open the preview window. " +
                   "Check that WE is working and that the wallpaper isn't of type 'application'.");

        NativeMethods.SetWindowLongPtr(_hwnd, NativeMethods.GWL_STYLE,
            new IntPtr(NativeMethods.WS_POPUP | NativeMethods.WS_VISIBLE));

        // Hide the window fully BELOW the whole virtual desktop (all monitors combined),
        // not just left of the primary — otherwise a monitor placed to the left/top would
        // display the "off-screen" window. DWM still composes it there for the capture.
        int posX = 0, posY = 0;
        if (hide)
        {
            posX = NativeMethods.GetSystemMetrics(NativeMethods.SM_XVIRTUALSCREEN);
            int vTop = NativeMethods.GetSystemMetrics(NativeMethods.SM_YVIRTUALSCREEN);
            int vHeight = NativeMethods.GetSystemMetrics(NativeMethods.SM_CYVIRTUALSCREEN);
            posY = vTop + vHeight + 8; // one past the bottom-most pixel of every monitor
        }
        NativeMethods.SetWindowPos(_hwnd, IntPtr.Zero, posX, posY, width, height,
            NativeMethods.SWP_NOZORDER | NativeMethods.SWP_FRAMECHANGED);
        await Task.Delay(400, ct); // let the render settle
    }

    /// <summary>
    /// Builds a small frozen thumbnail (nearest-neighbor downscale) from a BGRA frame,
    /// cheap enough to run several times a second for the live preview.
    /// </summary>
    private static ImageSource BuildPreview(byte[] bgra, int width, int height, int stride)
    {
        const int tw = 360;
        int th = Math.Max(1, (int)((long)height * tw / width));
        var dst = new byte[tw * th * 4];
        for (int y = 0; y < th; y++)
        {
            int srow = (y * height / th) * stride;
            int drow = y * tw * 4;
            for (int x = 0; x < tw; x++)
            {
                int si = srow + (x * width / tw) * 4;
                int di = drow + x * 4;
                dst[di] = bgra[si];
                dst[di + 1] = bgra[si + 1];
                dst[di + 2] = bgra[si + 2];
                dst[di + 3] = bgra[si + 3];
            }
        }
        var bmp = BitmapSource.Create(tw, th, 96, 96, PixelFormats.Bgra32, null, dst, tw * 4);
        bmp.Freeze();
        return bmp;
    }

    /// <summary>
    /// Saves a BGRA frame to PNG. If a target ratio is given, center-crops to the
    /// largest rectangle of that ratio that fits inside the frame (no upscaling).
    /// </summary>
    private static void SaveCroppedPng(byte[] bgra, int width, int height, int stride,
        double? targetRatio, string outputPath)
    {
        var src = BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgra32, null, bgra, stride);
        src.Freeze();

        BitmapSource final = src;
        if (targetRatio is double ratio && ratio > 0)
        {
            double srcRatio = (double)width / height;
            int w, h;
            if (srcRatio > ratio) { h = height; w = (int)Math.Round(h * ratio); } // too wide → limit height
            else { w = width; h = (int)Math.Round(w / ratio); }                    // too tall → limit width
            w = Math.Clamp(w, 1, width);
            h = Math.Clamp(h, 1, height);
            int x = (width - w) / 2, y = (height - h) / 2;
            final = new CroppedBitmap(src, new Int32Rect(x, y, w, h));
            final.Freeze();
        }

        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(final));
        using var fs = File.Create(outputPath);
        encoder.Save(fs);
    }

    /// <summary>
    /// Closes the recording window and re-applies the desktop wallpaper each monitor
    /// had before: some WE versions also stop the desktop wallpaper when a windowed
    /// one is closed, which would leave the user staring at a plain background.
    /// </summary>
    private void CloseWindowAndRestoreDesktop()
    {
        if (_we == null) return;

        // 1) WE's own command for the named window.
        try { RunWeCommand(_we, $"-control closeWallpaper -playInWindow \"{CaptureWindowTitle}\""); } catch { }

        // 2) If it survived, close just that window (precise target, nothing else).
        for (int i = 0; i < 15 && _hwnd != IntPtr.Zero && NativeMethods.IsWindow(_hwnd); i++)
            Thread.Sleep(100);
        if (_hwnd != IntPtr.Zero && NativeMethods.IsWindow(_hwnd))
            try { NativeMethods.PostMessage(_hwnd, NativeMethods.WM_CLOSE, IntPtr.Zero, IntPtr.Zero); } catch { }

        // 3) Put back what each monitor had, so the desktop ends up exactly as it was.
        foreach (var (monitor, project) in _desktopWallpapers)
            try { RunWeCommand(_we, $"-control openWallpaper -file \"{project}\" -monitor {monitor}"); } catch { }
    }

    private static void RunWeCommand(WallpaperEngineInstall we, string arguments)
    {
        using var p = Process.Start(new ProcessStartInfo(we.ExePath, arguments)
        {
            UseShellExecute = false,
            CreateNoWindow = true
        });
    }

    private static async Task<IntPtr?> WaitForWindowAsync(string title, TimeSpan timeout, CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        while (sw.Elapsed < timeout)
        {
            IntPtr h = NativeMethods.FindWindow(null, title);
            if (h != IntPtr.Zero) return h;
            await Task.Delay(150, ct);
        }
        return null;
    }
}
