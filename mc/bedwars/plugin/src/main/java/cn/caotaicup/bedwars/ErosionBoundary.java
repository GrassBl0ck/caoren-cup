package cn.caotaicup.bedwars;

import java.util.HashMap;
import java.util.Map;
import org.bukkit.Bukkit;
import org.bukkit.Color;
import org.bukkit.Location;
import org.bukkit.Particle;
import org.bukkit.WorldBorder;
import org.bukkit.entity.Player;

/** The vanilla wall is visual only. Eligibility and collapse both use ErosionPlan. */
final class ErosionBoundary {
    private record View(WorldBorder previous, WorldBorder wall) {}
    private static final Particle.DustOptions BLUE = new Particle.DustOptions(Color.fromRGB(83, 205, 255), 1.35f);
    private final Map<Player, View> views = new HashMap<>();
    private final ErosionPlan plan;
    private final double x;
    private final double z;
    private int lastTick = -1;
    private boolean paused;

    ErosionBoundary(ErosionPlan plan, int centerX, int centerZ) {
        this.plan = plan;
        x = centerX + .5;
        z = centerZ + .5;
    }

    void detach(Player player) {
        View view = views.remove(player);
        if (view != null) player.setWorldBorder(view.previous());
    }

    void clear() {
        views.forEach((player, view) -> player.setWorldBorder(view.previous()));
        views.clear();
    }

    void pause() {
        if (paused || lastTick < 0) return;
        paused = true;
        for (View view : views.values()) view.wall().setSize(2 * plan.halfSize(lastTick));
    }

    private void move(WorldBorder wall, int tick, boolean hold) {
        wall.setSize(2 * plan.halfSize(tick));
        if (!hold && tick < ErosionPlan.TRAVEL) {
            wall.changeSize(2 * ErosionPlan.SAFE_RADIUS + 1, ErosionPlan.TRAVEL - tick);
        }
    }

    void update(Iterable<Player> viewers, int tick) {
        if (plan.octagon()) {
            if (tick % 4 == 0) {
                for (Player player : viewers) draw(player, tick);
            }
            return;
        }
        boolean hold = lastTick == tick && tick < ErosionPlan.TRAVEL;
        boolean resync = paused != hold || tick > lastTick + 1 || tick == ErosionPlan.TRAVEL;
        for (Player player : viewers) {
            View view = views.get(player);
            if (view == null) {
                // Purpur ticks each player's virtual wall separately. Sharing it
                // would make a four-player wall finish four times as fast.
                WorldBorder wall = Bukkit.createWorldBorder();
                wall.setCenter(x, z);
                wall.setDamageAmount(0);
                wall.setWarningDistance(0);
                wall.setWarningTimeTicks(0);
                views.put(player, new View(player.getWorldBorder(), wall));
                move(wall, tick, hold);
                player.setWorldBorder(wall);
            } else if (resync) {
                move(view.wall(), tick, hold);
            }
        }
        paused = hold;
        lastTick = tick;
    }

    private void draw(Player player, int tick) {
        Location at = player.getLocation();
        double half = plan.halfSize(tick);
        double corner = plan.corner(tick);
        double px = at.getX() - x;
        double pz = at.getZ() - z;
        double y = at.getY() + 1;
        // Rotate two adjoining segments through the four quadrants. Never
        // send the distant half of the arena just to outline its edge.
        for (int quadrant = 0; quadrant < 4; quadrant++) {
            segment(player, quadrant, px, pz, y, half, -corner, half, corner);
            segment(player, quadrant, px, pz, y, half, corner, corner, half);
            double oldX = px;
            px = pz;
            pz = -oldX;
        }
    }

    private void segment(Player viewer, int quadrant, double px, double pz, double y,
                         double ax, double az, double bx, double bz) {
        if (px < Math.min(ax, bx) - 24 || px > Math.max(ax, bx) + 24
                || pz < az - 24 || pz > bz + 24) return;
        int count = (int) Math.ceil(Math.hypot(bx - ax, bz - az) / 1.5);
        for (int i = 0; i < count; i++) {
            double u = ax + (bx - ax) * i / count;
            double v = az + (bz - az) * i / count;
            if ((px - u) * (px - u) + (pz - v) * (pz - v) > 24 * 24) continue;
            double dx = switch (quadrant) { case 0 -> u; case 1 -> -v; case 2 -> -u; default -> v; };
            double dz = switch (quadrant) { case 0 -> v; case 1 -> u; case 2 -> -v; default -> -u; };
            viewer.spawnParticle(Particle.DUST, x + dx, y, z + dz, 3, .03, .75, .03, 0, BLUE);
        }
    }
}
