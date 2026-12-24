using System.Globalization;
using WEVG.Cli;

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
Check(CliOptions.WantsHelp(["record", "--help"]), "help inside a command");
foreach (var command in CliOptions.Commands) Check(CliOptions.Help.Contains($"WEVG {command}"), $"{command} isn't in the help");

Console.WriteLine(failures == 0 ? "All good." : $"{failures} failed.");
return failures;
