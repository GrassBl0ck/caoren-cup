package cn.caotaicup.chain;

/** Different waves never lengthen a fuse or start a second detonation. */
final class Fuse {
    int deadline;
    boolean chained;
    int parryAt;

    Fuse(int tick, boolean quick) {
        deadline = tick + (quick ? 31 : 54);
        parryAt = tick + 4;
    }

    void shorten(int now) {
        deadline = Math.min(deadline, now + 20);
    }

    void ignite(int now) {
        if (deadline <= now + 7) return;
        deadline = now + 7;
        chained = true;
    }

    boolean parry(int tick) {
        if (tick < parryAt || tick >= deadline) return false;
        parryAt = tick + 4;
        return true;
    }

    static final class Ammo {
        private int count = 2;
        private int reload;
        private int nextThrow;

        int available(int now) {
            while (count < 2 && now >= reload) {
                count++;
                reload += 40;
            }
            return count;
        }

        int reloadTicks(int now) {
            return available(now) == 0 ? reload - now : 0;
        }

        boolean spend(int now) {
            if (available(now) == 0 || now < nextThrow) return false;
            if (count == 2) reload = now + 40;
            count--;
            nextThrow = now + 9;
            return true;
        }
    }
}
