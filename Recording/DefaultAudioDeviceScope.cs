using NAudio.CoreAudioApi;
using WEVG.Native;

namespace WEVG.Recording;

/// <summary>
/// Temporarily makes another output device the system default — Wallpaper Engine
/// listens to the default device, so the song can play somewhere the user can't
/// hear (e.g. an unused HDMI/digital output) while the wallpaper still reacts.
/// Disposing restores the previous default of each role: many people use one device
/// for music and another one for calls.
/// </summary>
internal sealed class DefaultAudioDeviceScope : IDisposable
{
    private static readonly ERole[] Roles = [ERole.Console, ERole.Multimedia, ERole.Communications];

    private readonly string _device;
    private Dictionary<ERole, string>? _previous;

    /// <summary>
    /// True if the system default render device is now the requested one (or already
    /// was). If false, the switch was refused and Wallpaper Engine won't hear the song
    /// on that device — the caller should fall back to the real default.
    /// </summary>
    public bool Switched { get; }

    public DefaultAudioDeviceScope(string newDeviceId, Dictionary<ERole, string> previous)
    {
        _device = newDeviceId;
        if (previous.GetValueOrDefault(ERole.Multimedia) == newDeviceId) { Switched = true; return; } // nothing to switch

        _previous = previous;
        // Cover every role so WE follows the switch whichever one it tracks.
        foreach (var role in Roles) Set(newDeviceId, role);
        Switched = Current().GetValueOrDefault(ERole.Multimedia) == newDeviceId;
    }

    public void Dispose()
    {
        if (_previous == null) return;
        Restore(_previous, _device);
        _previous = null;
    }

    /// <summary>The default device of each role right now.</summary>
    public static Dictionary<ERole, string> Current()
    {
        var found = new Dictionary<ERole, string>();
        foreach (var role in Roles)
            try
            {
                using var devices = new MMDeviceEnumerator();
                using var device = devices.GetDefaultAudioEndpoint(DataFlow.Render, (Role)(int)role);
                found[role] = device.ID;
            }
            catch { /* no device for this role */ }
        return found;
    }

    /// <summary>Gives each role its device back, leaving alone the ones that no longer point to the recording's.</summary>
    public static void Restore(Dictionary<ERole, string> previous, string recordingDevice)
    {
        var now = Current();
        foreach (var (role, device) in previous)
            if (now.GetValueOrDefault(role) == recordingDevice) Set(device, role);
    }

    private static void Set(string deviceId, ERole role)
    {
        // Each role on its own: one that fails must not leave the others changed.
        try { ((IPolicyConfig)new PolicyConfigClient()).SetDefaultEndpoint(deviceId, role); } catch { }
    }
}
