using NAudio.Wave;

namespace TVToDesk.Host;

/// <summary>Downmixes 3/4/5/6/8 channel float audio to stereo using common Windows speaker layouts.</summary>
internal sealed class StereoDownmixSampleProvider : ISampleProvider
{
    private const float K = 0.70710678f;
    private readonly ISampleProvider _source;
    private readonly int _channels;
    private float[] _temp = Array.Empty<float>();

    public WaveFormat WaveFormat { get; }

    public StereoDownmixSampleProvider(ISampleProvider source)
    {
        if (source.WaveFormat.Channels <= 2) throw new ArgumentException("Source must have more than two channels", nameof(source));
        _source = source;
        _channels = source.WaveFormat.Channels;
        WaveFormat = WaveFormat.CreateIeeeFloatWaveFormat(source.WaveFormat.SampleRate, 2);
    }

    public int Read(float[] buffer, int offset, int count)
    {
        int framesWanted = count / 2;
        if (framesWanted <= 0) return 0;
        int samplesNeeded = framesWanted * _channels;
        if (_temp.Length < samplesNeeded) _temp = new float[samplesNeeded];

        int read = _source.Read(_temp, 0, samplesNeeded);
        int frames = read / _channels;
        for (int f = 0; f < frames; f++)
        {
            int i = f * _channels;
            float fl = _temp[i], fr = _temp[i + 1];
            float l, r;
            switch (_channels)
            {
                case 3: // L R C
                    l = fl + K * _temp[i + 2];
                    r = fr + K * _temp[i + 2];
                    break;
                case 4: // L R BL BR
                    l = fl + K * _temp[i + 2];
                    r = fr + K * _temp[i + 3];
                    break;
                case 5: // L R C BL BR
                    l = fl + K * _temp[i + 2] + K * _temp[i + 3];
                    r = fr + K * _temp[i + 2] + K * _temp[i + 4];
                    break;
                case 6: // L R C LFE BL BR
                    l = 0.65f * (fl + K * _temp[i + 2] + 0.5f * _temp[i + 3] + K * _temp[i + 4]);
                    r = 0.65f * (fr + K * _temp[i + 2] + 0.5f * _temp[i + 3] + K * _temp[i + 5]);
                    break;
                case 8: // L R C LFE BL BR SL SR
                    l = 0.6f * (fl + K * _temp[i + 2] + 0.5f * _temp[i + 3] + K * _temp[i + 4] + K * _temp[i + 6]);
                    r = 0.6f * (fr + K * _temp[i + 2] + 0.5f * _temp[i + 3] + K * _temp[i + 5] + K * _temp[i + 7]);
                    break;
                default:
                    l = fl;
                    r = fr;
                    break;
            }
            buffer[offset + f * 2] = Math.Clamp(l, -1f, 1f);
            buffer[offset + f * 2 + 1] = Math.Clamp(r, -1f, 1f);
        }
        return frames * 2;
    }
}
