using System.Globalization;
using System.Diagnostics;
using WEVG.Cli;
using WEVG.Models;
using WEVG.Recording;

int failures = 0;
void Check(bool ok, string what)
{
    if (ok) return;
    failures++;
    Console.WriteLine($"FAILED: {what}");
}
CliOptions Parse(params string[] args) => CliOptions.Parse(args);
void Refused(string what, params string[] args)
{
    try { CliOptions.Parse(args); Check(false, $"{what}: accepted"); }
    catch (CliException ex) { Check(ex.Code == ExitCode.BadUsage && ex.Message.Length > 0, $"{what}: exit code {ex.Code}"); }
}

// Numbers must read the same on a PC set to Spanish, where the decimal mark is a comma.
CultureInfo.CurrentCulture = new CultureInfo("es-ES");

string[] basic = ["record", "--wallpaper", @"C:\We\projects\myprojects\sea", "--audio", "song.WAV", "--out", "out.mp4"];
var o = CliOptions.Parse(basic);
Check(o is { Width: 1920, Height: 1080, Fps: 60, Quality: 16, Encoder: null, From: 0, Duration: null, AllowWorkshop: false, Json: false }, "defaults");
o = CliOptions.Parse([.. basic, "--size", "1080x1920", "--fps", "30", "--encoder", "NVENC", "--from", "12.5", "--duration", "8", "--json", "--device", "HDMI (TV)"]);
Check(o is { Width: 1080, Height: 1920, Fps: 30, Encoder: "nvenc", From: 12.5, Duration: 8.0, Json: true, Device: "HDMI (TV)" }, "every option");
Check(CliOptions.Parse([.. basic, "--encoder", "auto"]).Encoder == null, "auto encoder");

Refused("no arguments");
Refused("unknown command", "play");
Refused("unknown option", [.. basic, "--fast"]);
Refused("option without value at the end", [.. basic, "--size"]);
Refused("option without value before another", "record", "--wallpaper", "--audio", "a.wav", "--out", "o.mp4");
Refused("no wallpaper", "record", "--audio", "a.wav", "--out", "o.mp4");
Refused("no audio", "record", "--wallpaper", "w", "--out", "o.mp4");
Refused("no output", "record", "--wallpaper", "w", "--audio", "a.wav");
Refused("audio format", "record", "--wallpaper", "w", "--audio", "a.flac", "--out", "o.mp4");
Refused("video format", "record", "--wallpaper", "w", "--audio", "a.wav", "--out", "o.avi");
Refused("cover format", "cover", "--wallpaper", "w", "--out", "o.jpg");
Refused("odd size", [.. basic, "--size", "1921x1080"]);
Refused("size as text", [.. basic, "--size", "1080p"]);
Refused("0 fps", [.. basic, "--fps", "0"]);
Refused("quality out of range", [.. basic, "--quality", "52"]);
Refused("decimal comma", [.. basic, "--from", "12,5"]);
Refused("negative start", [.. basic, "--from", "-1"]);
Refused("zero duration", [.. basic, "--duration", "0"]);
Refused("encoder", [.. basic, "--encoder", "vp9"]);
Check(Parse("cover", "--wallpaper", "w", "--out", "o.PNG").Command == "cover", "cover needs no audio");
Check(Parse("list", "--json").Json, "list as JSON");

Check(CliOptions.IsFromWorkshop(@"D:\Steam\steamapps\workshop\content\431960\123\project.json"), "Workshop path");
Check(CliOptions.IsFromWorkshop("d:/steam/steamapps/WORKSHOP/Content/431960/123/project.json"), "Workshop path, other slashes and case");
Check(!CliOptions.IsFromWorkshop(@"C:\Steam\steamapps\common\wallpaper_engine\projects\myprojects\workshop\project.json"), "your own project called workshop");
Check(!CliOptions.IsFromWorkshop(@"D:\workshop\content\4319601\project.json"), "another number");

o = CliOptions.Parse([.. basic, "--from", "50", "--duration", "20"]);
Check(o.SecondsToRecord(60) == 10, "a stretch longer than what's left stops at the end");
Check(o.SecondsToRecord(100) == 20, "a stretch in the middle");
try { o.SecondsToRecord(50); Check(false, "starting past the end: accepted"); }
catch (CliException ex) { Check(ex.Message.Contains("50"), "starting past the end"); }

