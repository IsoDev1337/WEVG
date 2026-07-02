using NAudio.CoreAudioApi;
using WEVG.Native;

namespace WEVG.Recording;

/// <summary>
/// Temporarily makes another output device the system default — Wallpaper Engine
/// listens to the default device, so the song can play somewhere the user can't
/// hear (e.g. an unused HDMI/digital output) while the wallpaper still reacts.
/// Disposing restores the previous default.
/// </summary>
internal sealed class DefaultAudioDeviceScope : IDisposable
{
    private readonly string? _previousId;

    /// <summary>
    /// True if the system default render device is now the requested one (or already
    /// was). If false, the switch was refused and Wallpaper Engine won't hear the song
    /// on that device — the caller should fall back to the real default.
    /// </summary>
    public bool Switched { get; }

    public DefaultAudioDeviceScope(string newDeviceId)
    {
        using var devices = new MMDeviceEnumerator();
        string currentId = devices.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia).ID;
        if (currentId == newDeviceId) { Switched = true; return; } // nothing to switch

        _previousId = currentId;
        SetDefault(newDeviceId);
        Switched = IsDefault(newDeviceId);
    }

    public void Dispose()
    {
        if (_previousId == null) return;
        try { SetDefault(_previousId); } catch { /* best effort: never break cleanup */ }
    }

    private static bool IsDefault(string deviceId)
    {
        try
        {
            using var devices = new MMDeviceEnumerator();
            return devices.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia).ID == deviceId;
        }
        catch { return false; }
    }

    private static void SetDefault(string deviceId)
    {
        var policy = (IPolicyConfig)new PolicyConfigClient();
        // Cover every role so WE follows the switch whichever one it tracks.
        policy.SetDefaultEndpoint(deviceId, ERole.Console);
        policy.SetDefaultEndpoint(deviceId, ERole.Multimedia);
        policy.SetDefaultEndpoint(deviceId, ERole.Communications);
    }
}
