using NAudio.CoreAudioApi;

namespace AirBoost;

/// <summary>
/// A snapshot of one render endpoint, safe to bind to UI controls.
/// </summary>
public sealed class EndpointInfo
{
    public required string Id { get; init; }
    public required string Name { get; init; }
    public required DeviceState State { get; init; }
    public bool IsDefault { get; init; }
    public bool IsBluetooth { get; init; }
    public bool IsHandsFree { get; init; }
    public bool IsVirtualCable { get; init; }

    public override string ToString()
    {
        var tags = new List<string>();
        if (IsDefault) tags.Add("default");
        if (IsBluetooth) tags.Add("bluetooth");
        if (IsHandsFree) tags.Add("hands-free");
        if (IsVirtualCable) tags.Add("virtual");
        if (State != DeviceState.Active) tags.Add(State.ToString().ToLowerInvariant());
        return tags.Count == 0 ? Name : $"{Name}  ({string.Join(", ", tags)})";
    }
}

public static class AudioDevices
{
    /// <summary>Substrings that mark an endpoint as the low-quality HFP/headset leg of a Bluetooth device.</summary>
    private static readonly string[] HandsFreeMarkers =
    {
        "hands-free", "handsfree", "headset", "hands free",
    };

    /// <summary>Names of the common virtual loopback cables the boost engine can capture from.</summary>
    private static readonly string[] VirtualCableMarkers =
    {
        "cable output", "cable input", "vb-audio", "vb audio", "voicemeeter",
        "virtual audio", "virtual cable", "vac ", "line 1 (virtual",
    };

    private static readonly string[] BluetoothMarkers =
    {
        "bluetooth", "airpods", "bt ", "wireless",
    };

    public static MMDeviceEnumerator NewEnumerator() => new();

    /// <summary>
    /// All render endpoints, active ones first. Disabled/unplugged endpoints are included so the
    /// user can see (and re-enable) a hands-free leg that AirBoost turned off.
    /// </summary>
    public static List<EndpointInfo> ListRenderEndpoints(bool includeInactive = false)
        => ListEndpoints(DataFlow.Render, includeInactive);

    public static List<EndpointInfo> ListEndpoints(DataFlow flow, bool includeInactive = false)
    {
        using var enumerator = NewEnumerator();

        string defaultId = "";
        try
        {
            using var def = enumerator.GetDefaultAudioEndpoint(flow, Role.Multimedia);
            defaultId = def.ID;
        }
        catch (Exception)
        {
            // No endpoint at all (headless VM, everything disabled) — leave defaultId empty.
        }

        var mask = includeInactive
            ? DeviceState.Active | DeviceState.Disabled | DeviceState.Unplugged
            : DeviceState.Active;

        var list = new List<EndpointInfo>();
        foreach (var device in enumerator.EnumerateAudioEndPoints(flow, mask))
        {
            using (device)
            {
                string name;
                try { name = device.FriendlyName; }
                catch (Exception) { continue; }

                list.Add(new EndpointInfo
                {
                    Id = device.ID,
                    Name = name,
                    State = device.State,
                    IsDefault = device.ID == defaultId,
                    IsBluetooth = Matches(name, BluetoothMarkers),
                    IsHandsFree = Matches(name, HandsFreeMarkers),
                    IsVirtualCable = Matches(name, VirtualCableMarkers),
                });
            }
        }

        return list
            .OrderByDescending(e => e.State == DeviceState.Active)
            .ThenByDescending(e => e.IsDefault)
            .ThenBy(e => e.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    /// <summary>Opens the live MMDevice for an endpoint id. Caller disposes. Null if it is gone.</summary>
    public static MMDevice? Open(string id)
    {
        try
        {
            using var enumerator = NewEnumerator();
            return enumerator.GetDevice(id);
        }
        catch (Exception)
        {
            return null;
        }
    }

    public static MMDevice? DefaultRender()
    {
        try
        {
            using var enumerator = NewEnumerator();
            return enumerator.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>
    /// The endpoint we think is the user's AirPods / Bluetooth headphones: the A2DP ("Stereo")
    /// leg, preferring the current default device when several match.
    /// </summary>
    public static EndpointInfo? GuessHeadphones(IEnumerable<EndpointInfo> endpoints)
    {
        var active = endpoints.Where(e => e.State == DeviceState.Active).ToList();

        return active.FirstOrDefault(e => e.IsBluetooth && !e.IsHandsFree && e.IsDefault)
            ?? active.FirstOrDefault(e => e.IsBluetooth && !e.IsHandsFree)
            ?? active.FirstOrDefault(e => e.IsBluetooth)
            ?? active.FirstOrDefault(e => e.IsDefault);
    }

    /// <summary>The endpoint id's GUID half — the key name used under MMDevices\Audio\Render.</summary>
    public static string EndpointGuid(string endpointId)
    {
        // Endpoint ids look like: {0.0.0.00000000}.{c9dbb0eb-...}
        int dot = endpointId.LastIndexOf(".{", StringComparison.Ordinal);
        return dot < 0 ? endpointId : endpointId[(dot + 1)..];
    }

    private static bool Matches(string name, string[] markers)
    {
        foreach (var m in markers)
        {
            if (name.Contains(m, StringComparison.OrdinalIgnoreCase)) return true;
        }
        return false;
    }
}
