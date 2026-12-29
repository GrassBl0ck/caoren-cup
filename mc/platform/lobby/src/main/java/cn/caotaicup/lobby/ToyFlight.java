package cn.caotaicup.lobby;

import cn.caotaicup.core.CaotaiCupCore;
import java.util.ArrayList;
import java.util.List;
import net.kyori.adventure.text.Component;
import net.kyori.adventure.text.format.NamedTextColor;
import org.bukkit.Color;
import org.bukkit.FluidCollisionMode;
import org.bukkit.Location;
import org.bukkit.Particle;
import org.bukkit.Sound;
import org.bukkit.entity.Player;
import org.bukkit.util.Vector;

/** No projectiles, world edits, equipment or flight permissions. Only the glider's owner moves. */
final class ToyFlight implements LobbyToys.Toy {
    enum Kind { CONFETTI, BUBBLES, GLIDE }

    private static final Color[] COLOURS = {
            Color.fromRGB(255, 74, 100), Color.fromRGB(80, 237, 201), Color.YELLOW, Color.FUCHSIA, Color.AQUA
    };
    private static final int BUBBLES = 5;
    private final CaotaiCupCore core;
    private final Kind kind;
    private final Player player;
    private final Location source;
    private final Vector right;
    private final Location burst;
    private final List<Location> bubbles = new ArrayList<>();
    private int age;
    private int lastSwing = -1;

    ToyFlight(CaotaiCupCore core, Player player, Kind kind) {
        this.core = core;
        this.player = player;
        this.kind = kind;
        source = player.getEyeLocation();
        Vector direction = source.getDirection();
        right = right(source);
        double reach = kind == Kind.CONFETTI ? 6 : 3.7;
        var trace = source.getWorld().rayTraceBlocks(source, direction, reach, FluidCollisionMode.NEVER, true);
        if (trace != null) reach = Math.max(.25, trace.getHitPosition().distance(source.toVector()) - .42);
        burst = source.clone().add(direction.multiply(reach));
        switch (kind) {
            case CONFETTI -> sound(Sound.ENTITY_FIREWORK_ROCKET_LAUNCH, 1.42f);
            case BUBBLES -> {
                for (int i = 0; i < BUBBLES; i++) {
                    Location point = burst.clone().add(right.clone().multiply((i - 2) * .78))
                            .add(0, -.46 + (i % 2) * .6, 0);
                    bubbles.add(point);
                }
                sound(Sound.BLOCK_BUBBLE_COLUMN_UPWARDS_AMBIENT, 1.6f);
                player.sendActionBar(Component.text("对准泡泡按左键戳破", NamedTextColor.AQUA));
            }
            case GLIDE -> {
                player.setVelocity(heading(source).multiply(.43).setY(.48));
                sound(Sound.ENTITY_BREEZE_JUMP, 1.16f);
            }
        }
    }

    private static Vector heading(Location from) {
        double yaw = Math.toRadians(from.getYaw());
        return new Vector(-Math.sin(yaw), 0, Math.cos(yaw));
    }

    private static Vector right(Location from) {
        double yaw = Math.toRadians(from.getYaw());
        return new Vector(Math.cos(yaw), 0, Math.sin(yaw));
    }

    private void sound(Sound sound, float pitch) {
        float volume = core.volume(player);
        if (volume > 0) player.playSound(player.getLocation(), sound, volume * .65f, pitch);
    }

    private List<Player> viewers(Location center) {
        List<Player> audience = new ArrayList<>();
        for (var viewer : center.getWorld().getNearbyPlayers(center, 16)) {
            if (core.visuals(viewer) == 0) continue;
            if (viewer != player && (!viewer.canSee(player) || player.isInvisible() || !viewer.hasLineOfSight(center))) continue;
            audience.add(viewer);
        }
        return audience;
    }

    @Override public boolean advance() {
        if (player.getWorld() != source.getWorld() || player.isDead() || player.isSneaking()) return false;
        age++;
        return switch (kind) {
            case CONFETTI -> confetti();
            case GLIDE -> glide();
            case BUBBLES -> bubbles();
        };
    }

    private static void dust(Player viewer, Location point, Color color, float size) {
        viewer.spawnParticle(Particle.DUST, point, 1, 0, 0, 0, 0, new Particle.DustOptions(color, size));
    }

