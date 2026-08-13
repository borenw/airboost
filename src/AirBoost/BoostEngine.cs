using AirBoost.Dsp;
using NAudio.CoreAudioApi;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;

namespace AirBoost;

/// <summary>
/// The software amplifier: capture everything Windows mixes for one endpoint, add gain, limit it,
/// and play the result to a different endpoint.
///
/// The source and the output must be different devices. Capturing an endpoint's loopback and
/// playing back into that same endpoint is a feedback loop that runs away in under a second, so
/// <see cref="Start"/> refuses to do it.
/// </summary>
public sealed class BoostEngine : IDisposable
{
    private WasapiLoopbackCapture? _capture;
    private WasapiOut? _output;
    private BufferedWaveProvider? _buffer;
    private GainLimiterSampleProvider? _gain;
    private MMDevice? _sourceDevice;
    private MMDevice? _outputDevice;
    private int _maxBufferedBytes;

    /// <summary>Raised when the engine stops on its own — device unplugged, driver reset, format change.</summary>
    public event Action<string>? Faulted;

    public bool IsRunning { get; private set; }

    public string? SourceName { get; private set; }
    public string? OutputName { get; private set; }

    /// <summary>How much extra gain to apply, in dB. Takes effect immediately while running.</summary>
    public float GainDb
    {
        get => _gain?.GainDb ?? 0f;
        set { if (_gain is not null) _gain.GainDb = value; }
    }

    public bool LimiterEnabled
    {
        get => _gain?.LimiterEnabled ?? true;
        set { if (_gain is not null) _gain.LimiterEnabled = value; }
    }

    public float ReadPeak() => _gain?.ReadPeak() ?? 0f;

    public float GainReductionDb => _gain?.GainReductionDb ?? 0f;

    public int BufferedMs => (int)(_buffer?.BufferedDuration.TotalMilliseconds ?? 0);

    /// <summary>
    /// Starts capturing <paramref name="sourceId"/> and playing the boosted result to
    /// <paramref name="outputId"/>. Throws <see cref="InvalidOperationException"/> with a message
    /// meant for the user if the pair cannot work.
    /// </summary>
    public void Start(string sourceId, string outputId, float gainDb, bool limiter, int latencyMs = 90)
    {
        if (IsRunning) Stop();

        if (string.Equals(sourceId, outputId, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException(
                "The source and the output are the same device. That would feed the boosted audio " +
                "straight back into itself. Pick a different device for Windows to play into.");
        }

        _sourceDevice = AudioDevices.Open(sourceId)
            ?? throw new InvalidOperationException("The source device is no longer available.");
        _outputDevice = AudioDevices.Open(outputId)
            ?? throw new InvalidOperationException("The output device is no longer available.");

        SourceName = SafeName(_sourceDevice);
        OutputName = SafeName(_outputDevice);

        try
        {
            var outputFormat = _outputDevice.AudioClient.MixFormat;

            _capture = new WasapiLoopbackCapture(_sourceDevice);
            var captureFormat = _capture.WaveFormat;

            _buffer = new BufferedWaveProvider(captureFormat)
            {
                BufferDuration = TimeSpan.FromSeconds(2),
                DiscardOnBufferOverflow = true,
                // Hand silence to the renderer when the capture side has nothing yet, so the
                // output never underruns into a stutter.
                ReadFully = true,
            };

            // The two endpoints run off independent clocks. Cap how far the capture side is
            // allowed to run ahead, or the latency creeps up over a long listening session.
            _maxBufferedBytes = (int)(captureFormat.AverageBytesPerSecond * (latencyMs * 3 / 1000.0));

            ISampleProvider chain = _buffer.ToSampleProvider();

            if (captureFormat.SampleRate != outputFormat.SampleRate)
                chain = new WdlResamplingSampleProvider(chain, outputFormat.SampleRate);

            if (chain.WaveFormat.Channels != outputFormat.Channels)
                chain = new ChannelMapSampleProvider(chain, outputFormat.Channels);

            _gain = new GainLimiterSampleProvider(chain) { GainDb = gainDb, LimiterEnabled = limiter };

            _capture.DataAvailable += OnDataAvailable;
            _capture.RecordingStopped += OnRecordingStopped;

            _output = new WasapiOut(_outputDevice, AudioClientShareMode.Shared, true, latencyMs);
            _output.PlaybackStopped += OnPlaybackStopped;
            _output.Init(_gain);

            _capture.StartRecording();
            _output.Play();

            IsRunning = true;
        }
        catch (Exception)
        {
            Stop();
            throw;
        }
    }

    private void OnDataAvailable(object? sender, WaveInEventArgs e)
    {
        var buffer = _buffer;
        if (buffer is null || e.BytesRecorded == 0) return;

        // Drop a block rather than let the queue grow without bound when the render clock is
        // slower than the capture clock. One dropped block is a click; unbounded growth is a
        // second of delay by the end of an album.
        if (_maxBufferedBytes > 0 && buffer.BufferedBytes > _maxBufferedBytes) return;

        buffer.AddSamples(e.Buffer, 0, e.BytesRecorded);
    }

    private void OnRecordingStopped(object? sender, StoppedEventArgs e)
    {
        if (!IsRunning) return;
        IsRunning = false;
        Faulted?.Invoke(e.Exception?.Message ?? "Audio capture stopped.");
    }

    private void OnPlaybackStopped(object? sender, StoppedEventArgs e)
    {
        if (!IsRunning) return;
        IsRunning = false;
        Faulted?.Invoke(e.Exception?.Message ?? "Audio playback stopped.");
    }

    public void Stop()
    {
        IsRunning = false;

        if (_capture is not null)
        {
            _capture.DataAvailable -= OnDataAvailable;
            _capture.RecordingStopped -= OnRecordingStopped;
            try { _capture.StopRecording(); } catch (Exception) { /* already gone */ }
            try { _capture.Dispose(); } catch (Exception) { /* already gone */ }
            _capture = null;
        }

        if (_output is not null)
        {
            _output.PlaybackStopped -= OnPlaybackStopped;
            try { _output.Stop(); } catch (Exception) { /* already gone */ }
            try { _output.Dispose(); } catch (Exception) { /* already gone */ }
            _output = null;
        }

        _buffer = null;
        _gain = null;

        _sourceDevice?.Dispose();
        _sourceDevice = null;
        _outputDevice?.Dispose();
        _outputDevice = null;
    }

    private static string SafeName(MMDevice device)
    {
        try { return device.FriendlyName; }
        catch (Exception) { return "(unknown device)"; }
    }

    public void Dispose() => Stop();
}
