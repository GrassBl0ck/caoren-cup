package cn.caotaicup.core;

import cn.caotaicup.core.CaotaiCupCore.MusicScene;

/** One main-thread playback channel per player. Only stop the event we started. */
final class MusicPlayback {
    interface Output {
        void play(String key, float volume);
        void stop(String key);
        Runnable later(long ticks, Runnable action);
    }

    private final Output output;
    private MusicScene scene = MusicScene.SILENT;
    private MusicPack.Clip clip;
    private float volume;
    private Runnable cancel;
    private long generation;

    MusicPlayback(Output output) { this.output = output; }

    MusicScene scene() { return scene; }

    void enter(MusicScene next, MusicPack.Clip nextClip, float level) {
        if (scene == next) return;
        stop();
        scene = next;
        clip = nextClip;
        volume = level;
        play();
    }

    private boolean continuous() {
        return scene == MusicScene.LOBBY || scene == MusicScene.WAITING;
    }

    void volume(float level) {
        if (volume == level) return;
        volume = level;
        // Never restart a one-off cue when a setting changes or the player unmutes.
        if (continuous() || volume == 0) silence();
        if (continuous()) play();
    }

    private void play() {
        if (clip == null || volume <= 0) return;
        long started = ++generation;
        output.play(clip.key(), volume);
        cancel = output.later(clip.ticks(), () -> {
            if (started != generation) return;
            silence();
            if (continuous()) play();
        });
    }

    private void silence() {
        if (cancel == null) return;
        generation++;
        cancel.run();
        cancel = null;
        output.stop(clip.key());
    }

    void stop() {
        silence();
        scene = MusicScene.SILENT;
        clip = null;
    }
}
