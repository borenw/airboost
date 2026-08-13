using NAudio.CoreAudioApi;
using NAudio.CoreAudioApi.Interfaces;

namespace AirBoost;

/// <summary>
/// Makes sure nothing downstream is quietly throwing away headroom: the endpoint master volume,
/// its mute flag, and every per-app session volume are pinned at 100%.
///
/// This matters more than it sounds. A Chrome tab left at 30% or a game with its own session
/// slider low looks like "Windows is quiet" even when the master slider reads 100.
/// </summary>
public sealed class VolumeMaximizer : IDisposable
{
    private readonly System.Windows.Forms.Timer _timer = new() { Interval = 2000 };
    private string? _endpointId;
    private bool _includeSessions = true;

    public event Action<string>? Reported;

    public bool IsRunning => _timer.Enabled;

    public VolumeMaximizer()
    {
        _timer.Tick += (_, _) => ApplyOnce();
    }

    public void Start(string endpointId, bool includeSessions)
    {
        _endpointId = endpointId;
        _includeSessions = includeSessions;
        ApplyOnce();
        _timer.Start();
    }

    public void Stop() => _timer.Stop();

    /// <summary>Applies the maximum once. Safe to call whether or not the watchdog is running.</summary>
    public void ApplyOnce()
    {
        if (string.IsNullOrEmpty(_endpointId)) return;

        using var device = AudioDevices.Open(_endpointId);
        if (device is null || device.State != DeviceState.Active) return;

        try
        {
            var endpointVolume = device.AudioEndpointVolume;
            if (endpointVolume.Mute) endpointVolume.Mute = false;
            if (endpointVolume.MasterVolumeLevelScalar < 0.999f) endpointVolume.MasterVolumeLevelScalar = 1.0f;

            // Some endpoints expose per-channel volumes that can sit below the master.
            for (int ch = 0; ch < endpointVolume.Channels.Count; ch++)
            {
                if (endpointVolume.Channels[ch].VolumeLevelScalar < 0.999f)
                    endpointVolume.Channels[ch].VolumeLevelScalar = 1.0f;
            }
        }
        catch (Exception ex)
        {
            Reported?.Invoke($"Could not set the master volume: {ex.Message}");
            return;
        }

        if (!_includeSessions) return;

        try
        {
            var manager = device.AudioSessionManager;
            manager.RefreshSessions();
            var sessions = manager.Sessions;

            for (int i = 0; i < sessions.Count; i++)
            {
                var session = sessions[i];
                if (session.State == AudioSessionState.AudioSessionStateExpired) continue;

                var simple = session.SimpleAudioVolume;
                if (simple.Mute) simple.Mute = false;
                if (simple.Volume < 0.999f) simple.Volume = 1.0f;
            }
        }
        catch (Exception ex)
        {
            Reported?.Invoke($"Could not set per-app volumes: {ex.Message}");
        }
    }

    /// <summary>Current master volume as a percentage, or null when the endpoint is unavailable.</summary>
    public static int? ReadMasterPercent(string endpointId)
    {
        using var device = AudioDevices.Open(endpointId);
        if (device is null || device.State != DeviceState.Active) return null;
        try { return (int)Math.Round(device.AudioEndpointVolume.MasterVolumeLevelScalar * 100); }
        catch (Exception) { return null; }
    }

    public void Dispose()
    {
        _timer.Stop();
        _timer.Dispose();
    }
}
