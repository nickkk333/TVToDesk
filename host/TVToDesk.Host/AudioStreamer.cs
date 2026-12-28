using System.Buffers.Binary;
using System.Net.Sockets;
using NAudio.CoreAudioApi;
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

    private static readonly object SpeakerMuteGate = new();
    private static readonly List<(MMDevice Device, bool OriginalMute, string Name)> MutedSpeakers = new();
    private static int speakerMuteRefCount;
    private static bool exitHookInstalled;

    // Endpoint names that identify output devices which must NOT be muted while watching on TV.
    private static readonly string[] NonBuiltInKeywords =
    {
        "bluetooth", "蓝牙", "hands-free", "handsfree", "a2dp", "headset", "headphone",
        "earbud", "airpods", "freebuds", "buds", "耳机", "耳麦", "usb", "hdmi", "display",
        "nvidia", "amd", "ati ", "virtual", "vb-audio", "voicemeeter", "cable", "steam",
        "valve", "spdif", "optical", "digital", "光纤", "同轴", "wireless", "无线", "2.4g",
        "dac", "monitor", "显示器",
    };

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

    /// <summary>
    /// Temporarily mutes the PC's built-in speakers while the TV is playing the PC's audio, so
    /// the sound is heard only on the TV. Bluetooth headsets/speakers, HDMI/DisplayPort audio,
    /// USB outputs and virtual devices are left untouched. Restored by <see cref="UnmuteBuiltInSpeakers"/>.
    /// Reference-counted so overlapping/reconnecting audio streams keep the speakers muted until
    /// the last stream ends.
    /// </summary>
    public static void MuteBuiltInSpeakers()
    {
        lock (SpeakerMuteGate)
        {
            speakerMuteRefCount++;
            if (speakerMuteRefCount > 1) return;
            if (!exitHookInstalled)
            {
                exitHookInstalled = true;
                try { AppDomain.CurrentDomain.ProcessExit += (_, _) => RestoreBuiltInSpeakers(); } catch { /* ignore */ }
            }
            try
            {
                using var enumerator = new MMDeviceEnumerator();
                foreach (MMDevice device in enumerator.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active))
                {
                    bool keep = false;
                    try
                    {
                        if (!IsBuiltInSpeaker(device)) continue;
                        bool wasMuted = device.AudioEndpointVolume.Mute;
                        MutedSpeakers.Add((device, wasMuted, device.FriendlyName));
                        keep = true;
                        if (!wasMuted)
                        {
                            device.AudioEndpointVolume.Mute = true;
                            Log.Info($"音频: 已临时静音内置扬声器 [{device.FriendlyName}]（关闭电视声音后恢复）");
                        }
                    }
                    catch (Exception ex)
                    {
                        Log.Warn("静音内置扬声器失败: " + ex.Message);
                    }
                    finally
                    {
                        if (!keep) device.Dispose();
                    }
                }
            }
            catch (Exception ex)
            {
                Log.Warn("枚举音频输出设备失败: " + ex.Message);
            }
        }
    }

    /// <summary>Restores the built-in speakers' original mute state once no TV audio stream uses them.</summary>
    public static void UnmuteBuiltInSpeakers()
    {
        lock (SpeakerMuteGate)
        {
            if (speakerMuteRefCount == 0) return;
            speakerMuteRefCount--;
            if (speakerMuteRefCount > 0) return;
            RestoreBuiltInSpeakers();
        }
    }

    private static void RestoreBuiltInSpeakers()
    {
        try
        {
            foreach ((MMDevice device, bool originalMute, string name) in MutedSpeakers)
            {
                try
                {
                    if (device.AudioEndpointVolume.Mute != originalMute)
                    {
                        device.AudioEndpointVolume.Mute = originalMute;
                        Log.Info($"音频: 已恢复内置扬声器 [{name}] 静音状态={originalMute}");
                    }
                }
                catch (Exception ex)
                {
                    Log.Warn("恢复内置扬声器失败: " + ex.Message);
                }
                finally
                {
                    try { device.Dispose(); } catch { /* ignore */ }
                }
            }
        }
        finally
        {
            MutedSpeakers.Clear();
        }
    }

    private static bool IsBuiltInSpeaker(MMDevice device)
    {
        string text = (device.FriendlyName + " " + SafePropertyText(device, PropertyKeys.PKEY_DeviceInterface_FriendlyName)
                       + " " + SafePropertyText(device, PropertyKeys.PKEY_Device_DeviceDesc)).ToLowerInvariant();
        foreach (string keyword in NonBuiltInKeywords)
        {
            if (text.Contains(keyword, StringComparison.Ordinal)) return false;
        }
        try
        {
            object? formFactor = device.Properties[PropertyKeys.PKEY_AudioEndpoint_FormFactor].Value;
            if (formFactor is uint u) return u == 1; // 1 = Speakers (internal); HDMI=9, SPDIF=8, Headphones=3 ...
            if (formFactor is int i) return i == 1;
        }
        catch
        {
            // Fall through to the name check when the property is unavailable.
        }
        return text.Contains("speaker") || text.Contains("扬声器");
    }

    private static string SafePropertyText(MMDevice device, PropertyKey key)
    {
        try
        {
            return device.Properties[key].Value?.ToString() ?? "";
        }
        catch
        {
            return "";
        }
    }

    public static void StreamLoop(TcpClient client, CancellationToken ct, Func<bool> isClosed)
    {
        WasapiLoopbackCapture? capture = null;
        MuteBuiltInSpeakers();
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
            try { UnmuteBuiltInSpeakers(); } catch { /* ignore */ }
        }
    }
}