Check(!CliOptions.IsCli([]) && CliOptions.IsCli(["list"]), "no arguments opens the window");
string temp = Path.Combine(Path.GetTempPath(), "wevg-tests-" + Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(temp);
string dropped = Path.Combine(temp, "song.wav");
File.WriteAllText(dropped, "");
Check(!CliOptions.IsCli([dropped, temp]), "files and folders dropped on the exe open the window");
Check(CliOptions.IsCli(["record", dropped]), "a command with a file isn't a drop");
using (var first = OnlyOne.TryEnter(temp))
{
    Check(first != null, "the first recording gets in");
    Check(OnlyOne.TryEnter(temp) == null, "a second one at the same time doesn't");
}
using (var next = OnlyOne.TryEnter(temp)) Check(next != null, "the next one gets in when the first is done");
Directory.Delete(temp, recursive: true);
Check(!CliOptions.WantsHelp([.. basic, "--device", "help"]), "a value called help isn't asking for help");
Check(CliOptions.WantsHelp(["record", "--help"]), "help inside a command");
foreach (var command in CliOptions.Commands) Check(CliOptions.Help.Contains($"WEVG {command}"), $"{command} isn't in the help");

// With an ffmpeg at hand (WEVG_FFMPEG), a stretch of a longer song: the sound must stop where the video does.
if (Environment.GetEnvironmentVariable("WEVG_FFMPEG") is { Length: > 0 } ffmpeg)
{
    string folder = Directory.CreateTempSubdirectory("wevg-ffmpeg").FullName;
    string Run(string program, string arguments)
    {
        using var p = Process.Start(new ProcessStartInfo(program, arguments) { RedirectStandardOutput = true, RedirectStandardError = true, RedirectStandardInput = true })!;
        p.StandardInput.Close();
        var errors = p.StandardError.ReadToEndAsync();
        string output = p.StandardOutput.ReadToEnd();
        p.WaitForExit();
        return output + errors.Result;
    }
    string wav = Path.Combine(folder, "song.wav"), mp3 = Path.Combine(folder, "song.mp3");
    Run(ffmpeg, $"-y -f lavfi -i sine=frequency=220:duration=30 \"{wav}\"");
    Run(ffmpeg, $"-y -i \"{wav}\" \"{mp3}\"");
    foreach (var (song, mode) in new[] { (wav, AudioMode.Aac320), (wav, AudioMode.Lossless), (mp3, AudioMode.Lossless), (mp3, AudioMode.Aac320) })
    {
        var settings = new VisualizerSettings { Width = 64, Height = 64, Fps = 30, AudioMode = mode, StartSeconds = 12.345, Encoder = VideoEncoder.X264 };
        string video = Path.Combine(folder, "out" + settings.ContainerExtension);
        using var recorder = new FfmpegRecorder();
        recorder.Start(ffmpeg, settings, song, video, 64, 64, 4);
        var green = new byte[64 * 64 * 4];
        for (int k = 1; k < green.Length; k += 4) green[k] = 255;
        for (int i = 0; i < 120; i++) recorder.WriteFrame(green);
        int code = recorder.Finish(TimeSpan.FromSeconds(30));
        string found = Run(ffmpeg, $"-i \"{video}\" -map 0:a -c copy -f null -");
        var time = System.Text.RegularExpressions.Regex.Matches(found, @"time=00:00:(\d\d\.\d\d)").LastOrDefault();
        double sound = time == null ? -1 : double.Parse(time.Groups[1].Value, CultureInfo.InvariantCulture);
        Check(code == 0 && Math.Abs(sound - 4) < 0.06, $"{Path.GetExtension(song)} to {settings.ContainerExtension}: {sound} s of sound for 4 s of video");
    }
    // Read back the way a player does, the green must still be that green.
    string made = Path.Combine(folder, "out.mp4"), raw = Path.Combine(folder, "pixel.raw");
    Check(Run(ffmpeg, $"-i \"{made}\"").Contains("bt709"), "the video doesn't say which colors it uses");
    Run(ffmpeg, $"-y -i \"{made}\" -frames:v 1 -vf scale=in_color_matrix=bt709:in_range=tv -f rawvideo -pix_fmt rgb24 \"{raw}\"");
    var pixel = File.ReadAllBytes(raw)[..3];
    Check(pixel[0] < 12 && pixel[1] > 243 && pixel[2] < 12, $"pure green comes back as {string.Join(",", pixel)}");
    var asked = Stopwatch.StartNew();
    await FfmpegRecorder.DetectBestEncoderAsync(ffmpeg);
    Check(asked.Elapsed < TimeSpan.FromSeconds(12), $"looking for an encoder took {asked.Elapsed.TotalSeconds:0} s: ffmpeg is waiting for something");
    Directory.Delete(folder, recursive: true);
}
else Console.WriteLine("Without WEVG_FFMPEG, the ffmpeg checks are skipped.");

Console.WriteLine(failures == 0 ? "All good." : $"{failures} failed.");
return failures;
