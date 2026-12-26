package com.tvtodesk;

import android.content.Context;
import android.media.AudioAttributes;
import android.media.AudioFocusRequest;
import android.media.AudioFormat;
import android.media.AudioManager;
import android.media.AudioTrack;
import android.os.Build;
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
 * TCP PCM audio stream client: handshake, then length-prefixed 48 kHz / 16-bit
 * PCM frames (stereo or mono per welcome info) written into a streaming AudioTrack.
 */
public final class AudioClient {
    private static final String TAG = "TVToDesk.Audio";
    private static final int MAX_FRAME_BYTES = 64 * 1024;

    public interface Listener {
        void onAudioStarted();
        void onAudioError(String message);
        void onAudioStopped();
    }

    private final Context appContext;
    private final String ip;
    private final int port;
    private final String token;
    private final int sampleRate;
    private final int channels;
    private final Listener listener;

    private volatile boolean closed;
    private volatile Socket socket;
    private Thread thread;
    private AudioTrack track;
    private AudioManager audioManager;
    private AudioFocusRequest focusRequest;
    private Object focusListener;

    public AudioClient(Context context, String ip, int port, String token, int sampleRate, int channels, Listener listener) {
        this.appContext = context.getApplicationContext();
        this.ip = ip;
        this.port = port;
        this.token = token;
        this.sampleRate = sampleRate > 0 ? sampleRate : 48000;
        this.channels = channels == 1 ? 1 : 2;
        this.listener = listener;
    }

    public void start() {
        thread = new Thread(this::run, "TVToDesk-AudioStream");
        thread.setDaemon(true);
        thread.start();
    }

    public void stop() {
        closed = true;
        UiUtils.closeQuietly(socket);
        releaseAudio();
        Thread t = thread;
        if (t != null && t != Thread.currentThread()) {
            try { t.join(500); } catch (InterruptedException ignored) { }
        }
        thread = null;
    }

    private void run() {
        String err = null;
        try {
            requestFocus();
            int channelMask = channels == 1 ? AudioFormat.CHANNEL_OUT_MONO : AudioFormat.CHANNEL_OUT_STEREO;
            int minBuf = AudioTrack.getMinBufferSize(sampleRate, channelMask, AudioFormat.ENCODING_PCM_16BIT);
            int bufferSize = Math.max(minBuf <= 0 ? 3840 * 4 : minBuf, 3840 * 8); // ~160 ms
            AudioTrack t = new AudioTrack.Builder()
                    .setAudioAttributes(new AudioAttributes.Builder()
                            .setUsage(AudioAttributes.USAGE_MEDIA)
                            .setContentType(AudioAttributes.CONTENT_TYPE_MUSIC)
                            .build())
                    .setAudioFormat(new AudioFormat.Builder()
                            .setEncoding(AudioFormat.ENCODING_PCM_16BIT)
                            .setSampleRate(sampleRate)
                            .setChannelMask(channelMask)
                            .build())
                    .setBufferSizeInBytes(bufferSize)
                    .setTransferMode(AudioTrack.MODE_STREAM)
                    .build();
            track = t;

            Socket s = new Socket();
            socket = s;
            s.connect(new InetSocketAddress(ip, port), 4000);
            s.setTcpNoDelay(true);
            // Short timeout: the host sends nothing while the PC is silent, so read
            // timeouts are normal and simply retried until data arrives or we close.
            s.setSoTimeout(300);
            OutputStream os = s.getOutputStream();
            os.write(("TVTODESK_AUDIO_V1 " + token + "\n").getBytes(StandardCharsets.UTF_8));
            os.flush();
            Listener connectedListener = listener;
            if (connectedListener != null) UiUtils.post(connectedListener::onAudioStarted);

            java.io.InputStream in = new BufferedInputStream(s.getInputStream(), 32 * 1024);
            byte[] header = new byte[4];
            byte[] data = new byte[8192];
            boolean started = false;
            while (!closed) {
                if (!readFully(in, header, 4)) break;
                int len = ((header[0] & 0xFF) << 24) | ((header[1] & 0xFF) << 16)
                        | ((header[2] & 0xFF) << 8) | (header[3] & 0xFF);
                if (len <= 0 || len > MAX_FRAME_BYTES) throw new IOException("invalid audio frame length " + len);
                if (!started) {
                    started = true;
                    t.play();
                }
                int remaining = len;
                boolean eof = false;
                while (remaining > 0 && !closed) {
                    int want = Math.min(remaining, data.length);
                    if (!readFully(in, data, want)) { eof = true; break; }
                    int off = 0;
                    while (off < want && !closed) {
                        int written = t.write(data, off, want - off, AudioTrack.WRITE_BLOCKING);
                        if (written < 0) throw new IOException("AudioTrack.write error " + written);
                        if (written == 0 && t.getPlayState() != AudioTrack.PLAYSTATE_PLAYING) break;
                        off += written;
                    }
                    remaining -= want;
                }
                if (eof) break;
            }
        } catch (Exception e) {
            if (!closed) {
                Log.w(TAG, "audio stream error: " + e.getMessage());
                err = e.getMessage() == null ? "音频连接中断" : e.getMessage();
            }
        } finally {
            UiUtils.closeQuietly(socket);
            socket = null;
            releaseAudio();
            Listener l = listener;
            if (l != null) {
                final String msg = err;
                UiUtils.post(() -> {
                    if (msg != null) l.onAudioError(msg);
                    l.onAudioStopped();
                });
            }
        }
    }

    /** Reads exactly len bytes; returns false on EOF or when closed. Retries read timeouts. */
    private boolean readFully(java.io.InputStream in, byte[] buf, int len) throws IOException {
        int off = 0;
        while (off < len) {
            if (closed) return false;
            try {
                int n = in.read(buf, off, len - off);
                if (n < 0) return false;
                off += n;
            } catch (java.net.SocketTimeoutException e) {
                // Silent PC or slow network: keep waiting for the next audio frame.
            }
        }
        return true;
    }

    private void requestFocus() {
        try {
            audioManager = (AudioManager) appContext.getSystemService(Context.AUDIO_SERVICE);
            if (audioManager == null) return;
            if (Build.VERSION.SDK_INT >= 26) {
                focusRequest = new AudioFocusRequest.Builder(AudioManager.AUDIOFOCUS_GAIN)
                        .setAudioAttributes(new AudioAttributes.Builder()
                                .setUsage(AudioAttributes.USAGE_MEDIA)
                                .setContentType(AudioAttributes.CONTENT_TYPE_MUSIC)
                                .build())
                        .setFocusGain(AudioManager.AUDIOFOCUS_GAIN)
                        .build();
                audioManager.requestAudioFocus(focusRequest);
            } else {
                audioManager.requestAudioFocus(null, AudioManager.STREAM_MUSIC, AudioManager.AUDIOFOCUS_GAIN);
            }
        } catch (Exception e) {
            Log.w(TAG, "audio focus: " + e.getMessage());
        }
    }

    private void releaseAudio() {
        AudioTrack t = track;
        track = null;
        if (t != null) {
            try { if (t.getPlayState() == AudioTrack.PLAYSTATE_PLAYING) t.stop(); } catch (Exception ignored) { }
            try { t.release(); } catch (Exception ignored) { }
        }
        try {
            if (audioManager != null) {
                if (Build.VERSION.SDK_INT >= 26 && focusRequest != null) audioManager.abandonAudioFocusRequest(focusRequest);
                else audioManager.abandonAudioFocus(null);
            }
        } catch (Exception ignored) { }
        focusRequest = null;
        audioManager = null;
    }
}
