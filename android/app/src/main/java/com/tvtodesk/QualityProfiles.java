package com.tvtodesk;

/** The three quality presets the TV offers to the host. */
public enum QualityProfiles {
    SMOOTH("流畅", 960, 540, 24, 55),
    BALANCED("均衡", 1280, 720, 24, 65),
    HD("高清", 1920, 1080, 20, 72);

    public final String label;
    public final int width;
    public final int height;
    public final int fps;
    public final int quality;

    QualityProfiles(String label, int width, int height, int fps, int quality) {
        this.label = label;
        this.width = width;
        this.height = height;
        this.fps = fps;
        this.quality = quality;
    }

    public static QualityProfiles byName(String name) {
        if (name != null) {
            for (QualityProfiles p : values()) if (p.name().equals(name)) return p;
        }
        return BALANCED;
    }
}
