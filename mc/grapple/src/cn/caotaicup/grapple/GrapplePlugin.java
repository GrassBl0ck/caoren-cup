package cn.caotaicup.grapple;

import cn.caotaicup.arena.Dummy;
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
import org.bukkit.util.Vector;

public final class GrapplePlugin extends StagePlugin {
    private final List<Location> anchors = new ArrayList<>();
    private final Map<UUID, Line> lines = new HashMap<>();
    private final Map<UUID, Integer> cooldown = new HashMap<>();
    private Dummy dummy;
    private Vector lastGate;
    private int gates;
    private record Line(Location anchor, int expires) {}

    public GrapplePlugin() {
        super("grapple", "飞钩大乱斗", Material.TRIPWIRE_HOOK, Objective.LIVES,
                "右键钩住金柱或对手，左键松钩或推人。", "把对手扯出平台，自己用飞钩荡回来。",
                """
                把对手扯下去

                隔着缺口瞄准对手，
                按右键把他拉过来。
                靠近时按左键推开他。

                瞄准金柱按右键，
                钩子会拉着你飞。
                松钩后还能向前滑行。""",
                """
                怎么荡回来？

                掉到平台下方时，
                找伸到下方的金柱。
                右键钩住它往上飞，
                左键松钩，向内落地。

                练习时试着穿过绿门，
                再去钩南瓜假人。""");
    }

    @Override protected MapVote.Option[] venues() {
        return new MapVote.Option[]{
                new MapVote.Option("悬索港", "缺口正对着绿门", Material.CHAINMAIL_BOOTS, Skyline.Style.HARBOR),
                new MapVote.Option("风车轮", "四条栈桥交叉穿过中心", Material.WIND_CHARGE, Skyline.Style.WIND),
                new MapVote.Option("云梯塔", "两条裂谷分开三座平台", Material.SCAFFOLDING, Skyline.Style.TURBINE)
        };
    }

    private int gateZ() { return switch (layout()) { case 1 -> 4; case 2 -> -4; default -> 0; }; }

    private Material terrain(int x, int z) {
        int a = Math.abs(x), b = Math.abs(z);
        if (Math.max(a,b) > 14 || a + b > 22) return Material.AIR;
        double r = Math.hypot(a, b);
        if (r > 7.8 && r < 10.2) return Material.WARPED_PLANKS;
        boolean gap = switch (layout()) {
            case 1 -> r < 8 && a >= 2 && b >= 2 || r > 10 && (a < 2 || b < 2);
            case 2 -> a >= 3 && a <= 5 && b < 12;
            default -> a <= 2 && b < 7 || b <= 1 && a > 11;
        };
        if (gap) return Material.AIR;
        if (a == 13 || b == 13 || a + b == 22) return Material.CUT_COPPER;
        return (a + b) % 5 == 0 ? Material.STRIPPED_SPRUCE_WOOD : Material.BIRCH_PLANKS;
    }

    @Override protected void buildArena() {
        anchors.clear();
        for (int x = -16; x <= 16; x++) for (int z = -16; z <= 16; z++) {
            boolean post = (Math.abs(x) == 16 && z == 0) || (Math.abs(z) == 16 && x == 0)
                    || Math.abs(x) == 10 && Math.abs(z) == 10;
            if (post) {
                for (int h = -4; h <= 9; h++) {
                    block(x, FLOOR + h, z, h == 8 ? Material.SEA_LANTERN : Material.GOLD_BLOCK);
                }
                anchors.add(point(x, FLOOR + 9.5, z));
            } else {
                block(x, FLOOR, z, terrain(x, z));
            }
        }
        for (int z = -7; z <= 7; z++) for (int h = 3; h <= 9; h++) {
            int span = Math.abs(z - gateZ());
            boolean frame = span == 3 || span < 3 && (h == 3 || h == 9);
            block(0, FLOOR + h, z, frame ? Material.LIME_STAINED_GLASS : Material.AIR);
        }
    }

    @Override protected void startGame() {
        if (practice()) dummy = new Dummy(point(7, FLOOR + 2, 4), "右键钩住我");
        gates = 0;
        lastGate = null;
    }

    @Override protected void endGame() {
        lines.clear();
        cooldown.clear();
        if (dummy != null) dummy.remove();
        dummy = null;
    }

    @Override protected void release(UUID id) {
        lines.remove(id);
        cooldown.remove(id);
        lastGate = null;
    }

