using System.Text.Json;

namespace TVToDesk.Host;

/// <summary>Screen capture settings negotiated with a TV client.</summary>
internal sealed record VideoSettings(int Width, int Height, int Fps, int Quality)
{
    public static VideoSettings FromConfig(HostConfig cfg) =>
        Normalize(cfg.Width, cfg.Height, cfg.Fps, cfg.Quality);

    public static VideoSettings Normalize(int width, int height, int fps, int quality)
    {
        width = Math.Clamp(width, 320, 3840);
        height = Math.Clamp(height, 240, 2160);
        if ((width & 1) != 0) width--;
        if ((height & 1) != 0) height--;
        fps = Math.Clamp(fps, 1, 60);
        quality = Math.Clamp(quality, 20, 95);
        return new VideoSettings(width, height, fps, quality);
    }

    public static VideoSettings ParseHello(JsonElement root, VideoSettings defaults)
    {
        int w = defaults.Width, h = defaults.Height, fps = defaults.Fps, q = defaults.Quality;
        if (root.ValueKind == JsonValueKind.Object && root.TryGetProperty("video", out var v) && v.ValueKind == JsonValueKind.Object)
        {
            w = JsonUtil.GetInt(v, "width", w);
            h = JsonUtil.GetInt(v, "height", h);
            fps = JsonUtil.GetInt(v, "fps", fps);
            q = JsonUtil.GetInt(v, "quality", q);
        }
        return Normalize(w, h, fps, q);
    }
}
