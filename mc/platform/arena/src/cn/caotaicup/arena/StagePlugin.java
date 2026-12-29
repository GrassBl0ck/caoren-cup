package cn.caotaicup.arena;

import org.bukkit.Location;
import org.bukkit.Material;
import org.bukkit.Particle;
import org.bukkit.Sound;
import org.bukkit.block.Block;
import org.bukkit.entity.Player;
import org.bukkit.util.Vector;

/** Self-contained stages share the existing menu, round, snapshots and isolated world. */
public abstract class StagePlugin extends ArenaPlugin {
    protected StagePlugin(String id, String title, Material wand, Objective objective,
                          String controls, String goal, String... pages) {
        super(id, title, wand, objective, controls, goal, pages);
    }

    @Override protected final boolean shrinking() { return false; }

    @Override protected abstract void buildArena();

    protected final void block(int x, int y, int z, Material material) {
        Block current = world().getBlockAt(x, y, z);
        if (current.getType() != material) current.setType(material, false);
    }

    protected final Location point(double x, double y, double z) {
        return new Location(world(), .5 + x, y, .5 + z);
    }

    protected final Location spawnOnRing(int index, int count, int radius) {
        double angle = Math.PI * 2 * index / count;
        var at = point(Math.round(radius * Math.cos(angle)), FLOOR + 1.05, Math.round(radius * Math.sin(angle)));
        return at.setDirection(new Vector(.5 - at.getX(), -.35, .5 - at.getZ()));
    }

    @Override protected Location spawnPoint(int index, int count) {
        return spawnOnRing(index, count, 9);
    }

    protected static Vector horizontal(Vector v) {
        v.setY(0);
        return v.lengthSquared() < 1e-8 ? v : v.normalize();
    }

    protected static boolean grounded(Player p) {
        return p.wouldCollideUsing(p.getBoundingBox().shift(0, -.04, 0));
    }

    /** A personal miss cue avoids flooding chat when the action is held down. */
    protected final void miss(Player player) {
        var eye = player.getEyeLocation();
        player.spawnParticle(Particle.SMOKE, eye.clone().add(eye.getDirection()), 3, .03, .03, .03, .005);
        soundFor(player, eye, Sound.BLOCK_NOTE_BLOCK_BASS, .55f);
    }

    protected final void trail(Particle particle, Location from, Location to, double spacing) {
        Vector step = to.toVector().subtract(from.toVector());
        int count = Math.clamp((int) Math.ceil(step.length() / spacing), 1, 40);
        step.multiply(1.0 / count);
        Location at = from.clone();
        for (int i = 0; i < count; i++) world().spawnParticle(particle, at.add(step), 1, 0, 0, 0, 0);
    }
}
