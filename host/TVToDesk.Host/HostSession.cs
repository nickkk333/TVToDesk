using System.Buffers.Binary;
using System.Diagnostics;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace TVToDesk.Host;

/// <summary>One authenticated TV control session and its optional video/audio streams.</summary>
internal sealed class HostSession
{
    private readonly HostServer _server;
    private readonly string _peer;
    private readonly TcpClient _controlClient;
    private readonly StreamReader _controlReader;
    private readonly StreamWriter _controlWriter;
    private readonly CancellationTokenSource _sessionCts = new();
    private readonly object _controlWriteGate = new();
    private readonly object _videoGate = new();
    private readonly object _audioGate = new();
    private readonly ScreenCapture _capture = new();
    private readonly InputInjector _input = new();

    private TcpClient? _videoClient;
    private TcpClient? _audioClient;
    private CancellationTokenSource? _videoCts;
    private CancellationTokenSource? _audioCts;
    private Thread? _videoThread;
    private Thread? _audioThread;
    private volatile VideoSettings _video;
    private readonly bool _drawCursor;
    private int _disposed;
    private long _lastCaptureErrorLog;

    public string Token { get; } = Convert.ToHexString(RandomNumberGenerator.GetBytes(16)).ToLowerInvariant();
    public string ClientName { get; }
    public VideoSettings Video => _video;
    public bool IsClosed => Volatile.Read(ref _disposed) != 0;
    public int DesktopWidth => ScreenCapture.PrimaryWidth;
    public int DesktopHeight => ScreenCapture.PrimaryHeight;

    public HostSession(HostServer server, TcpClient controlClient, StreamReader reader, StreamWriter writer,
        string clientName, VideoSettings video, string peer, bool localCursor = false)
    {
        _server = server;
        _controlClient = controlClient;
        _controlReader = reader;
        _controlWriter = writer;
        ClientName = string.IsNullOrWhiteSpace(clientName) ? "Android TV" : clientName.Trim();
        if (ClientName.Length > 48) ClientName = ClientName[..48];
        _video = video;
        _peer = peer;
        _drawCursor = !localCursor;
        _controlClient.NoDelay = true;
    }

