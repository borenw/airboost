using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Win32;

namespace AirBoost;

public sealed class AppSettings
{
    public string? OutputDeviceId { get; set; }
    public string? SourceDeviceId { get; set; }
    public float GainDb { get; set; } = 8f;
    public bool LimiterEnabled { get; set; } = true;
    public int LatencyMs { get; set; } = 90;
    public bool KeepVolumesMaxed { get; set; } = true;
    public bool IncludeAppVolumes { get; set; } = true;
    public bool StartMinimized { get; set; }
    public bool AutoStartBoost { get; set; }
    public bool HotkeysEnabled { get; set; } = true;

    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string RunValue = "AirBoost";

    [JsonIgnore]
    public static string Path { get; } = System.IO.Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "AirBoost", "settings.json");

    public static AppSettings Load()
    {
        try
        {
            if (File.Exists(Path))
                return JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(Path)) ?? new AppSettings();
        }
        catch (Exception)
        {
            // Corrupt or unreadable settings should never stop the app from opening.
        }
        return new AppSettings();
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(Path)!);
            File.WriteAllText(Path, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch (Exception)
        {
            // Read-only profile or roaming hiccup — losing preferences is not worth an error dialog.
        }
    }

    // ------------------------------------------------------------ start with Windows

    public static bool RunAtLogin
    {
        get
        {
            try
            {
                using var key = Registry.CurrentUser.OpenSubKey(RunKey, writable: false);
                return key?.GetValue(RunValue) is string s && s.Length > 0;
            }
            catch (Exception) { return false; }
        }
        set
        {
            try
            {
                using var key = Registry.CurrentUser.CreateSubKey(RunKey, writable: true);
                if (key is null) return;

                if (value)
                {
                    string exe = Environment.ProcessPath ?? Application.ExecutablePath;
                    key.SetValue(RunValue, $"\"{exe}\" --minimized");
                }
                else if (key.GetValue(RunValue) is not null)
                {
                    key.DeleteValue(RunValue, throwOnMissingValue: false);
                }
            }
            catch (Exception)
            {
                // Blocked by policy; the checkbox just will not stick.
            }
        }
    }
}