    private boolean confetti() {
        if (age <= 7) {
            var position = source.clone().add(burst.clone().subtract(source).toVector().multiply(age / 7.0));
            for (Player viewer : viewers(position)) {
                viewer.spawnParticle(Particle.END_ROD, position, 3, .04, .04, .04, .01);
            }
            return true;
        }
        if (age == 8) sound(Sound.ENTITY_FIREWORK_ROCKET_BLAST, 1.42f);
        if (age % 2 == 0) {
            double t = (age - 8) / 24.0;
            for (var viewer : viewers(burst)) {
                int detail = core.visuals(viewer);
                if (age == 8) viewer.spawnParticle(Particle.FIREWORK, burst, 12 * detail, .21, .2, .21, .18);
                for (int i = 0; i < 6 * detail; i++) {
                    double a = i * 2.4 + Math.sin(t * 6) * .14;
                    double radius = (i % 3 + 2) * t;
                    var confetti = burst.clone().add(Math.cos(a) * radius, t * (3 + i % 4 - 6 * t), Math.sin(a) * radius);
                    dust(viewer, confetti, COLOURS[i % COLOURS.length], 1.26f);
                }
            }
        }
        return age < 32;
    }

    private boolean glide() {
        if (age >= 40 || player.isFlying() || player.isInsideVehicle() || player.isInWater()) return false;
        if (age > 6 && player.isOnGround()) return false;
        var location = player.getLocation();
        var forward = heading(location);
        // Respect full collision boxes and let normal gravity take over when steering ends.
        if (player.collidesAt(location.clone().add(forward.clone().multiply(.63)))) return false;
        if (age > 5) {
            var steering = forward.clone().multiply(.52);
            steering.setY(Math.clamp(player.getVelocity().getY(), -.095, .14));
            player.setVelocity(steering);
        }
        if (age % 2 == 0) {
            var wing = right(location);
            var center = location.add(0, 1.16, 0).subtract(forward.multiply(.52));
            for (var viewer : viewers(center)) {
                int detail = core.visuals(viewer);
                for (int side : new int[]{-1, 1}) {
                    for (int i = 1; i <= detail * 2; i++) {
                        double spread = .35 + .43 * i;
                        var point = center.clone().add(wing.clone().multiply(side * spread))
                                .add(0, spread * Math.sin(age * .38) * .24, 0);
                        dust(viewer, point, i % 2 == 0 ? Color.AQUA : Color.WHITE, 1.2f);
                    }
                }
            }
        }
        return true;
    }

    private boolean bubbles() {
        if (bubbles.isEmpty() || player.getLocation().distanceSquared(burst) > 14 * 14) return false;
        if (age > 120) {
            int popped = BUBBLES - bubbles.size();
            player.sendActionBar(Component.text("时间到，戳破了 " + popped + " 个泡泡", NamedTextColor.AQUA));
            return false;
        }
        if (age % 4 != 0) return true;
        var nearby = viewers(burst);
        for (var point : bubbles) {
            point.add(0, .046, 0);
            for (Player viewer : nearby) {
                int detail = core.visuals(viewer);
                if (detail == 1 && viewer != player) {
                    viewer.spawnParticle(Particle.BUBBLE_POP, point, 2, .14, .14, .14, .01);
                    continue;
                }
                for (int dot = 0; dot < 8; dot++) {
                    double a = Math.PI * dot / 4;
                    var pos = point.clone().add(right.clone().multiply(.29 * Math.cos(a))).add(0, .29 * Math.sin(a), 0);
                    dust(viewer, pos, dot == 1 ? Color.WHITE : dot < 4 ? Color.AQUA : Color.fromRGB(187, 150, 255), .7f);
                }
            }
        }
        return true;
    }

    @Override public void swing() {
        if (kind != Kind.BUBBLES || age == lastSwing || bubbles.isEmpty()) return;
        lastSwing = age;
        var eye = player.getEyeLocation();
        var direction = eye.getDirection();
        Location nearest = null;
        double best = 12;
        for (var point : bubbles) {
            var delta = point.toVector().subtract(eye.toVector());
            double distance = delta.dot(direction);
            if (distance < 0 || distance >= best || delta.lengthSquared() - distance * distance > .42 * .42) continue;
            if (!player.hasLineOfSight(point)) continue;
            nearest = point;
            best = distance;
        }
        if (nearest == null) return;
        bubbles.remove(nearest);
        for (var viewer : viewers(nearest)) {
            viewer.spawnParticle(Particle.BUBBLE_POP, nearest, 12, .19, .19, .19, .06);
            viewer.spawnParticle(Particle.FIREWORK, nearest, 5, .13, .13, .13, .05);
        }
        sound(Sound.BLOCK_BUBBLE_COLUMN_BUBBLE_POP, 1.65f - bubbles.size() * .18f);
        String line = bubbles.isEmpty() ? "全部戳破！" : "戳破 " + (BUBBLES - bubbles.size()) + " / " + BUBBLES;
        player.sendActionBar(Component.text(line, NamedTextColor.AQUA));
    }
}
