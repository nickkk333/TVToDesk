package com.tvtodesk;

import org.json.JSONObject;

/** Parsed "welcome" reply from the host after a successful hello. */
public final class WelcomeInfo {
    public String session;
    public String name;
    public String id;
    public String hostName;
    public int screenWidth = 1920;
    public int screenHeight = 1080;
    public int videoPort = 47822;
    public int audioPort = 47823;
    public boolean audioAvailable;
    public int audioSampleRate = 48000;
    public int audioChannels = 2;
    public int audioBits = 16;
    public int videoWidth = 1280;
    public int videoHeight = 720;
    public int videoFps = 24;
    public int videoQuality = 65;

    public static WelcomeInfo fromJson(JSONObject o) {
        WelcomeInfo w = new WelcomeInfo();
        w.session = o.optString("session", "");
        w.name = o.optString("name", "Windows 电脑");
        w.id = o.optString("id", "");
        w.hostName = o.optString("hostName", w.name);
        w.screenWidth = o.optInt("screenWidth", 1920);
        w.screenHeight = o.optInt("screenHeight", 1080);
        w.videoPort = o.optInt("videoPort", 47822);
        w.audioPort = o.optInt("audioPort", 47823);
        w.audioAvailable = o.optBoolean("audioAvailable", false);
        w.audioSampleRate = o.optInt("audioSampleRate", 48000);
        w.audioChannels = o.optInt("audioChannels", 2);
        w.audioBits = o.optInt("audioBits", 16);
        JSONObject v = o.optJSONObject("video");
        if (v != null) {
            w.videoWidth = v.optInt("width", 1280);
            w.videoHeight = v.optInt("height", 720);
            w.videoFps = v.optInt("fps", 24);
            w.videoQuality = v.optInt("quality", 65);
        }
        return w;
    }
}
