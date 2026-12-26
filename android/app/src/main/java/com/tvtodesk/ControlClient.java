package com.tvtodesk;

import android.os.Handler;
import android.os.Looper;
import android.os.SystemClock;
import android.util.Log;

import org.json.JSONException;
import org.json.JSONObject;

import java.io.BufferedInputStream;
import java.io.ByteArrayOutputStream;
import java.io.IOException;
import java.io.InputStream;
import java.io.OutputStream;
import java.net.InetSocketAddress;
import java.net.Socket;
import java.net.SocketTimeoutException;
import java.nio.charset.StandardCharsets;
import java.util.ArrayDeque;
import java.util.concurrent.atomic.AtomicBoolean;

/**
 * TCP control channel (newline-delimited JSON).
 * Handshake is done synchronously on a worker thread via {@link #connectAndHello};
 * after that a reader thread and a writer thread manage the connection.
 */
public final class ControlClient {
    private static final String TAG = "TVToDesk.Control";
    private static final int CONNECT_TIMEOUT_MS = 4000;
    private static final int HELLO_TIMEOUT_MS = 6000;
    private static final int READ_TIMEOUT_MS = 15000;
    /** Heartbeat interval. Sent on a timer, independent of queued mouse/key traffic. */
    private static final long HEARTBEAT_INTERVAL_MS = 4000;
    /** Hard cap on queued messages; beyond it droppable moves are discarded. */
    private static final int MAX_QUEUE_DEPTH = 256;
    private static final byte[] PING_LINE = "{\"type\":\"ping\"}\n".getBytes(StandardCharsets.UTF_8);

    public interface Callback {
        /** Delivered on the main thread once the host accepted the session. */
        void onWelcome(WelcomeInfo welcome);

        /** Delivered on the main thread when the handshake fails with an error reply. */
        void onError(String code, String message);

        /** Delivered on the main thread when an established session drops unexpectedly. */
        void onClosed(String reason);

        /**
         * Delivered on the main thread when the host reports its real cursor position
         * (normalized 0..1 on the primary screen) and whether the cursor is visible.
         */
        void onCursor(boolean visible, double nx, double ny);
    }

    /** One queued line; {@code droppable} marks high-frequency pointer moves. */
    private static final class Outgoing {
        final String json;
        final boolean droppable;

        Outgoing(String json, boolean droppable) {
            this.json = json;
            this.droppable = droppable;
        }
    }

    private final Handler main = new Handler(Looper.getMainLooper());
    private final Callback callback;
    private final Object queueLock = new Object();
    private final ArrayDeque<Outgoing> queue = new ArrayDeque<>();
    private final AtomicBoolean closed = new AtomicBoolean(false);

    private volatile Socket socket;
    private volatile OutputStream out;
    private volatile InputStream in;
    private volatile WelcomeInfo welcome;
    private Thread readerThread;
    private Thread writerThread;
    private volatile long nextPingElapsed;
    private volatile long lastRecvElapsed;
    private volatile boolean established;

    public ControlClient(Callback callback) {
        this.callback = callback;
    }

    public WelcomeInfo getWelcome() {
        return welcome;
    }

    public boolean isConnected() {
        return established && !closed.get();
    }

    /**
     * Performs TCP connect + hello/welcome on the calling (worker) thread.
     * Returns the welcome info, or null if an error callback was invoked instead.
     */
    public WelcomeInfo connectAndHello(DeviceInfo device, String deviceName, String pin, QualityProfiles quality) {
        Socket s = new Socket();
        try {
            s.connect(new InetSocketAddress(device.ip, device.controlPort), CONNECT_TIMEOUT_MS);
            s.setTcpNoDelay(true);
            s.setSoTimeout(HELLO_TIMEOUT_MS);
            InputStream is = new BufferedInputStream(s.getInputStream(), 8192);
            OutputStream os = s.getOutputStream();

            JSONObject video = new JSONObject();
            video.put("width", quality.width);
            video.put("height", quality.height);
            video.put("fps", quality.fps);
            video.put("quality", quality.quality);
            JSONObject hello = new JSONObject();
            hello.put("type", "hello");
            hello.put("version", 1);
            hello.put("name", deviceName);
            hello.put("pin", pin == null ? "" : pin);
            hello.put("video", video);
            // The TV draws the mouse pointer locally (at input rate) and asks the host
            // not to bake a low-frame-rate cursor into the video frames.
            hello.put("localCursor", true);
            byte[] helloBytes = (hello.toString() + "\n").getBytes(StandardCharsets.UTF_8);
            os.write(helloBytes);
            os.flush();

            String line = readLine(is);
            if (line == null) {
                UiUtils.post(() -> callback.onError("CLOSED", "连接被电脑端关闭"));
                s.close();
                return null;
            }
            JSONObject reply = new JSONObject(line);
            String type = reply.optString("type");
            if ("welcome".equals(type)) {
                WelcomeInfo w = WelcomeInfo.fromJson(reply);
                this.socket = s;
                this.in = is;
                this.out = os;
                this.welcome = w;
                s.setSoTimeout(READ_TIMEOUT_MS);
                established = true;
                long now = SystemClock.elapsedRealtime();
                lastRecvElapsed = now;
                nextPingElapsed = now + HEARTBEAT_INTERVAL_MS;
                startThreads();
                UiUtils.post(() -> { if (!closed.get()) callback.onWelcome(w); });
                return w;
            }
            String code = reply.optString("code", "ERROR");
            String message = reply.optString("message", "连接失败");
            UiUtils.post(() -> callback.onError(code, message));
            s.close();
            return null;
        } catch (SocketTimeoutException e) {
            UiUtils.post(() -> callback.onError("TIMEOUT", "连接电脑超时，请检查 IP、端口与防火墙"));
            UiUtils.closeQuietly(s);
            return null;
        } catch (IOException e) {
            UiUtils.post(() -> callback.onError("NETWORK", "无法连接电脑: " + e.getMessage()));
            UiUtils.closeQuietly(s);
            return null;
        } catch (JSONException e) {
            UiUtils.post(() -> callback.onError("BAD_REPLY", "电脑端回复格式错误"));
            UiUtils.closeQuietly(s);
            return null;
        }
    }