    public async Task RunAsync(CancellationToken serverToken)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(serverToken, _sessionCts.Token);
        if (!_drawCursor)
        {
            // Local-cursor sessions: the TV draws its own arrow and the cursor is not part of
            // the video, so stream the real Windows cursor position over the control channel.
            // That keeps the TV cursor in sync when a mouse connected to the PC moves.
            var cursorThread = new Thread(() => CursorLoop(linked.Token))
            {
                IsBackground = true,
                Name = "TVToDesk-Cursor",
            };
            cursorThread.Start();
        }
        try
        {
            while (!linked.IsCancellationRequested)
            {
                string? line;
                try
                {
                    line = await _controlReader.ReadLineAsync(linked.Token);
                }
                catch (OperationCanceledException) { break; }
                catch (IOException) { break; }
                catch (ObjectDisposedException) { break; }

                if (line == null) break;
                if (line.Length == 0) continue;
                if (line.Length > 131072)
                {
                    Log.Warn($"会话 {ClientName}: 控制消息过长，断开连接");
                    break;
                }
                HandleLine(line);
            }
        }
        finally
        {
            Dispose();
        }
    }

    /// <summary>Sends the host cursor position to the TV whenever it moves or changes visibility.</summary>
    private void CursorLoop(CancellationToken ct)
    {
        const double epsilon = 0.00005;
        double lastX = -1, lastY = -1;
        bool lastVisible = false;
        bool sent = false;
        while (!ct.IsCancellationRequested)
        {
            if (ScreenCapture.TryGetCursorState(out double nx, out double ny, out bool visible))
            {
                if (!sent || visible != lastVisible ||
                    Math.Abs(nx - lastX) > epsilon || Math.Abs(ny - lastY) > epsilon)
                {
                    lastX = nx;
                    lastY = ny;
                    lastVisible = visible;
                    sent = true;
                    string json = FormattableString.Invariant(
                        $"{{\"type\":\"cursor\",\"x\":{Math.Round(nx, 5):0.#####},\"y\":{Math.Round(ny, 5):0.#####},\"visible\":{(visible ? "true" : "false")}}}");
                    SendControl(json);
                }
            }
            try
            {
                if (ct.WaitHandle.WaitOne(15)) break;
            }
            catch (ObjectDisposedException)
            {
                break;
            }
        }
    }

    private void HandleLine(string line)
    {
        try
        {
            using var doc = JsonDocument.Parse(line);
            JsonElement root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return;
            switch (JsonUtil.GetString(root, "type"))
            {
                case "ping":
                    SendControl("{\"type\":\"pong\"}");
                    break;
                case "config":
                    VideoSettings next = VideoSettings.ParseHello(root, _video);
                    _video = next;
                    Log.Info($"会话 {ClientName}: 视频配置 -> {next.Width}x{next.Height} @ {next.Fps} fps, 质量 {next.Quality}");
                    SendControl(JsonSerializer.Serialize(new
                    {
                        type = "configAck",
                        video = new { width = next.Width, height = next.Height, fps = next.Fps, quality = next.Quality },
                    }, HostServer.JsonOpts));
                    break;
                case "mouse":
                    HandleMouse(root);
                    break;
                case "key":
                    HandleKey(root);
                    break;
                case "text":
                    string? text = JsonUtil.GetString(root, "text");
                    if (!string.IsNullOrEmpty(text))
                    {
                        if (text.Length > 4096) text = text[..4096];
                        _input.SendText(text);
                        Log.Info($"会话 {ClientName}: 发送文本 {text.Length} 字");
                    }
                    break;
            }
        }
        catch (JsonException)
        {
            Log.Warn($"会话 {ClientName}: 忽略无法解析的控制消息");
        }
        catch (Exception ex)
        {
            Log.Warn($"会话 {ClientName}: 处理控制消息失败: {ex.Message}");
        }
    }

    private void HandleMouse(JsonElement root)
    {
        switch (JsonUtil.GetString(root, "action"))
        {
            case "move":
                _input.MouseMoveAbsolute(JsonUtil.GetDouble(root, "x", 0), JsonUtil.GetDouble(root, "y", 0));
                break;
            case "moveRel":
                _input.MouseMoveRelative(JsonUtil.GetInt(root, "dx", 0), JsonUtil.GetInt(root, "dy", 0));
                break;
            case "button":
                _input.MouseButton(JsonUtil.GetString(root, "button") ?? "", JsonUtil.GetBool(root, "down", false));
                break;
            case "wheel":
                _input.MouseWheel(JsonUtil.GetInt(root, "delta", 0), false);
                break;
            case "hwheel":
                _input.MouseWheel(JsonUtil.GetInt(root, "delta", 0), true);
                break;
        }
    }

    private void HandleKey(JsonElement root)
    {
        string? action = JsonUtil.GetString(root, "action");
        if (action != "down" && action != "up") return;
        int vk = JsonUtil.GetInt(root, "vk", 0);
        if (vk < 1 || vk > 254) return;
        _input.Key(vk, action == "down");
    }

    private bool SendControl(string json)
    {
        lock (_controlWriteGate)
        {
            if (IsClosed) return false;
            try
            {
                _controlWriter.WriteLine(json);
                _controlWriter.Flush();
                return true;
            }
            catch
            {
                return false;
            }
        }
    }

    public void AttachVideo(TcpClient client)
    {
        try { client.NoDelay = true; } catch { /* ignore */ }
        lock (_videoGate)
        {
            if (IsClosed) { SafeClose(client); return; }
            CloseVideoLocked();
            _videoClient = client;
            _videoCts = CancellationTokenSource.CreateLinkedTokenSource(_sessionCts.Token);
            var cts = _videoCts;
            _videoThread = new Thread(() => VideoLoop(client, cts))
            {
                IsBackground = true,
                Name = "TVToDesk-Video",
            };
            _videoThread.Start();
        }
    }

    public void AttachAudio(TcpClient client)
    {
        lock (_audioGate)
        {
            if (IsClosed) { SafeClose(client); return; }
            CloseAudioLocked();
            _audioClient = client;
            _audioCts = CancellationTokenSource.CreateLinkedTokenSource(_sessionCts.Token);
            var cts = _audioCts;
            _audioThread = new Thread(() => AudioLoop(client, cts))
            {
                IsBackground = true,
                Name = "TVToDesk-Audio",
            };
            _audioThread.Start();
        }
    }

    private void CloseVideoLocked()
    {
        try { _videoCts?.Cancel(); } catch { /* ignore */ }
        _videoCts = null;
        if (_videoClient != null) SafeClose(_videoClient);
        _videoClient = null;
    }

    private void CloseAudioLocked()
    {
        try { _audioCts?.Cancel(); } catch { /* ignore */ }
        _audioCts = null;
        if (_audioClient != null) SafeClose(_audioClient);
        _audioClient = null;
    }

    private void VideoLoop(TcpClient client, CancellationTokenSource cts)
    {
        CancellationToken ct = cts.Token;
        Log.Ok($"视频流已连接: {ClientName} ({_peer})");
        long frames = 0, bytes = 0;
        double captureMs = 0;
        long statStart = Stopwatch.GetTimestamp();

        try
        {
            NetworkStream stream = client.GetStream();
            stream.WriteTimeout = 8000;
            byte[] len = new byte[4];
            while (!ct.IsCancellationRequested)
            {
                long started = Stopwatch.GetTimestamp();
                VideoSettings cfg = _video;
                byte[]? jpeg = null;
                try
                {
                    jpeg = _capture.CaptureJpeg(cfg.Width, cfg.Height, cfg.Quality, _drawCursor);
                }
                catch (Exception ex)
                {
                    LogCaptureErrorOnce(ex);
                }

                double captureElapsed = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
                captureMs += captureElapsed;
                if (jpeg is { Length: > 0 })
                {
                    BinaryPrimitives.WriteInt32BigEndian(len, jpeg.Length);
                    stream.Write(len, 0, len.Length);
                    stream.Write(jpeg, 0, jpeg.Length);
                    frames++;
                    bytes += jpeg.Length;
                }

                double targetMs = 1000.0 / Math.Max(1, cfg.Fps);
                int waitMs = (int)Math.Round(targetMs - captureElapsed);
                if (waitMs > 0)
                {
                    if (ct.WaitHandle.WaitOne(waitMs)) break;
                }

                double statSeconds = Stopwatch.GetElapsedTime(statStart).TotalSeconds;
                if (statSeconds >= 10)
                {
                    Log.Info($"视频: {frames / statSeconds:F1} fps, 平均 {bytes / Math.Max(1, frames) / 1024.0:F0} KB/帧, 截屏+编码 {captureMs / Math.Max(1, frames):F1} ms/帧, 目标 {cfg.Width}x{cfg.Height}@{cfg.Fps} fps, JPEG 质量 {cfg.Quality}");
                    frames = 0;
                    bytes = 0;
                    captureMs = 0;
                    statStart = Stopwatch.GetTimestamp();
                }
            }
        }
        catch (Exception ex) when (ex is IOException or SocketException or ObjectDisposedException or OperationCanceledException)
        {
            if (!ct.IsCancellationRequested && !IsClosed) Log.Warn("视频流中断: " + ex.Message);
        }
        catch (Exception ex)
        {
            Log.Error("视频流异常: " + ex.Message);
        }
        finally
        {
            SafeClose(client);
            cts.Dispose();
            lock (_videoGate)
            {
                if (ReferenceEquals(_videoClient, client))
                {
                    _videoClient = null;
                    _videoCts = null;
                }
            }
            if (!IsClosed) Log.Info($"视频流已断开: {ClientName}");
        }
    }

    private void AudioLoop(TcpClient client, CancellationTokenSource cts)
    {
        CancellationToken ct = cts.Token;
        Log.Ok($"音频流已连接: {ClientName} ({_peer})");
        try
        {
            AudioStreamer.StreamLoop(client, ct, () => IsClosed);
        }
        catch (Exception ex) when (ex is IOException or SocketException or ObjectDisposedException or OperationCanceledException)
        {
            if (!ct.IsCancellationRequested && !IsClosed) Log.Warn("音频流中断: " + ex.Message);
        }
        catch (Exception ex)
        {
            Log.Error("音频流不可用: " + ex.Message);
        }
        finally
        {
            SafeClose(client);
            cts.Dispose();
            lock (_audioGate)
            {
                if (ReferenceEquals(_audioClient, client))
                {
                    _audioClient = null;
                    _audioCts = null;
                }
            }
            if (!IsClosed) Log.Info($"音频流已断开: {ClientName}");
        }
    }

    private void LogCaptureErrorOnce(Exception ex)
    {
        long now = Environment.TickCount64;
        long last = Interlocked.Read(ref _lastCaptureErrorLog);
        if (now - last < 5000) return;
        if (Interlocked.CompareExchange(ref _lastCaptureErrorLog, now, last) == last)
            Log.Warn("截屏失败: " + ex.Message);
    }

    private static void SafeClose(TcpClient client)
    {
        try { client.Close(); } catch { /* ignore */ }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        Log.Info($"会话结束: {ClientName}");
        try { _sessionCts.Cancel(); } catch { /* ignore */ }
        lock (_videoGate) CloseVideoLocked();
        lock (_audioGate) CloseAudioLocked();
        try { _input.ReleaseAll(); } catch { /* ignore */ }
        try { _capture.Dispose(); } catch { /* ignore */ }
        SafeClose(_controlClient);
        try { _sessionCts.Dispose(); } catch { /* ignore */ }
    }
}
