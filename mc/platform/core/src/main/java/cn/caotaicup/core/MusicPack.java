package cn.caotaicup.core;

import cn.caotaicup.core.CaotaiCupCore.MusicScene;
import com.google.gson.JsonObject;
import com.google.gson.JsonParser;
import java.io.IOException;
import java.nio.charset.StandardCharsets;
import java.nio.file.Files;
import java.nio.file.Path;
import java.util.EnumMap;
import java.util.Locale;
import java.util.Map;
import java.util.logging.Level;
import java.util.logging.Logger;
import java.util.zip.ZipFile;

/** Optional scene timings and sound events come from the same required client pack. */
final class MusicPack {
    record Clip(String key, long ticks) {}

    private static final String ROOT = "assets/caotaicup/";
    // This release exposes sound effects only. An optional pack must not enable music.
    private static final boolean MUSIC_ENABLED = false;

    static Map<MusicScene, Clip> forCurrentRelease(Path path, Logger logger) {
        return MUSIC_ENABLED ? read(path, logger) : Map.of();
    }

    static Map<MusicScene, Clip> read(Path path, Logger logger) {
        if (!Files.isRegularFile(path)) return Map.of();
        try (var zip = new ZipFile(path.toFile())) {
            if (zip.getEntry(ROOT + "music.json") == null) return Map.of();
            JsonObject durations = json(zip, "music.json");
            JsonObject events = json(zip, "sounds.json");
            var clips = new EnumMap<MusicScene, Clip>(MusicScene.class);
            for (MusicScene scene : MusicScene.values()) {
                if (scene == MusicScene.SILENT) continue;
                String name = scene.name().toLowerCase(Locale.ROOT);
                String key = "music." + name;
                if (!durations.has(name) || !events.has(key)) continue;
                var file = zip.getEntry(ROOT + "sounds/music/" + name + ".ogg");
                if (file == null || file.getSize() <= 0) continue;
                var sounds = events.getAsJsonObject(key).getAsJsonArray("sounds");
                if (sounds.size() != 1 || !("caotaicup:music/" + name).equals(
                        sounds.get(0).getAsJsonObject().get("name").getAsString())) continue;
                int millis = durations.get(name).getAsBigDecimal().intValueExact();
                if (millis > 0) clips.put(scene, new Clip("caotaicup:" + key, (millis + 49L) / 50));
            }
            return clips;
        } catch (IOException | RuntimeException error) {
            logger.log(Level.WARNING, "[草台杯] 公共音乐清单不可用，已静音", error);
            return Map.of();
        }
    }

    private static JsonObject json(ZipFile zip, String name) throws IOException {
        var entry = zip.getEntry(ROOT + name);
        if (entry == null || entry.getSize() > 65536) throw new IOException("无效清单：" + name);
        try (var input = zip.getInputStream(entry)) {
            return JsonParser.parseString(new String(input.readAllBytes(), StandardCharsets.UTF_8)).getAsJsonObject();
        }
    }
}
