package com.tvtodesk;

import android.content.Context;
import android.content.SharedPreferences;

/** Small SharedPreferences wrapper for TV-side settings. */
public final class Prefs {
    private static final String FILE = "tvtodesk_prefs";
    private static final String KEY_QUALITY = "quality";
    private static final String KEY_AUDIO = "audio_enabled";
    private static final String KEY_PIN_PREFIX = "pin_";
    private static final String KEY_LAST_IP = "last_ip";
    private static final String KEY_DISCOVERY_PORT = "discovery_port";

    private final SharedPreferences sp;

    public Prefs(Context context) {
        sp = context.getApplicationContext().getSharedPreferences(FILE, Context.MODE_PRIVATE);
    }

    public QualityProfiles getQuality() {
        return QualityProfiles.byName(sp.getString(KEY_QUALITY, QualityProfiles.BALANCED.name()));
    }

    public void setQuality(QualityProfiles q) {
        sp.edit().putString(KEY_QUALITY, q.name()).apply();
    }

    public boolean isAudioEnabled() {
        return sp.getBoolean(KEY_AUDIO, true);
    }

    public void setAudioEnabled(boolean enabled) {
        sp.edit().putBoolean(KEY_AUDIO, enabled).apply();
    }

    public String getPin(String hostId) {
        if (hostId == null || hostId.isEmpty()) return "";
        return sp.getString(KEY_PIN_PREFIX + hostId, "");
    }

    public void setPin(String hostId, String pin) {
        if (hostId == null || hostId.isEmpty()) return;
        if (pin == null || pin.isEmpty()) sp.edit().remove(KEY_PIN_PREFIX + hostId).apply();
        else sp.edit().putString(KEY_PIN_PREFIX + hostId, pin).apply();
    }

    public String getLastIp() {
        return sp.getString(KEY_LAST_IP, "");
    }

    public void setLastIp(String ip) {
        sp.edit().putString(KEY_LAST_IP, ip == null ? "" : ip).apply();
    }

    public int getDiscoveryPort() {
        return sp.getInt(KEY_DISCOVERY_PORT, 47820);
    }

    public void setDiscoveryPort(int port) {
        sp.edit().putInt(KEY_DISCOVERY_PORT, port).apply();
    }
}
