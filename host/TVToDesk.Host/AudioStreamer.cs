using System.Buffers.Binary;
using System.Net.Sockets;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;

namespace TVToDesk.Host;

/// <summary>
/// Captures the Windows render endpoint via WASAPI loopback, converts it to
/// 48 kHz / 16-bit / stereo PCM and streams 20 ms frames to the TV.
/// </summary>
internal static class AudioStreamer
{
    public const int SampleRate = 48000;
    public const int Channels = 2;
    public const int Bits = 16;
    public const int BytesPerSecond = SampleRate * Channels * (Bits / 8); // 192000
    public const int ChunkBytes = BytesPerSecond / 50; // 20 ms = 3840 bytes

    public static bool HasRenderDevice()
    {
        try
        {
            using var capture = new WasapiLoopbackCapture();
            return capture.WaveFormat != null && capture.WaveFormat.Channels > 0 && capture.WaveFormat.SampleRate > 0;
        }
        catch
        {
            return false;
        }
    }

    public static void StreamLoop(TcpClient client, CancellationToken ct, Func<bool> isClosed)
    {
        WasapiLoopbackCapture? capture = null;
        try
        {
            capture = new WasapiLoopbackCapture();
            WaveFormat sourceFormat = capture.WaveFormat;
            Log.Info($"音频: 系统回环格式 {sourceFormat.SampleRate} Hz / {sourceFormat.Channels} ch / {sourceFormat.BitsPerSample} bit / {sourceFormat.Encoding}");

            var buffered = new BufferedWaveProvider(sourceFormat)
            {
                BufferDuration = TimeSpan.FromMilliseconds(600),
                DiscardOnBufferOverflow = true,
                ReadFully = false,
            };
            capture.DataAvailable += (_, args) =>
            {
                if (args.BytesRecorded <= 0) return;
                try
                {
                    if (buffered.BufferedDuration < TimeSpan.FromMilliseconds(400))
                        buffered.AddSamples(args.Buffer, 0, args.BytesRecorded);
                }
                catch
                {
                    // Ignore a race with shutdown.
                }
            };
            capture.RecordingStopped += (_, args) =>
            {
                if (args.Exception != null && !ct.IsCancellationRequested && !isClosed())
                    Log.Warn("音频采集停止: " + args.Exception.Message);
            };

            ISampleProvider samples = buffered.ToSampleProvider();
            int channels = samples.WaveFormat.Channels;
            if (channels == 1) samples = new MonoToStereoSampleProvider(samples);
            else if (channels > 2) samples = new StereoDownmixSampleProvider(samples);
            if (samples.WaveFormat.SampleRate != SampleRate)
                samples = new WdlResamplingSampleProvider(samples, SampleRate);
            IWaveProvider pcm16 = new SampleToWaveProvider16(samples);

            capture.StartRecording();

            NetworkStream stream = client.GetStream();
            stream.WriteTimeout = 8000;
            byte[] pcm = new byte[ChunkBytes];
            byte[] header = new byte[4];
            Log.Info("音频: 开始推送 48 kHz / 16 bit / 立体声 PCM");
            while (!ct.IsCancellationRequested && !isClosed())
            {
                int read = pcm16.Read(pcm, 0, pcm.Length);
                if (read <= 0)
                {
                    ct.WaitHandle.WaitOne(10);
                    continue;
                }
                BinaryPrimitives.WriteInt32BigEndian(header, read);
                stream.Write(header, 0, header.Length);
                stream.Write(pcm, 0, read);
            }
        }
        finally
        {
            try { capture?.StopRecording(); } catch { /* ignore */ }
            try { capture?.Dispose(); } catch { /* ignore */ }
        }
    }
}
