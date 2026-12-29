package cn.caotaicup.ricochet;

import cn.caotaicup.arena.Objective;
import cn.caotaicup.arena.Orb;
import cn.caotaicup.arena.StagePlugin;
import cn.caotaicup.venue.MapVote;
import cn.caotaicup.venue.Skyline;
import java.util.ArrayList;
import java.util.HashMap;
import java.util.List;
import java.util.Map;
import java.util.UUID;
import org.bukkit.FluidCollisionMode;
import org.bukkit.Location;
import org.bukkit.Material;
import org.bukkit.Particle;
import org.bukkit.Sound;
import org.bukkit.entity.Player;
import org.bukkit.util.BoundingBox;
import org.bukkit.util.Vector;
import static net.kyori.adventure.text.format.NamedTextColor.*;

public final class RicochetPlugin extends StagePlugin {
    private final List<Shot> shots = new ArrayList<>();
    private final List<Target> targets = new ArrayList<>();
    private final Map<UUID, Integer> loaded = new HashMap<>();
    private final Map<UUID, Integer> previews = new HashMap<>();

    private record Target(Location center, Orb orb, boolean bank) {}
    private record Wall(Location at, Vector reflected, Material material) {}
    private static final double RADIUS = .18;

    private final class Shot {
        final Player owner;
        final Orb orb;
        final int expires;
        Location at;
        Vector velocity;
        int bounces;
        int waitUntil;

        Shot(Player p) {
            owner = p;
            at = p.getEyeLocation();
            velocity = at.getDirection().multiply(1.2);
            orb = new Orb(at, Material.SEA_LANTERN, (float)(RADIUS * 2));
            expires = elapsed() + 100;
        }

        boolean step(List<Player> players) {
            if (!active(owner.getUniqueId()) || elapsed() > expires) return false;
            if (waitUntil > elapsed()) return true;
            orb.skin(Material.SEA_LANTERN);
            Wall contact = wall(at, velocity, velocity.length());
            Location end = contact == null ? at.clone().add(velocity) : contact.at;
            Vector travel = end.clone().subtract(at).toVector();
            double length = travel.length();
            if (length > .0001 && hit(this, travel.multiply(1 / length), length, players)) return false;
            if (contact != null) {
                if (++bounces > 4) return false;
                velocity = contact.reflected;
                waitUntil = elapsed() + Bank.delay(contact.material);
                if (waitUntil > elapsed()) orb.skin(Material.AMETHYST_BLOCK);
                sound(end, Sound.BLOCK_AMETHYST_BLOCK_HIT, contact.material == Material.PURPLE_CONCRETE ? .55f : 1.55f);
                world().spawnParticle(Particle.CRIT, end, 5, .09, .09, .09, .04);
            }
            if (end.getY() > FLOOR + 11 || end.getY() < FLOOR) return false;
            trail(Particle.ELECTRIC_SPARK, at, end, .38);
            orb.move(end);
            at = end;
            return true;
        }
    }

    public RicochetPlugin() {
        super("ricochet", "弹射竞技", Material.PRISMARINE_SHARD, Objective.POINTS,
                "左键预览弹道，右键发射。", "直接打中得一分，借墙反弹打中得两分。",
                """
                隔墙怎么打？

                对准侧墙按左键，
                白点会画出反弹路线。
                调整角度，按右键发射。

                直接命中得一分，
                反弹命中得两分。
                最多能反弹四次。""",
                """
                认准两种墙

                橙墙让球加速。
                紫墙留住球片刻，
                再把它弹出去。

                练习时先打直射靶，
                再瞄侧墙中间，
                绕过挡板打反弹靶。""");
    }

    @Override protected MapVote.Option[] venues() {
        return new MapVote.Option[]{
                new MapVote.Option("回声球馆", "橙墙加速，紫墙稍后弹出", Material.AMETHYST_BLOCK, Skyline.Style.METRO),
                new MapVote.Option("双轨车站", "从两条短墙之间穿过", Material.RAIL, Skyline.Style.TURBINE),
                new MapVote.Option("折光长廊", "两翼多了柱子，小心回头球", Material.SEA_LANTERN, Skyline.Style.FROST)
        };
    }

    @Override protected void buildArena() {
        for (int x = -15; x <= 15; x++) for (int z = -12; z <= 12; z++) {
            int a = Math.abs(x), b = Math.abs(z);
            boolean outer = a == 15 || b == 12;
            boolean obstacle = switch (layout()) {
                case 1 -> a == 2 && b <= 3;
                case 2 -> x == 0 && b <= 4 || a == 5 && b == 2;
                default -> x == 0 && b <= 4;
            };
            block(x, FLOOR, z, (x == 0 || z == 0) ? Material.SEA_LANTERN
                    : layout() == 1 ? Material.SMOOTH_QUARTZ : Material.DARK_PRISMARINE);
            for (int h = 1; h <= 7; h++) {
                Material type = Material.AIR;
                if (outer) {
                    type = z == -12 ? Material.ORANGE_CONCRETE
                            : z == 12 ? Material.PURPLE_CONCRETE : Material.CUT_COPPER;
                    if (h == 7 || h == 4 && x == 0) type = Material.SEA_LANTERN;
                } else if (obstacle && h <= 4) {
                    type = h == 4 ? Material.SEA_LANTERN : Material.IRON_BLOCK;
                }
                block(x, FLOOR + h, z, type);
            }
        }
    }

