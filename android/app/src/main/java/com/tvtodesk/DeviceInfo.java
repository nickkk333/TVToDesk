package com.tvtodesk;

import org.json.JSONObject;

/** A Windows host discovered via UDP broadcast or entered manually. */
public final class DeviceInfo {
    public String name;
    public String id;
    public String ip;
    public int controlPort = 47821;
    public int videoPort = 47822;
    public int audioPort = 47823;
    public boolean pinRequired;
    public boolean busy;
    public boolean audioAvailable;
    public int screenWidth = 1920;
    public int screenHeight = 1080;
    public String version = "";
    public boolean manual;
    /** System.nanoTime() of the last discovery reply. */
    public long lastSeenNanos;

    public static DeviceInfo fromDiscovery(JSONObject o, String ip) {
        DeviceInfo d = new DeviceInfo();
        d.name = o.optString("name", "Windows 电脑");
        d.id = o.optString("id", "");
        d.ip = ip;
        d.controlPort = o.optInt("controlPort", 47821);
        d.videoPort = o.optInt("videoPort", 47822);
        d.audioPort = o.optInt("audioPort", 47823);
        d.pinRequired = o.optBoolean("pinRequired", true);
        d.busy = o.optBoolean("busy", false);
        d.audioAvailable = o.optBoolean("audioAvailable", false);
        d.screenWidth = o.optInt("screenWidth", 1920);
        d.screenHeight = o.optInt("screenHeight", 1080);
        d.version = o.optString("version", "");
        d.manual = false;
        d.lastSeenNanos = System.nanoTime();
        return d;
    }

    public static DeviceInfo manual(String ip, int discoveryPort, String fallbackId) {
        DeviceInfo d = new DeviceInfo();
        int base = discoveryPort;
        d.ip = ip;
        d.id = fallbackId;
        d.name = ip;
        d.controlPort = base + 1;
        d.videoPort = base + 2;
        d.audioPort = base + 3;
        d.pinRequired = true;
        d.audioAvailable = true;
        d.manual = true;
        d.lastSeenNanos = System.nanoTime();
        return d;
    }
}
