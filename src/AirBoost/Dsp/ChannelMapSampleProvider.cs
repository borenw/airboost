using NAudio.Wave;

namespace AirBoost.Dsp;

/// <summary>
/// Re-frames a stream to a different channel count. Extra output channels are filled with silence
/// rather than a copy, so a 2-channel capture landing on a 6-channel endpoint stays stereo instead
/// of turning into mono-everywhere.
/// </summary>
public sealed class ChannelMapSampleProvider : ISampleProvider
{
    private readonly ISampleProvider _source;
    private readonly int _sourceChannels;
    private readonly int _targetChannels;
    private float[] _sourceBuffer = Array.Empty<float>();

    public ChannelMapSampleProvider(ISampleProvider source, int targetChannels)
    {
        _source = source;
        _sourceChannels = source.WaveFormat.Channels;
        _targetChannels = targetChannels;
        WaveFormat = WaveFormat.CreateIeeeFloatWaveFormat(source.WaveFormat.SampleRate, targetChannels);
    }

    public WaveFormat WaveFormat { get; }

    public int Read(float[] buffer, int offset, int count)
    {
        int frames = count / _targetChannels;
        int needed = frames * _sourceChannels;

        if (_sourceBuffer.Length < needed) _sourceBuffer = new float[needed];

        int read = _source.Read(_sourceBuffer, 0, needed);
        int framesRead = read / _sourceChannels;

        for (int frame = 0; frame < framesRead; frame++)
        {
            int src = frame * _sourceChannels;
            int dst = offset + frame * _targetChannels;

            if (_sourceChannels == 1 && _targetChannels >= 2)
            {
                // Mono capture: put it on both fronts so it is not stuck in the left ear.
                buffer[dst] = _sourceBuffer[src];
                buffer[dst + 1] = _sourceBuffer[src];
                for (int ch = 2; ch < _targetChannels; ch++) buffer[dst + ch] = 0f;
                continue;
            }

            int copy = Math.Min(_sourceChannels, _targetChannels);
            for (int ch = 0; ch < copy; ch++) buffer[dst + ch] = _sourceBuffer[src + ch];
            for (int ch = copy; ch < _targetChannels; ch++) buffer[dst + ch] = 0f;
        }

        return framesRead * _targetChannels;
    }
}