    @Override protected void startGame() {
        if (practice()) {
            target(point(-9, FLOOR + 2.55, 0), true);
            target(point(6, FLOOR + 2.55, 6), false);
        }
    }

    private void target(Location at, boolean bank) {
        var display = new Orb(at, Material.TARGET, 1.36f);
        display.caption(bank ? "反弹靶" : "直射靶", bank ? GOLD : AQUA);
        targets.add(new Target(at, display, bank));
    }

    @Override protected void endGame() {
        for (Shot shot : shots) shot.orb.remove();
        for (Target target : targets) target.orb.remove();
        shots.clear();
        targets.clear();
        loaded.clear();
        previews.clear();
    }

    @Override protected void release(UUID id) {
        shots.removeIf(s -> {
            if (!id.equals(s.owner.getUniqueId())) return false;
            s.orb.remove();
            return true;
        });
    }

    // Use the same wall intersection for the preview and the live projectile.
    private Wall wall(Location at, Vector velocity, double distance) {
        var result = world().rayTraceBlocks(at, velocity, distance + RADIUS, FluidCollisionMode.NEVER, true);
        if (result == null || result.getHitBlockFace() == null || result.getHitBlock() == null) return null;
        Vector normal = result.getHitBlockFace().getDirection();
        Material type = result.getHitBlock().getType();
        Location contact = result.getHitPosition().toLocation(world()).add(normal.clone().multiply(RADIUS));
        return new Wall(contact, Bank.reflect(velocity, normal, type), type);
    }

    private void preview(Player p) {
        Location at = p.getEyeLocation();
        Vector direction = at.getDirection();
        for (int i = 0; i < 3; i++) {
            Wall wall = wall(at, direction, 34);
            if (wall == null) break;
            Vector offset = wall.at.clone().subtract(at).toVector();
            int n = Math.max(1, (int)(offset.length() * 2));
            offset.multiply(1.0 / n);
            for (int j = 0; j < n; j++) p.spawnParticle(Particle.END_ROD, at.add(offset), 1, 0, 0, 0, 0);
            at = wall.at;
            direction = wall.reflected;
        }
    }

    @Override protected void use(Player p, boolean left) {
        UUID id = p.getUniqueId();
        var timer = left ? previews : loaded;
        if (timer.getOrDefault(id, 0) > elapsed()) return;
        timer.put(id, elapsed() + (left ? 8 : 12));
        if (left) preview(p);
        else {
            shots.add(new Shot(p));
            sound(p.getLocation(), Sound.ENTITY_ARROW_SHOOT, 1.4f);
        }
    }

    private boolean hit(Shot shot, Vector direction, double length, List<Player> players) {
        int points = shot.bounces == 0 ? 1 : 2;
        Vector from = shot.at.toVector();
        Vector impact = null;
        if (practice()) {
            for (Target target : targets) {
                if (target.bank && shot.bounces == 0) continue;
                var box = BoundingBox.of(target.center, .68, .68, .68).expand(RADIUS);
                var ray = box.rayTrace(from, direction, length);
                if (ray == null && !box.contains(from)) continue;
                impact = target.center.toVector();
                break;
            }
        } else {
            Player victim = null;
            for (Player other : players) {
                if (other == shot.owner || protectedNow(other)) continue;
                var box = other.getBoundingBox().expand(RADIUS);
                var ray = box.rayTrace(from, direction, length);
                if (ray == null && !box.contains(from)) continue;
                victim = other;
                impact = box.contains(from) ? from : ray.getHitPosition();
                length = impact.distance(from);
            }
            if (victim != null) launch(victim, shot.owner.getUniqueId(), direction.clone().multiply(.44).setY(.23));
        }
        if (impact == null) return false;
        score(shot.owner, points);
        var at = impact.toLocation(world());
        world().spawnParticle(Particle.FIREWORK, at, 14, .22, .22, .22, .06);
        sound(at, Sound.BLOCK_NOTE_BLOCK_PLING, points == 1 ? 1.2f : 1.8f);
        return true;
    }

    @Override protected void update() {
        var players = fighters();
        shots.removeIf(shot -> {
            if (shot.step(players)) return false;
            shot.orb.remove();
            return true;
        });
    }

    @Override protected String status(Player player) {
        return loaded.getOrDefault(player.getUniqueId(), 0) > elapsed() ? "装填中" : "左键预览   右键发射";
    }
}
