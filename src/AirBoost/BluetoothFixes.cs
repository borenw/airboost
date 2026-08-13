using System.Diagnostics;
using System.Security.Principal;
using System.ServiceProcess;
using System.Text.Json;
using Microsoft.Win32;

namespace AirBoost;

/// <summary>One endpoint we want to enable or disable, addressed by its registry GUID.</summary>
public sealed class EndpointToggle
{
    /// <summary>"Render" or "Capture".</summary>
    public string Flow { get; set; } = "Render";
    public string Guid { get; set; } = "";
    public string Name { get; set; } = "";
    public bool Enable { get; set; }
}

/// <summary>The work an elevated AirBoost instance should perform, handed over as a JSON file.</summary>
public sealed class FixJob
{
    /// <summary>null leaves the value alone; true writes DisableAbsoluteVolume=1.</summary>
    public bool? SetAbsoluteVolumeDisabled { get; set; }
    public List<EndpointToggle> Endpoints { get; set; } = new();
    public bool RestartBluetoothService { get; set; }
    public bool RestartAudioService { get; set; }
}

public sealed class FixResult
{
    public bool Success { get; set; }
    public List<string> Log { get; set; } = new();
    public List<string> Warnings { get; set; } = new();
    public string? Error { get; set; }
}

/// <summary>
/// The Windows-side fixes for "AirPods are too quiet even at 100%".
///
/// 1. DisableAbsoluteVolume — stops Windows from mapping its master slider onto the headset's
///    own AVRCP absolute-volume scale. With it off, Windows renders at full digital scale and
///    the headset stays at whatever volume it was set to, which on AirPods is usually much louder.
/// 2. Disabling the "Hands-Free AG Audio" endpoint — if anything opens the Bluetooth mic, Windows
///    drops the link from A2DP to HFP, which is both quiet and low quality. Removing that endpoint
///    keeps the link on A2DP.
/// </summary>
public static class BluetoothFixes
{
    private const string BthEnumParameters = @"SYSTEM\CurrentControlSet\Services\BTHENUM\Parameters";
    private const string AbsoluteVolumeValue = "DisableAbsoluteVolume";
    private const string MMDevicesRoot = @"SOFTWARE\Microsoft\Windows\CurrentVersion\MMDevices\Audio";
    private const string DeviceStateValue = "DeviceState";

    private const int DeviceStateEnabled = 0x00000001;
    private const int DeviceStateDisabled = unchecked((int)0x10000001);

    public static bool IsElevated
    {
        get
        {
            try
            {
                using var identity = WindowsIdentity.GetCurrent();
                return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
            }
            catch (Exception)
            {
                return false;
            }
        }
    }