    private void startThreads() {
        readerThread = new Thread(this::readLoop, "TVToDesk-ControlReader");
        readerThread.setDaemon(true);
        writerThread = new Thread(this::writeLoop, "TVToDesk-ControlWriter");
        writerThread.setDaemon(true);
        readerThread.start();
        writerThread.start();
    }

    private void readLoop() {
        String reason = "与电脑的连接已断开";
        try {
            while (!closed.get()) {
                String line = readLine(in);
                if (line == null) {
                    reason = "电脑端已关闭连接";
                    break;
                }
                if (line.isEmpty()) continue;
                lastRecvElapsed = SystemClock.elapsedRealtime();
                try {
                    JSONObject o = new JSONObject(line);
                    String type = o.optString("type");
                    if ("error".equals(type)) {
                        reason = o.optString("message", "电脑端返回错误");
                    } else if ("cursor".equals(type)) {
                        final double nx = o.optDouble("x", Double.NaN);
                        final double ny = o.optDouble("y", Double.NaN);
                        final boolean visible = o.optBoolean("visible", true);
                        if (!Double.isNaN(nx) && !Double.isNaN(ny)) {
                            main.post(() -> { if (!closed.get()) callback.onCursor(visible, nx, ny); });
                        }
                    }
                } catch (JSONException ignored) {
                    // Unknown lines are tolerated.
                }
            }
        } catch (SocketTimeoutException e) {
            long silentMs = SystemClock.elapsedRealtime() - lastRecvElapsed;
            reason = "连接超时（" + Math.max(1, silentMs / 1000) + " 秒未收到电脑响应）";
        } catch (IOException e) {
            if (!closed.get()) reason = "与电脑的连接中断";
        } finally {
            boolean unexpected = !closed.get();
            if (unexpected) Log.i(TAG, "control closed: " + reason);
            closeInternal();
            if (unexpected) {
                final String r = reason;
                main.post(() -> callback.onClosed(r));
            }
        }
    }

    private void writeLoop() {
        // The heartbeat runs on its own clock. Sending it only when the outgoing queue
        // happened to be empty was the cause of "connected then dropped after ~15 s
        // while moving the mouse": continuous mouse-move traffic starved the ping,
        // the host had nothing to reply to, and the 15 s read timeout closed the session.
        //
        // Everything ready at once is written in a single batch (one write + flush), and
        // consecutive pointer moves were already coalesced by sendDroppable(), so a fast
        // mouse never builds a backlog: the newest position is always sent next.
        ByteArrayOutputStream batch = new ByteArrayOutputStream(2048);
        while (!closed.get()) {
            boolean pingDue = SystemClock.elapsedRealtime() >= nextPingElapsed;
            boolean hasData;
            synchronized (queueLock) {
                long remaining = nextPingElapsed - SystemClock.elapsedRealtime();
                while (!closed.get() && queue.isEmpty() && remaining > 0) {
                    try {
                        queueLock.wait(remaining);
                    } catch (InterruptedException e) {
                        return;
                    }
                    remaining = nextPingElapsed - SystemClock.elapsedRealtime();
                }
                if (closed.get()) break;
                hasData = !queue.isEmpty();
                batch.reset();
                if (pingDue) {
                    batch.write(PING_LINE, 0, PING_LINE.length);
                    nextPingElapsed = SystemClock.elapsedRealtime() + HEARTBEAT_INTERVAL_MS;
                }
                if (hasData) drainLocked(batch);
            }
            if (batch.size() > 0) flushBatch(batch);
        }
    }

