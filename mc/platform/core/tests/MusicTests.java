package cn.caotaicup.core;

import static cn.caotaicup.core.CaotaiCupCore.MusicScene.*;

import java.lang.reflect.Proxy;
import java.nio.file.Files;
import java.nio.file.Path;
import java.util.ArrayList;
import java.util.List;
import java.util.UUID;
import java.util.logging.Logger;
import org.bukkit.SoundCategory;
import org.bukkit.configuration.file.YamlConfiguration;
import org.bukkit.entity.Player;

/** Offline control tests. No server, player connection or sound files required. */
public final class MusicTests {
    private static final class Channel implements MusicPlayback.Output {
        private String active;
        private float level;
        private int starts;
        private Runnable pending;

        @Override public void play(String key, float volume) {
            assert active == null && volume > 0 && volume <= 1;
            active = key;
            level = volume;
            starts++;
        }

        @Override public void stop(String key) {
            assert key.equals(active);
            active = null;
        }

        @Override public Runnable later(long ticks, Runnable action) {
            assert pending == null && ticks > 0;
            pending = action;
            return () -> pending = null;
        }
    }

    private static void preferences() throws Exception {
        var config = new YamlConfiguration();
        assert Preferences.effectsVolume(config) == 1f;
        assert Preferences.edit(config, Preferences.RESET, 10);
        assert !config.contains("music") && !config.contains("lobbyMusic") && !config.contains("gameMusic");
        assert Preferences.musicVolume(config, LOBBY) == .30f;
        assert Preferences.musicVolume(config, WAITING) == .30f;
        assert Preferences.musicVolume(config, SILENT) == 0;
        config.loadFromString("""
                music: 70
                lobbyMusic: false
                gameMusic: true
                effects: 0
                decorations: false
                extra: retained
                """);
        String before = config.saveToString();
        for (int slot : new int[]{12, 14, 16, 33, 49}) {
            assert !Preferences.edit(config, slot, 10);
            assert !Preferences.edit(config, slot, -10);
            assert config.saveToString().equals(before);
        }
        assert Preferences.effectsVolume(config) == 0;
        assert Preferences.edit(config, 10, 10);
        assert Preferences.effectsVolume(config) == .1f;
        for (int i = 0; i < 12; i++) Preferences.edit(config, 10, 10);
        assert config.getInt("effects") == 100 && Preferences.effectsVolume(config) == 1f;
        for (int i = 0; i < 12; i++) Preferences.edit(config, 10, -10);
        assert config.getInt("effects") == 0 && Preferences.effectsVolume(config) == 0;
        for (int slot : new int[]{52, 46, 29, 31, Preferences.RESET}) {
            assert Preferences.edit(config, slot, 10);
            assert config.getInt("music") == 70;
            assert Boolean.FALSE.equals(config.get("lobbyMusic"));
            assert Boolean.TRUE.equals(config.get("gameMusic"));
            assert Preferences.effectsVolume(config) == (slot == Preferences.RESET ? 1f : 0f);
        }
        assert !config.contains("effects") && !config.contains("visual") && !config.contains("celebrate");
        var legacy = new YamlConfiguration();
        legacy.set("effects", 120);
        assert Preferences.edit(legacy, 10, -10) && legacy.getInt("effects") == 90;
        var rejoined = new YamlConfiguration();
        rejoined.loadFromString(config.saveToString());
        assert Preferences.musicVolume(rejoined, LOBBY) == 0;
        for (var scene : new CaotaiCupCore.MusicScene[]{WAITING, START, DECISIVE, END}) {
            assert Preferences.musicVolume(rejoined, scene) == .70f;
        }
        assert !rejoined.getBoolean("decorations", true);
        assert rejoined.getString("extra").equals("retained");
        assert !Preferences.owns(null);
    }

