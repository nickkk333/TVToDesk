package com.tvtodesk;

import android.content.Context;
import android.net.wifi.WifiManager;
import android.util.Log;

import org.json.JSONObject;

import java.net.DatagramPacket;
import java.net.DatagramSocket;
import java.net.InetAddress;
import java.net.InterfaceAddress;
import java.net.NetworkInterface;
import java.nio.charset.StandardCharsets;
import java.util.ArrayList;
import java.util.Collections;
import java.util.Enumeration;
import java.util.List;

/**
 * Broadcasts TVTODESK_DISCOVER_V1 on the local network and reports host replies.
 * Runs on a dedicated thread; callbacks are posted to the main thread.
 */
public final class DiscoveryClient {
    private static final String TAG = "TVToDesk.Discovery";
    private static final String REQUEST = "TVTODESK_DISCOVER_V1";
    private static final long SEND_INTERVAL_MS = 1600;

    public interface Listener {
        void onDevice(DeviceInfo device);
    }

    private final Context appContext;
    private final Listener listener;
    private volatile boolean running;
    private volatile int port = 47820;
    private Thread thread;
    private DatagramSocket socket;
    private WifiManager.MulticastLock multicastLock;

    public DiscoveryClient(Context context, Listener listener) {
        this.appContext = context.getApplicationContext();
        this.listener = listener;
    }

    public void setPort(int port) {
        this.port = port;
    }

    public void start() {
        if (running) return;
        running = true;
        try {
            WifiManager wifi = (WifiManager) appContext.getSystemService(Context.WIFI_SERVICE);
            if (wifi != null) {
                multicastLock = wifi.createMulticastLock("tvtodesk-discovery");
                multicastLock.setReferenceCounted(false);
                multicastLock.acquire();
            }
        } catch (Exception e) {
            Log.w(TAG, "multicast lock unavailable: " + e.getMessage());
        }
        thread = new Thread(this::loop, "TVToDesk-Discovery");
        thread.setDaemon(true);
        thread.start();
    }

    public void stop() {
        running = false;
        if (socket != null) {
            try { socket.close(); } catch (Exception ignored) { }
        }
        if (thread != null) {
            try { thread.join(600); } catch (InterruptedException ignored) { }
            thread = null;
        }
        if (multicastLock != null) {
            try { multicastLock.release(); } catch (Exception ignored) { }
            multicastLock = null;
        }
    }

    private void loop() {
        byte[] requestBytes = REQUEST.getBytes(StandardCharsets.UTF_8);
        byte[] buffer = new byte[2048];
        try {
            DatagramSocket s = new DatagramSocket();
            socket = s;
            s.setBroadcast(true);
            s.setSoTimeout(350);
            long nextSend = 0;
            while (running) {
                long now = System.currentTimeMillis();
                if (now >= nextSend) {
                    sendToTargets(s, requestBytes);
                    nextSend = now + SEND_INTERVAL_MS;
                }
                try {
                    DatagramPacket packet = new DatagramPacket(buffer, buffer.length);
                    s.receive(packet);
                    handlePacket(packet);
                } catch (java.net.SocketTimeoutException ignored) {
                    // loop and resend when due
                } catch (java.net.SocketException se) {
                    if (!running) break;
                } catch (Exception e) {
                    Log.w(TAG, "receive error: " + e.getMessage());
                }
            }
        } catch (Exception e) {
            Log.w(TAG, "discovery socket error: " + e.getMessage());
        } finally {
            if (socket != null) {
                try { socket.close(); } catch (Exception ignored) { }
                socket = null;
            }
        }
    }

    private void sendToTargets(DatagramSocket s, byte[] request) {
        List<InetAddress> targets = new ArrayList<>();
        try {
            targets.add(InetAddress.getByName("255.255.255.255"));
        } catch (Exception ignored) { }
        try {
            Enumeration<NetworkInterface> nis = NetworkInterface.getNetworkInterfaces();
            if (nis != null) {
                for (NetworkInterface ni : Collections.list(nis)) {
                    if (!ni.isUp() || ni.isLoopback()) continue;
                    for (InterfaceAddress ia : ni.getInterfaceAddresses()) {
                        InetAddress b = ia.getBroadcast();
                        if (b != null && !targets.contains(b)) targets.add(b);
                    }
                }
            }
        } catch (Exception e) {
            Log.w(TAG, "interface scan failed: " + e.getMessage());
        }
        for (InetAddress target : targets) {
            try {
                DatagramPacket p = new DatagramPacket(request, request.length, target, port);
                s.send(p);
            } catch (Exception ignored) {
                // Try the remaining broadcast addresses.
            }
        }
    }

    private void handlePacket(DatagramPacket packet) {
        try {
            String text = new String(packet.getData(), packet.getOffset(), packet.getLength(),
                    StandardCharsets.UTF_8).trim();
            if (!text.startsWith("{")) return;
            JSONObject o = new JSONObject(text);
            if (!"TVTODESK_HOST_V1".equals(o.optString("magic"))) return;
            String ip = packet.getAddress().getHostAddress();
            DeviceInfo d = DeviceInfo.fromDiscovery(o, ip);
            if (d.id == null || d.id.isEmpty()) d.id = "ip:" + ip;
            UiUtils.post(() -> {
                if (running) listener.onDevice(d);
            });
        } catch (Exception e) {
            Log.w(TAG, "bad discovery packet: " + e.getMessage());
        }
    }
}