    /// <summary>
    /// Current DisableAbsoluteVolume setting. null means the value has never been written, which
    /// Windows treats the same as 0 (absolute volume on).
    /// </summary>
    public static bool? ReadAbsoluteVolumeDisabled()
    {
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(BthEnumParameters, writable: false);
            if (key?.GetValue(AbsoluteVolumeValue) is int v) return v != 0;
        }
        catch (Exception)
        {
            // Unreadable (policy or a stripped-down SKU) — report "unknown" rather than guessing.
        }
        return null;
    }

    /// <summary>Reads DeviceState straight from the registry, so disabled endpoints are visible too.</summary>
    public static bool? ReadEndpointEnabled(string flow, string guid)
    {
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey($@"{MMDevicesRoot}\{flow}\{guid}", writable: false);
            if (key?.GetValue(DeviceStateValue) is int v) return (v & unchecked((int)0xF0000000)) == 0;
        }
        catch (Exception)
        {
            // Fall through to "unknown".
        }
        return null;
    }

    // ---------------------------------------------------------------- elevated side

    /// <summary>Runs a job. Must be called from an elevated process.</summary>
    public static FixResult Execute(FixJob job)
    {
        var result = new FixResult { Success = true };

        if (!IsElevated)
        {
            result.Success = false;
            result.Error = "AirBoost needs administrator rights to change these settings.";
            return result;
        }

        if (job.SetAbsoluteVolumeDisabled is bool disable)
        {
            try
            {
                using var key = Registry.LocalMachine.CreateSubKey(BthEnumParameters, writable: true)
                    ?? throw new InvalidOperationException($@"Could not open HKLM\{BthEnumParameters}");
                key.SetValue(AbsoluteVolumeValue, disable ? 1 : 0, RegistryValueKind.DWord);
                result.Log.Add(disable
                    ? "Bluetooth absolute volume disabled (DisableAbsoluteVolume = 1)."
                    : "Bluetooth absolute volume restored (DisableAbsoluteVolume = 0).");
            }
            catch (Exception ex)
            {
                result.Success = false;
                result.Error = $"Could not write DisableAbsoluteVolume: {ex.Message}";
                return result;
            }
        }

        foreach (var toggle in job.Endpoints)
        {
            string path = $@"{MMDevicesRoot}\{toggle.Flow}\{toggle.Guid}";
            try
            {
                using var key = Registry.LocalMachine.OpenSubKey(path, writable: true);
                if (key is null)
                {
                    result.Warnings.Add($"Endpoint not found in the registry: {toggle.Name}");
                    continue;
                }
                key.SetValue(DeviceStateValue, toggle.Enable ? DeviceStateEnabled : DeviceStateDisabled,
                    RegistryValueKind.DWord);
                result.Log.Add($"{(toggle.Enable ? "Enabled" : "Disabled")} endpoint: {toggle.Name}");
            }
            catch (UnauthorizedAccessException)
            {
                // The MMDevices keys are owned by SYSTEM on some builds and deny even Administrators.
                result.Warnings.Add(
                    $"Windows refused to change \"{toggle.Name}\" in the registry. " +
                    "Use Sound Control Panel → Playback → right-click the device → Disable instead.");
            }
            catch (Exception ex)
            {
                result.Warnings.Add($"Could not change \"{toggle.Name}\": {ex.Message}");
            }
        }

        if (job.RestartBluetoothService) RestartService("bthserv", "Bluetooth Support Service", result);
        if (job.RestartAudioService) RestartService("Audiosrv", "Windows Audio", result);

        return result;
    }

    private static void RestartService(string serviceName, string display, FixResult result)
    {
        try
        {
            using var sc = new ServiceController(serviceName);
            var timeout = TimeSpan.FromSeconds(20);

            if (sc.Status != ServiceControllerStatus.Stopped)
            {
                sc.Stop(stopDependentServices: true);
                sc.WaitForStatus(ServiceControllerStatus.Stopped, timeout);
            }

            sc.Start();
            sc.WaitForStatus(ServiceControllerStatus.Running, timeout);
            result.Log.Add($"Restarted {display}.");
        }
        catch (Exception ex)
        {
            result.Warnings.Add($"Could not restart {display} ({ex.Message}). A reboot will apply the change.");
        }
    }

    // ---------------------------------------------------------------- unelevated side

    /// <summary>
    /// Relaunches this exe elevated to run <paramref name="job"/> and waits for it.
    /// Returns null if the user dismissed the UAC prompt.
    /// </summary>
    public static FixResult? RunElevated(FixJob job)
    {
        string jobPath = Path.Combine(Path.GetTempPath(), $"airboost-job-{Guid.NewGuid():N}.json");
        string resultPath = jobPath + ".result";

        try
        {
            File.WriteAllText(jobPath, JsonSerializer.Serialize(job));

            var psi = new ProcessStartInfo
            {
                FileName = Environment.ProcessPath ?? Application.ExecutablePath,
                Arguments = $"--run-job \"{jobPath}\"",
                UseShellExecute = true,
                Verb = "runas",
            };

            using var process = Process.Start(psi);
            if (process is null) return null;
            process.WaitForExit(120_000);

            if (File.Exists(resultPath))
            {
                var text = File.ReadAllText(resultPath);
                return JsonSerializer.Deserialize<FixResult>(text)
                    ?? new FixResult { Success = false, Error = "The elevated helper returned nothing." };
            }

            return new FixResult
            {
                Success = false,
                Error = "The elevated helper exited without writing a result.",
            };
        }
        catch (System.ComponentModel.Win32Exception)
        {
            // ERROR_CANCELLED — the user said no to UAC.
            return null;
        }
        catch (Exception ex)
        {
            return new FixResult { Success = false, Error = ex.Message };
        }
        finally
        {
            TryDelete(jobPath);
            TryDelete(resultPath);
        }
    }

    /// <summary>Entry point for the elevated child process.</summary>
    public static int RunJobFromFile(string jobPath)
    {
        FixResult result;
        try
        {
            var job = JsonSerializer.Deserialize<FixJob>(File.ReadAllText(jobPath))
                ?? throw new InvalidOperationException("Empty job file.");
            result = Execute(job);
        }
        catch (Exception ex)
        {
            result = new FixResult { Success = false, Error = ex.Message };
        }

        try { File.WriteAllText(jobPath + ".result", JsonSerializer.Serialize(result)); }
        catch (Exception) { /* nothing useful left to do — the exit code still carries the verdict */ }

        return result.Success ? 0 : 1;
    }

    public static void OpenSoundControlPanel()
    {
        try
        {
            Process.Start(new ProcessStartInfo("control", "mmsys.cpl,,0") { UseShellExecute = true });
        }
        catch (Exception)
        {
            // Control panel missing or blocked by policy; the UI already tells the user what to do.
        }
    }

    private static void TryDelete(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); }
        catch (Exception) { /* temp file, best effort */ }
    }
}