    private static void effects(Path folder) throws Exception {
        UUID id = UUID.randomUUID();
        var cues = new ArrayList<Float>();
        Player player = (Player) Proxy.newProxyInstance(Player.class.getClassLoader(), new Class<?>[]{Player.class},
                (proxy, method, args) -> switch (method.getName()) {
                    case "getUniqueId" -> id;
                    case "playSound" -> {
                        assert args[0] == proxy && args[1].equals("caotaicup:confirm");
                        assert args[2] == SoundCategory.PLAYERS;
                        cues.add((Float) args[3]);
                        yield null;
                    }
                    default -> throw new AssertionError(method.getName());
                });
        var settings = new Preferences(null, folder);
        for (int level : new int[]{0, 10, 100, 0}) {
            Files.writeString(folder.resolve(id + ".yml"), "effects: " + level + "\nmusic: 100\n");
            settings.load(player);
            settings.cue(player);
            settings.forget(id);
        }
        assert cues.equals(List.of(.1f, 1f)) : cues;
        System.out.println("PASS: 0/10/100/0 effects: only two PLAYERS confirm events");
    }

    private static void playback() {
        var channel = new Channel();
        var playback = new MusicPlayback(channel);
        var loop = new MusicPack.Clip("test:background", 1);
        var cue = new MusicPack.Clip("test:cue", 1);
        playback.enter(LOBBY, loop, .3f);
        playback.enter(LOBBY, loop, .3f);
        assert channel.starts == 1;
        channel.pending.run();
        assert channel.starts == 2;
        Runnable stale = channel.pending;
        playback.enter(WAITING, loop, .3f);
        stale.run();
        assert channel.starts == 3;
        playback.volume(.5f);
        assert channel.starts == 4 && channel.level == .5f;
        playback.volume(0);
        assert channel.pending == null && channel.active == null;
        playback.volume(.2f);
        assert channel.starts == 5 && channel.level == .2f;
        for (var scene : new CaotaiCupCore.MusicScene[]{START, DECISIVE, END}) {
            int before = channel.starts;
            playback.enter(scene, cue, .2f);
            channel.pending.run();
            playback.enter(scene, cue, .2f);
            playback.volume(0);
            playback.volume(.2f);
            assert channel.starts == before + 1;
            assert channel.pending == null && channel.active == null;
        }
        playback.enter(WAITING, loop, .3f);
        playback.enter(START, null, .3f);
        assert channel.active == null && channel.pending == null;
        playback.enter(DECISIVE, cue, 0);
        playback.volume(.2f);
        assert channel.active == null;
        playback.enter(END, cue, .2f);
        playback.volume(0);
        assert channel.active == null && channel.pending == null;
        playback.enter(WAITING, loop, .3f);
        stale = channel.pending;
        playback.stop();
        playback.stop();
        stale.run();
        assert channel.active == null && channel.pending == null && playback.scene() == SILENT;
    }

    public static void main(String[] args) throws Exception {
        if (!MusicTests.class.desiredAssertionStatus()) throw new IllegalStateException("Run with -ea");
        preferences();
        playback();
        var logger = Logger.getAnonymousLogger();
        if (args.length > 0) {
            Path folder = Path.of(args[0]);
            effects(folder);
            for (String name : new String[]{"absent", "default", "incomplete", "bad"}) {
                assert MusicPack.read(folder.resolve(name + ".zip"), logger).isEmpty();
            }
            var clips = MusicPack.read(folder.resolve("metadata.zip"), logger);
            assert clips.size() == 2;
            assert clips.get(LOBBY).equals(new MusicPack.Clip("caotaicup:music.lobby", 2));
            assert clips.get(DECISIVE).equals(new MusicPack.Clip("caotaicup:music.decisive", 1));
            assert MusicPack.forCurrentRelease(folder.resolve("default.zip"), logger).isEmpty();
            assert MusicPack.forCurrentRelease(folder.resolve("metadata.zip"), logger).isEmpty();
            System.out.println("PASS: default and optional packs cannot enable music; independent metadata and fallback checks");
        }
        System.out.println("PASS: hidden slots, saved preferences, effects volume and mute, independent playback and late callbacks");
    }
}
