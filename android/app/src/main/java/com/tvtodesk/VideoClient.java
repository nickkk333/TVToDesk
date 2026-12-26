package com.tvtodesk;

import android.util.Log;

import java.io.BufferedInputStream;
import java.io.DataInputStream;
import java.io.EOFException;
import java.io.IOException;
import java.io.OutputStream;
import java.net.InetSocketAddress;
import java.net.Socket;
import java.nio.charset.StandardCharsets;

/**
 * TCP MJPEG stream client. Sends the session-token handshake, then reads
 * length-prefixed JPEG frames and forwards them to a {@link FrameSink}.
 * Reconnects automatically when the connection drops while the session is alive.
 */
public final class VideoClient {
    private static final String TAG = "TVToDesk.Video";
    private static final int MAX_FRAME_BYTES = 16 * 1024 * 1024;

    public interface FrameSink {
        void submitFrame(byte[] jpeg);
    }

    public interface Listener {
        void onVideoReconnecting(int attempt);
        void onVideoConnected();
    }

    private final String ip;
    private final int port;
    private final String token;
    private final FrameSink sink;
    private final Listener listener;
    private volatile boolean closed;
    private Thread thread;
    private volatile Socket socket;

    public VideoClient(String ip, int port, String token, FrameSink sink, Listener listener) {
        this.ip = ip;
        this.port = port;
        this.token = token;
        this.sink = sink;
        this.listener = listener;
    }

    public void start() {
        thread = new Thread(this::run, "TVToDesk-VideoStream");
        thread.setDaemon(true);
        thread.start();
    }

    public void close() {
        closed = true;
        UiUtils.closeQuietly(socket);
        Thread t = thread;
        if (t != null && t != Thread.currentThread()) {
            try { t.join(500); } catch (InterruptedException ignored) { }
        }
        thread = null;
    }

    private void run() {
        int attempt = 0;
        while (!closed) {
            try {
                Socket s = new Socket();
                socket = s;
                s.connect(new InetSocketAddress(ip, port), 4000);
                s.setTcpNoDelay(true);
                s.setSoTimeout(12000);
                OutputStream os = s.getOutputStream();
                os.write(("TVTODESK_VIDEO_V1 " + token + "\n").getBytes(StandardCharsets.UTF_8));
                os.flush();

                DataInputStream dis = new DataInputStream(new BufferedInputStream(s.getInputStream(), 256 * 1024));
                byte[] header = new byte[4];
                boolean first = true;
                while (!closed) {
                    try {
                        dis.readFully(header);
                    } catch (EOFException eof) {
                        break;
                    }
                    int len = ((header[0] & 0xFF) << 24) | ((header[1] & 0xFF) << 16)
                            | ((header[2] & 0xFF) << 8) | (header[3] & 0xFF);
                    if (len <= 0 || len > MAX_FRAME_BYTES) {
                        throw new IOException("invalid video frame length " + len);
                    }
                    byte[] frame = new byte[len];
                    dis.readFully(frame);
                    if (closed) break;
                    if (first) {
                        first = false;
                        attempt = 0;
                        Listener l = listener;
                        if (l != null) UiUtils.post(l::onVideoConnected);
                    }
                    sink.submitFrame(frame);
                }
            } catch (Exception e) {
                if (!closed) Log.w(TAG, "video stream lost: " + e.getMessage());
            } finally {
                UiUtils.closeQuietly(socket);
                socket = null;
            }
            if (closed) break;
            attempt++;
            Listener l = listener;
            if (l != null) {
                final int a = attempt;
                UiUtils.post(() -> l.onVideoReconnecting(a));
            }
            try { Thread.sleep(1000); } catch (InterruptedException e) { break; }
        }
    }
}