    @Override protected void use(Player user, boolean left) {
        UUID id = user.getUniqueId();
        Location eye = user.getEyeLocation();
        if (lines.containsKey(id)) {
            if (!left) return; // Holding use sends another right-click every few ticks.
            lines.remove(id);
            cooldown.put(id, elapsed() + 4);
            sound(eye, Sound.BLOCK_CHAIN_BREAK, 1.2f);
            return;
        }
        if (cooldown.getOrDefault(id, 0) > elapsed()) return;
        cooldown.put(id, elapsed() + (left ? 13 : 6));
        double range = left ? 3.6 : 30;
        var hit = world().rayTraceBlocks(eye, eye.getDirection(), range, FluidCollisionMode.NEVER, true);
        double reach = hit == null ? range : hit.getHitPosition().distance(eye.toVector()) + .25;
        Player victim = null;
        Location target = null;
        for (Player p : fighters()) {
            if (p == user) continue;
            Location body = p.getLocation().add(0, 1, 0);
            if (!Orb.aimed(eye, body, reach, .95)) continue;
            victim = p;
            target = body;
            reach = body.distance(eye);
        }
        if (dummy != null && Orb.aimed(eye, dummy.at(), reach, 1)) target = dummy.at();
        if (target != null) {
            Vector force = horizontal(target.toVector().subtract(eye.toVector()));
            force.multiply(left ? 1.45 : -1.32).setY(left ? .58 : .44);
            if (victim != null) {
                if (!launch(victim, id, force)) { miss(user); return; }
            } else dummy.push(force);
            trail(Particle.CRIT, eye, target, .4);
            sound(target, Sound.ITEM_TRIDENT_RETURN, 1.3f);
            cooldown.put(id, elapsed() + 18);
            return;
        }
        if (left) { miss(user); return; }
        Location hook = null;
        if (hit != null && hit.getHitBlock() != null) {
            var b = hit.getHitBlock();
            if (Math.abs(b.getX()) <= 16 && Math.abs(b.getZ()) <= 16
                    && (b.getType() == Material.GOLD_BLOCK || b.getType() == Material.SEA_LANTERN))
                hook = point(b.getX(), FLOOR + 9.4, b.getZ());
        }
        for (Location anchor : anchors) {
            if (!Orb.aimed(eye, anchor, reach, 1.2)) continue;
            hook = anchor;
            reach = anchor.distance(eye);
        }
        if (hook == null) { miss(user); return; }
        lines.put(id, new Line(hook, elapsed() + 45));
        trail(Particle.END_ROD, eye, hook, .7);
        sound(eye, Sound.ITEM_CROSSBOW_SHOOT, 1.6f);
    }

    @Override protected void update() {
        if (dummy != null) dummy.move();
        for (Player p : fighters()) {
            Location at = p.getLocation();
            if (practice()) {
                Vector feet = at.toVector().setY(at.getY() - (FLOOR + 4));
                if (lastGate != null && Rope.through(lastGate, feet, gateZ())) {
                    gates++;
                    sound(at, Sound.BLOCK_NOTE_BLOCK_PLING, 1.6f);
                    world().spawnParticle(Particle.HAPPY_VILLAGER, at, 18, .6, .6, .6);
                }
                lastGate = feet;
            }
            var line = lines.get(p.getUniqueId());
            if (line == null) continue;
            Vector pull = line.anchor.toVector().subtract(at.toVector());
            if (pull.lengthSquared() < 2 || elapsed() >= line.expires) {
                lines.remove(p.getUniqueId());
                continue;
            }
            // Clear the lip before climbing. Pulling vertically under a solid
            // overhang would trap a falling player against the underside.
            if (at.getY() < FLOOR && Math.max(Math.abs(at.getX() - .5), Math.abs(at.getZ() - .5)) < 14.9)
                pull.setY(1.1);
            Vector next = Rope.swing(p.getVelocity(), pull);
            if (at.getY() < FLOOR) next.setY(Math.max(-.08, next.getY()));
            p.setVelocity(next);
            p.setFallDistance(0);
            if (elapsed() % 2 == 0) trail(Particle.END_ROD, p.getEyeLocation(), line.anchor, .7);
        }
    }

    @Override protected String status(Player p) {
        if (lines.containsKey(p.getUniqueId())) return "左键松钩";
        if (cooldown.getOrDefault(p.getUniqueId(), 0) > elapsed()) return "收钩中";
        if (p.getLocation().getY() < FLOOR) return "右键钩住外侧金柱";
        return practice() ? "右键钩金柱或假人   穿过绿门 " + gates + " 次" : "右键出钩   左键推人";
    }
}
