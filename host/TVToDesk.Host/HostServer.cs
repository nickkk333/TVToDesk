using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace TVToDesk.Host;

/// <summary>UDP discovery responder, TCP control/video/audio listeners and single-session ownership.</summary>
internal sealed class HostServer : IDisposable
{
    public const string Version = "1.0.0";
    public const string DiscoverMagic = "TVTODESK_DISCOVER_V1";
    public const string HostMagic = "TVTODESK_HOST_V1";
    public const string VideoHandshake = "TVTODESK_VIDEO_V1";
    public const string AudioHandshake = "TVTODESK_AUDIO_V1";

    public static readonly JsonSerializerOptions JsonOpts = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    private sealed class PinFailState
    {
        public int Count;
        public DateTime BlockedUntilUtc;
    }

    public HostConfig Config { get; }
    public bool AudioAvailable { get; }

    private readonly CancellationTokenSource _cts = new();
    private readonly object _sessionGate = new();
    private readonly object _stopGate = new();
    private readonly List<Task> _tasks = new();
    private readonly ConcurrentDictionary<string, PinFailState> _pinFails = new();
    private UdpClient? _discovery;
    private TcpListener? _controlListener;
    private TcpListener? _videoListener;
    private TcpListener? _audioListener;
    private HostSession? _activeSession;
    private bool _stopped;

    public HostServer(HostConfig config)
    {
        Config = config;
        AudioAvailable = config.AudioEnabled && AudioStreamer.HasRenderDevice();
    }

    public HostSession? GetActiveSession()
    {
        lock (_sessionGate) return _activeSession;
    }

    public void Start()
    {
        CancellationToken ct = _cts.Token;
        try
        {
            _discovery = new UdpClient(new IPEndPoint(IPAddress.Any, Config.DiscoveryPort)) { EnableBroadcast = false };
            _controlListener = new TcpListener(IPAddress.Any, Config.ControlPort);
            _videoListener = new TcpListener(IPAddress.Any, Config.VideoPort);
            _audioListener = new TcpListener(IPAddress.Any, Config.AudioPort);
            _controlListener.Start(32);
            _videoListener.Start(32);
            _audioListener.Start(32);
        }
        catch
        {
            Stop();
            throw;
        }

        _tasks.Add(Task.Run(() => DiscoveryLoopAsync(ct), CancellationToken.None));
        _tasks.Add(Task.Run(() => AcceptLoopAsync(_controlListener, HandleControlClientAsync, "控制", ct), CancellationToken.None));
        _tasks.Add(Task.Run(() => AcceptLoopAsync(_videoListener, client => HandleMediaClientAsync(client, true), "视频", ct), CancellationToken.None));
        _tasks.Add(Task.Run(() => AcceptLoopAsync(_audioListener, client => HandleMediaClientAsync(client, false), "音频", ct), CancellationToken.None));
    }

