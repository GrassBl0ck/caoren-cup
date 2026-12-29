package cn.caotaicup.terrain;

/** All times use the live round clock (20 simulated ticks per second). */
final class Kit {
    static final int CAPACITY = 6;
    static final int STOCK = 18;
    static final int RESCUE_COST = 3;
    int ammo = CAPACITY;
    int stock = 10;
    int nextLift;
    int nextShot;
    int nextBuild;
    Field.Cell jumpBlock;
    int jumpUntil;
    int nextAmmo;
    int shotsHit;
    int placed;
    int saves;
    String feedback = "";
    int feedbackUntil;

    void reload(int tick) {
        if (ammo < CAPACITY && tick >= nextAmmo) {
            ammo++;
            nextAmmo = tick + 14;
        }
    }

    boolean shoot(int tick, boolean blast) {
        int cost = blast ? 3 : 1;
        if (nextShot > tick || ammo < cost) return false;
        if (ammo == CAPACITY) nextAmmo = tick + 14;
        nextShot = tick + (blast ? 16 : 6);
        ammo -= cost;
        return true;
    }

    void reclaim(int blocks) { reclaim(blocks, false); }

    void reclaim(int blocks, boolean vein) {
        if (blocks == 0) return;
        shotsHit++;
        stock = Math.min(STOCK, stock + Math.min(3, blocks) + (vein ? 4 : 0));
    }

    void built(int count, int tick, int delay) {
        jumpBlock = null;
        stock -= count;
        placed += count;
        nextBuild = tick + delay;
    }

    boolean canRescue() { return stock >= RESCUE_COST; }

    void rescue() {
        jumpBlock = null;
        stock -= RESCUE_COST;
        saves++;
    }
}
