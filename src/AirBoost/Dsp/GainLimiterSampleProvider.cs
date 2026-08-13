using NAudio.Wave;

namespace AirBoost.Dsp;

/// <summary>
/// Applies make-up gain, then a peak limiter so the extra gain turns into loudness instead of
/// clipping. Without the limiter a +12 dB boost just squares off every waveform peak, which is
/// what makes cheap "volume boosters" sound like a blown speaker.
///
/// Feed-forward design, no lookahead (lookahead would add latency to an already-delayed
/// Bluetooth path), with a soft-saturation stage to catch the few samples the envelope
/// follower cannot react to in time.
/// </summary>
public sealed class GainLimiterSampleProvider : ISampleProvider
{
    private readonly ISampleProvider _source;
    private readonly int _channels;

    private readonly float _attackCoefficient;
    private readonly float _releaseCoefficient;

    private float _envelope = 1f;
    private float _peakHold;
    private float _reductionHold = 1f;

    /// <summary>Where soft saturation starts, below the 1.0 full-scale point.</summary>
    private const float SoftKnee = 0.92f;

    public GainLimiterSampleProvider(ISampleProvider source, double attackMs = 1.5, double releaseMs = 180)
    {
        _source = source;
        _channels = source.WaveFormat.Channels;

        int rate = source.WaveFormat.SampleRate;
        _attackCoefficient = CoefficientFor(attackMs, rate);
        _releaseCoefficient = CoefficientFor(releaseMs, rate);
    }

    public WaveFormat WaveFormat => _source.WaveFormat;

    /// <summary>Make-up gain in dB. 0 is unity.</summary>
    public float GainDb { get; set; }

    public bool LimiterEnabled { get; set; } = true;

    /// <summary>Limiter ceiling in dB below full scale. -1 dB leaves a little room for the DAC.</summary>
    public float CeilingDb { get; set; } = -1.0f;

    /// <summary>Peak level of the last block, 0..1+. Read by the UI meter; reset on read.</summary>
    public float ReadPeak()
    {
        float value = _peakHold;
        _peakHold = 0;
        return value;
    }

    /// <summary>How hard the limiter is working right now, in dB (0 = not working).</summary>
    public float GainReductionDb => 20f * (float)Math.Log10(Math.Max(_reductionHold, 1e-4f));

    public int Read(float[] buffer, int offset, int count)
    {
        int read = _source.Read(buffer, offset, count);
        if (read == 0) return 0;

        float gain = (float)Math.Pow(10, GainDb / 20.0);
        float ceiling = (float)Math.Pow(10, CeilingDb / 20.0);

        int frames = read / _channels;
        float minEnvelope = 1f;
        float blockPeak = 0f;

        for (int frame = 0; frame < frames; frame++)
        {
            int baseIndex = offset + frame * _channels;

            // Gain first, then measure the frame's peak across all channels so the limiter moves
            // every channel by the same amount and the stereo image does not wander.
            float framePeak = 0f;
            for (int ch = 0; ch < _channels; ch++)
            {
                float sample = buffer[baseIndex + ch] * gain;
                buffer[baseIndex + ch] = sample;
                float magnitude = Math.Abs(sample);
                if (magnitude > framePeak) framePeak = magnitude;
            }

            if (LimiterEnabled)
            {
                float target = framePeak > ceiling ? ceiling / framePeak : 1f;

                // Clamp down fast, let go slowly.
                float coefficient = target < _envelope ? _attackCoefficient : _releaseCoefficient;
                _envelope += (target - _envelope) * coefficient;

                for (int ch = 0; ch < _channels; ch++)
                {
                    buffer[baseIndex + ch] = SoftClip(buffer[baseIndex + ch] * _envelope);
                }

                if (_envelope < minEnvelope) minEnvelope = _envelope;
            }
            else
            {
                for (int ch = 0; ch < _channels; ch++)
                {
                    buffer[baseIndex + ch] = SoftClip(buffer[baseIndex + ch]);
                }
            }

            float outPeak = 0f;
            for (int ch = 0; ch < _channels; ch++)
            {
                float magnitude = Math.Abs(buffer[baseIndex + ch]);
                if (magnitude > outPeak) outPeak = magnitude;
            }
            if (outPeak > blockPeak) blockPeak = outPeak;
        }

        if (blockPeak > _peakHold) _peakHold = blockPeak;
        _reductionHold = LimiterEnabled ? minEnvelope : 1f;

        return read;
    }

    /// <summary>Rounds off anything the envelope follower could not catch, instead of squaring it off.</summary>
    private static float SoftClip(float x)
    {
        float magnitude = Math.Abs(x);
        if (magnitude <= SoftKnee) return x;

        const float range = 1f - SoftKnee;
        float over = (magnitude - SoftKnee) / range;
        float shaped = SoftKnee + range * (float)Math.Tanh(over);
        return x < 0 ? -shaped : shaped;
    }

    private static float CoefficientFor(double milliseconds, int sampleRate)
    {
        if (milliseconds <= 0) return 1f;
        double samples = milliseconds * 0.001 * sampleRate;
        return (float)(1.0 - Math.Exp(-1.0 / Math.Max(samples, 1.0)));
    }
}