    private async Task AcceptLoopAsync(TcpListener listener, Func<TcpClient, Task> handler, string name, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            TcpClient client;
            try
            {
                client = await listener.AcceptTcpClientAsync(ct);
            }
            catch (OperationCanceledException) { break; }
            catch (ObjectDisposedException) { break; }
            catch (SocketException) when (ct.IsCancellationRequested) { break; }
            catch (Exception ex)
            {
                Log.Error($"{name}监听异常: {ex.Message}");
                try { await Task.Delay(200, ct); } catch (OperationCanceledException) { break; }
                continue;
            }
            _ = Task.Run(() => handler(client), CancellationToken.None);
        }
    }

    private async Task DiscoveryLoopAsync(CancellationToken ct)
    {
        byte[]? response = null;
        while (!ct.IsCancellationRequested)
        {
            try
            {
                UdpReceiveResult result = await _discovery!.ReceiveAsync().WaitAsync(ct);
                if (result.Buffer.Length == 0 || result.Buffer.Length > 256) continue;
                string text = Encoding.UTF8.GetString(result.Buffer).Trim();
                if (text != DiscoverMagic) continue;
                response ??= Encoding.UTF8.GetBytes(BuildDiscoveryJson());
                await _discovery.SendAsync(response, response.Length, result.RemoteEndPoint);
            }
            catch (OperationCanceledException) { break; }
            catch (ObjectDisposedException) { break; }
            catch (SocketException) when (ct.IsCancellationRequested) { break; }
            catch (Exception ex)
            {
                if (ct.IsCancellationRequested) break;
                Log.Warn("发现服务异常: " + ex.Message);
                try { await Task.Delay(300, ct); } catch (OperationCanceledException) { break; }
            }
        }
    }

    private string BuildDiscoveryJson()
    {
        HostSession? active;
        lock (_sessionGate) active = _activeSession;
        var payload = new
        {
            magic = HostMagic,
            protocol = 1,
            version = Version,
            name = Config.Name,
            id = Config.Id,
            controlPort = Config.ControlPort,
            videoPort = Config.VideoPort,
            audioPort = Config.AudioPort,
            pinRequired = Config.EffectivePinRequired,
            busy = active != null,
            audioAvailable = AudioAvailable,
            screenWidth = ScreenCapture.PrimaryWidth,
            screenHeight = ScreenCapture.PrimaryHeight,
        };
        return JsonSerializer.Serialize(payload, JsonOpts);
    }

    private async Task HandleControlClientAsync(TcpClient client)
    {
        HostSession? session = null;
        bool transferred = false;
        string peer = "?";
        CancellationToken ct = _cts.Token;
        try
        {
            peer = (client.Client.RemoteEndPoint as IPEndPoint)?.Address.ToString() ?? "?";
            client.NoDelay = true;
            NetworkStream stream = client.GetStream();
            var reader = new StreamReader(stream, new UTF8Encoding(false), false, 8192, leaveOpen: true);
            var writer = new StreamWriter(stream, new UTF8Encoding(false), 8192, leaveOpen: true) { NewLine = "\n", AutoFlush = false };

            string? helloLine = await ReadLineWithTimeoutAsync(reader, 8000, ct);
            if (helloLine == null) return;
            if (helloLine.Length > 65536)
            {
                await SendErrorAsync(writer, "BAD_REQUEST", "握手消息过长", ct);
                return;
            }

            JsonDocument doc;
            try { doc = JsonDocument.Parse(helloLine); }
            catch (JsonException)
            {
                await SendErrorAsync(writer, "BAD_REQUEST", "握手消息格式错误", ct);
                return;
            }

            string clientName, pin;
            VideoSettings video;
            bool localCursor;
            using (doc)
            {
                JsonElement root = doc.RootElement;
                if (JsonUtil.GetString(root, "type") != "hello")
                {
                    await SendErrorAsync(writer, "BAD_REQUEST", "第一条消息必须是 hello", ct);
                    return;
                }
                clientName = JsonUtil.GetString(root, "name") ?? "Android TV";
                pin = JsonUtil.GetString(root, "pin") ?? "";
                video = VideoSettings.ParseHello(root, VideoSettings.FromConfig(Config));
                // Newer clients draw the pointer locally at input rate and ask the host not
                // to bake a (15-24 fps) cursor into the video frames.
                localCursor = JsonUtil.GetBool(root, "localCursor", false);
            }

            if (CheckPinThrottle(peer, out int retryAfter))
            {
                Log.Warn($"拒绝来自 {peer} 的连接: 配对码错误次数过多，还需等待 {retryAfter} 秒");
                await SendErrorAsync(writer, "TOO_MANY_ATTEMPTS", $"配对码错误次数过多，请 {retryAfter} 秒后再试", ct);
                return;
            }

            if (Config.EffectivePinRequired && !VerifyPin(pin))
            {
                RegisterPinFailure(peer);
                Log.Warn($"来自 {peer} 的连接配对码错误");
                await SendErrorAsync(writer, "BAD_PIN", "配对码错误，请查看电脑端 TVToDesk Host 显示的配对码", ct);
                return;
            }
            _pinFails.TryRemove(peer, out _);

            lock (_sessionGate)
            {
                if (_activeSession == null)
                {
                    session = new HostSession(this, client, reader, writer, clientName, video, peer, localCursor);
                    _activeSession = session;
                }
            }

            if (session == null)
            {
                Log.Warn($"拒绝来自 {peer} 的连接: 电脑正在被 {GetActiveSession()?.ClientName ?? "其他设备"} 控制");
                await SendErrorAsync(writer, "BUSY", "电脑正被其他设备控制，请稍后再试", ct);
                return;
            }

            string welcome = BuildWelcomeJson(session);
            await writer.WriteLineAsync(welcome.AsMemory(), ct);
            await writer.FlushAsync(ct);
            transferred = true;
            Log.Ok($"会话开始: {session.ClientName} 来自 {peer} ({video.Width}x{video.Height}@{video.Fps}, q{video.Quality}{(localCursor ? ", 本地指针" : "")})");
            await session.RunAsync(ct);
        }
        catch (OperationCanceledException) { /* server stopping */ }
        catch (IOException) { /* client went away during handshake */ }
        catch (SocketException) { /* client went away during handshake */ }
        catch (ObjectDisposedException) { /* shutting down */ }
        catch (Exception ex)
        {
            Log.Error($"处理控制连接失败: {ex.Message}");
        }
        finally
        {
            if (!transferred)
            {
                try { session?.Dispose(); } catch { /* ignore */ }
                try { client.Close(); } catch { /* ignore */ }
            }
            if (session != null)
            {
                lock (_sessionGate)
                {
                    if (ReferenceEquals(_activeSession, session)) _activeSession = null;
                }
                session.Dispose();
            }
        }
    }

    private string BuildWelcomeJson(HostSession session)
    {
        var payload = new
        {
            type = "welcome",
            protocol = 1,
            session = session.Token,
            name = Config.Name,
            id = Config.Id,
            hostName = Config.Name,
            screenWidth = session.DesktopWidth,
            screenHeight = session.DesktopHeight,
            videoPort = Config.VideoPort,
            audioPort = Config.AudioPort,
            audioAvailable = AudioAvailable,
            audioSampleRate = AudioStreamer.SampleRate,
            audioChannels = AudioStreamer.Channels,
            audioBits = AudioStreamer.Bits,
            video = new
            {
                width = session.Video.Width,
                height = session.Video.Height,
                fps = session.Video.Fps,
                quality = session.Video.Quality,
            },
        };
        return JsonSerializer.Serialize(payload, JsonOpts);
    }

    private async Task HandleMediaClientAsync(TcpClient client, bool isVideo)
    {
        string kind = isVideo ? "视频" : "音频";
        try
        {
            if (isVideo) client.NoDelay = true;
            string? line = ReadHandshakeLine(client, 8000);
            string prefix = isVideo ? VideoHandshake : AudioHandshake;
            string[] parts = (line ?? "").Split(' ', 2, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            HostSession? session = GetActiveSession();
            if (parts.Length != 2 || parts[0] != prefix)
            {
                Log.Warn($"拒绝无效的{kind}握手");
                client.Close();
                return;
            }
            if (session == null || !CryptographicOperations.FixedTimeEquals(
                    Encoding.UTF8.GetBytes(parts[1]), Encoding.UTF8.GetBytes(session.Token)))
            {
                Log.Warn($"拒绝{kind}连接: 会话令牌不匹配或会话已结束");
                client.Close();
                return;
            }
            if (isVideo) session.AttachVideo(client);
            else session.AttachAudio(client);
        }
        catch (Exception ex)
        {
            if (!_cts.IsCancellationRequested) Log.Warn($"处理{kind}连接失败: {ex.Message}");
            try { client.Close(); } catch { /* ignore */ }
        }
        await Task.CompletedTask;
    }

    private static string? ReadHandshakeLine(TcpClient client, int timeoutMs)
    {
        try
        {
            client.ReceiveTimeout = timeoutMs;
            NetworkStream stream = client.GetStream();
            var bytes = new List<byte>(64);
            var one = new byte[1];
            while (bytes.Count < 512)
            {
                int n = stream.Read(one, 0, 1);
                if (n <= 0) return null;
                if (one[0] == (byte)'\n') return Encoding.UTF8.GetString(bytes.ToArray()).TrimEnd('\r');
                bytes.Add(one[0]);
            }
            return null;
        }
        catch
        {
            return null;
        }
    }

    private static async Task<string?> ReadLineWithTimeoutAsync(StreamReader reader, int timeoutMs, CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(timeoutMs);
        try
        {
            return await reader.ReadLineAsync(timeout.Token);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return null;
        }
    }

    private static async Task SendErrorAsync(StreamWriter writer, string code, string message, CancellationToken ct)
    {
        string json = JsonSerializer.Serialize(new { type = "error", code, message }, JsonOpts);
        try
        {
            await writer.WriteLineAsync(json.AsMemory(), ct);
            await writer.FlushAsync(ct);
        }
        catch { /* client may already be gone */ }
    }

    private bool VerifyPin(string provided)
    {
        byte[] expected = Encoding.UTF8.GetBytes(Config.Pin);
        byte[] actual = Encoding.UTF8.GetBytes(provided ?? "");
        return CryptographicOperations.FixedTimeEquals(expected, actual);
    }

    private bool CheckPinThrottle(string peer, out int retryAfterSeconds)
    {
        retryAfterSeconds = 0;
        if (!_pinFails.TryGetValue(peer, out PinFailState? state)) return false;
        lock (state)
        {
            DateTime now = DateTime.UtcNow;
            if (state.BlockedUntilUtc > now)
            {
                retryAfterSeconds = Math.Max(1, (int)Math.Ceiling((state.BlockedUntilUtc - now).TotalSeconds));
                return true;
            }
            return false;
        }
    }

    private void RegisterPinFailure(string peer)
    {
        PinFailState state = _pinFails.GetOrAdd(peer, _ => new PinFailState());
        lock (state)
        {
            if (DateTime.UtcNow < state.BlockedUntilUtc) return;
            state.Count++;
            if (state.Count >= 5)
            {
                state.Count = 0;
                state.BlockedUntilUtc = DateTime.UtcNow.AddSeconds(30);
            }
        }
    }

    public void Stop()
    {
        lock (_stopGate)
        {
            if (_stopped) return;
            _stopped = true;
        }
        try { _cts.Cancel(); } catch { /* ignore */ }
        try { _discovery?.Close(); } catch { /* ignore */ }
        try { _controlListener?.Stop(); } catch { /* ignore */ }
        try { _videoListener?.Stop(); } catch { /* ignore */ }
        try { _audioListener?.Stop(); } catch { /* ignore */ }
        HostSession? session;
        lock (_sessionGate)
        {
            session = _activeSession;
            _activeSession = null;
        }
        try { session?.Dispose(); } catch { /* ignore */ }
        try { Task.WaitAll(_tasks.ToArray(), 1500); } catch { /* ignore */ }
    }

    public void Dispose()
    {
        Stop();
        _cts.Dispose();
    }
}