    /** Copies queued messages (up to a bounded batch) into {@code batch}; caller holds queueLock. */
    private void drainLocked(ByteArrayOutputStream batch) {
        int budget = 256;
        Outgoing o;
        while (budget-- > 0 && (o = queue.pollFirst()) != null) {
            byte[] bytes = o.json.getBytes(StandardCharsets.UTF_8);
            batch.write(bytes, 0, bytes.length);
            batch.write('\n');
        }
    }

    private void flushBatch(ByteArrayOutputStream batch) {
        try {
            OutputStream os = out;
            if (os == null) return;
            os.write(batch.toByteArray());
            os.flush();
        } catch (IOException e) {
            // Let the reader thread notice and report the close.
            Log.w(TAG, "write failed: " + e.getMessage());
        }
    }

    /** Queues a message without dropping it (keys, buttons, text, config). */
    public void send(String json) {
        if (closed.get()) return;
        synchronized (queueLock) {
            if (closed.get()) return;
            queue.addLast(new Outgoing(json, false));
            queueLock.notifyAll();
        }
    }

    /**
     * Queues a high-frequency message (pointer move). If the newest queued entry is also a
     * droppable move, it is replaced instead of appending: only the latest position matters,
     * and keeping it at the tail preserves ordering with clicks and keys around it.
     */
    public void sendDroppable(String json) {
        if (closed.get()) return;
        synchronized (queueLock) {
            if (closed.get()) return;
            Outgoing tail = queue.peekLast();
            if (tail != null && tail.droppable) {
                queue.pollLast();
                queue.addLast(new Outgoing(json, true));
            } else {
                if (queue.size() >= MAX_QUEUE_DEPTH) return;
                queue.addLast(new Outgoing(json, true));
            }
            queueLock.notifyAll();
        }
    }

    public void sendConfig(QualityProfiles q) {
        try {
            JSONObject video = new JSONObject();
            video.put("width", q.width);
            video.put("height", q.height);
            video.put("fps", q.fps);
            video.put("quality", q.quality);
            JSONObject o = new JSONObject();
            o.put("type", "config");
            o.put("video", video);
            send(o.toString());
        } catch (JSONException e) {
            Log.w(TAG, "config json: " + e.getMessage());
        }
    }

    public void sendMouseMove(double nx, double ny) {
        sendDroppable("{\"type\":\"mouse\",\"action\":\"move\",\"x\":" + round5(nx) + ",\"y\":" + round5(ny) + "}");
    }

    public void sendMouseMoveRel(int dx, int dy) {
        sendDroppable("{\"type\":\"mouse\",\"action\":\"moveRel\",\"dx\":" + dx + ",\"dy\":" + dy + "}");
    }

    public void sendMouseButton(String button, boolean down) {
        send("{\"type\":\"mouse\",\"action\":\"button\",\"button\":\"" + button + "\",\"down\":" + down + "}");
    }

    public void sendWheel(int delta, boolean horizontal) {
        send("{\"type\":\"mouse\",\"action\":\"" + (horizontal ? "hwheel" : "wheel") + "\",\"delta\":" + delta + "}");
    }

    public void sendKey(int vk, boolean down) {
        send("{\"type\":\"key\",\"action\":\"" + (down ? "down" : "up") + "\",\"vk\":" + vk + "}");
    }

    public void sendText(String text) {
        try {
            JSONObject o = new JSONObject();
            o.put("type", "text");
            o.put("text", text);
            send(o.toString());
        } catch (JSONException e) {
            Log.w(TAG, "text json: " + e.getMessage());
        }
    }

    /** Closes the connection without invoking {@link Callback#onClosed(String)}. */
    public void close() {
        closed.set(true);
        closeInternal();
    }

    private void closeInternal() {
        closed.set(true);
        synchronized (queueLock) {
            queue.clear();
            queueLock.notifyAll();
        }
        UiUtils.closeQuietly(socket);
        Thread rt = readerThread;
        if (rt != null && rt != Thread.currentThread()) {
            try { rt.join(300); } catch (InterruptedException ignored) { }
        }
        Thread wt = writerThread;
        if (wt != null && wt != Thread.currentThread()) {
            try { wt.join(300); } catch (InterruptedException ignored) { }
        }
    }

    private static String round5(double v) {
        double c = Math.max(0.0, Math.min(1.0, v));
        return Double.toString(Math.round(c * 100000.0) / 100000.0);
    }

    /** Reads one UTF-8 line (up to '\n') from the stream; null on EOF. */
    public static String readLine(InputStream is) throws IOException {
        ByteArrayOutputStream bos = new ByteArrayOutputStream(128);
        int b;
        while ((b = is.read()) != -1) {
            if (b == '\n') break;
            if (bos.size() < 262144) bos.write(b);
        }
        if (b == -1 && bos.size() == 0) return null;
        String s = bos.toString(StandardCharsets.UTF_8.name());
        if (s.endsWith("\r")) s = s.substring(0, s.length() - 1);
        return s;
    }
}
