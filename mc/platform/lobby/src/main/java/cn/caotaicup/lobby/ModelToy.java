package cn.caotaicup.lobby;

import cn.caotaicup.core.CaotaiCupCore;
import net.kyori.adventure.text.Component;
import net.kyori.adventure.text.format.NamedTextColor;
import org.bukkit.FluidCollisionMode;
import org.bukkit.Location;
import org.bukkit.Material;
import org.bukkit.Particle;
import org.bukkit.Sound;
import org.bukkit.entity.Player;
import org.bukkit.util.Vector;

/** Steer by aiming at the ground. The toys never acquire a rider or touch the player's inventory. */
final class ModelToy implements LobbyToys.Toy {
    enum Kind { RACER, PUPPY }
    private enum Fetch { FOLLOW, THROW, CHASE, RETURN }
    private final CaotaiCupCore core;
    private final Player owner;
    private final Kind kind;
    private final ToyModel model;
    private final Location start;
    private Location position;
    private Location target;
    private int age;
    private int score;
    private int boost;
    private int blocked;
    private int thrown;
    private Fetch state = Fetch.FOLLOW;

    ModelToy(CaotaiCupLobby plugin, CaotaiCupCore core, Player owner, Kind kind) {
        this.core = core;
        this.owner = owner;
        this.kind = kind;
        this.model = new ToyModel(plugin, owner);
        start = owner.getLocation();
    }

    boolean spawn() {
        for (int i = 0; i < 8; i++) {
            Location point = start.clone().add(direction(start.getYaw() + i * 45).multiply(1.8));
            if (kind == Kind.RACER) {
                position = road(point);
                if (position == null) continue;
                target = nextStar();
                if (target == null) continue;
                position.setDirection(to(position, target).setY(0));
                model.car(position);
                model.prop(target, Material.NETHER_STAR);
                hint("看向地面开车，左键加速，收集三颗星");
            } else {
                position = point.add(0, .46, 0);
                if (!air(position) || !owner.hasLineOfSight(position)) continue;
                position.setDirection(to(position, start).setY(0));
                model.puppy(position);
                hint("朝空地按左键，橘子会叼回骨头");
                sound(Sound.ENTITY_WOLF_AMBIENT, 1.5f);
            }
            return true;
        }
        return false;
    }

    private static Vector direction(double yaw) {
        double angle = Math.toRadians(yaw);
        return new Vector(-Math.sin(angle), 0, Math.cos(angle));
    }

    private static Vector to(Location a, Location b) {
        return b.toVector().subtract(a.toVector());
    }

    private static boolean loaded(Location point) {
        return point.getWorld().isChunkLoaded(point.getBlockX() >> 4, point.getBlockZ() >> 4);
    }

    private static boolean air(Location point) {
        if (!loaded(point)) return false;
        return point.getBlock().isPassable() && point.clone().add(0, .81, 0).getBlock().isPassable();
    }

    private static Location road(Location point) {
        if (!loaded(point)) return null;
        var floor = point.getWorld().rayTraceBlocks(point.clone().add(0, .68, 0), new Vector(0, -1, 0),
                1.51, FluidCollisionMode.NEVER, true);
        if (floor == null || floor.getHitBlockFace() != org.bukkit.block.BlockFace.UP) return null;
        var base = floor.getHitPosition().toLocation(point.getWorld()).add(0, .025, 0);
        for (double dx : new double[]{-.32, .32}) {
            for (double dz : new double[]{-.32, .32}) {
                Location corner = base.clone().add(dx, .06, dz);
                if (!loaded(corner) || !corner.getBlock().isPassable()) return null;
            }
        }
        return base;
    }

    private static boolean clear(Location from, Location end) {
        Vector delta = to(from, end);
        if (delta.lengthSquared() < .0001) return true;
        return loaded(end) && from.getWorld().rayTraceBlocks(from, delta, delta.length(),
                FluidCollisionMode.NEVER, true) == null;
    }

    private Location nextStar() {
        // Every target must have a clear route from the car and be visible from the driver's eyes.
        for (int i = 0; i < 16; i++) {
            double angle = start.getYaw() + 125 * score + i * 45;
            Location candidate = road(position.clone().add(direction(angle).multiply(i < 8 ? 3.6 : 2.2)));
            if (candidate == null || candidate.distanceSquared(start) > 11 * 11) continue;
            if (!owner.hasLineOfSight(candidate) || !drivable(candidate)) continue;
            candidate.add(0, .61, 0);
            if (owner.hasLineOfSight(candidate) && clear(position.clone().add(0, .44, 0), candidate)) return candidate;
        }
        return null;
    }

    private boolean drivable(Location goal) {
        // A ray at lamp height can see across a drop or a fence corner that the chassis cannot pass.
        Vector path = to(position, goal).setY(0);
        int samples = (int) Math.ceil(path.length() / .13);
        Vector step = path.multiply(1.0 / samples);
        Location point = position.clone();
        for (int i = 0; i < samples; i++) {
            point = road(point.add(step));
            if (point == null) return false;
        }
        return Math.abs(point.getY() - goal.getY()) < .1;
    }

    private void hint(String text) { owner.sendActionBar(Component.text(text, NamedTextColor.AQUA)); }

    private void sound(Sound sound, float pitch) {
        if (core.volume(owner) > 0) owner.playSound(owner.getLocation(), sound, .55f * core.volume(owner), pitch);
    }

    private void reward() {
        score++;
        sound(Sound.ENTITY_EXPERIENCE_ORB_PICKUP, 1.15f + .18f * Math.min(4, score));
        owner.spawnParticle(Particle.FIREWORK, position.clone().add(0, .59, 0), 11, .24, .13, .24, .07);
    }

    private boolean drive() {
        if (age > 600) {
            hint("收集了 " + score + " 颗星");
            return false;
        }
        var eye = owner.getEyeLocation();
        Vector ray = eye.getDirection();
        var hit = eye.getWorld().rayTraceBlocks(eye, ray, 12, FluidCollisionMode.NEVER, true);
        var goal = hit == null ? eye.add(ray.multiply(12)) : hit.getHitPosition().toLocation(eye.getWorld());
        Vector delta = to(position, goal).setY(0);
        if (delta.lengthSquared() > .05) {
            double distance = Math.min(delta.length(), boost > 0 ? .72 : .35);
            delta.normalize();
            Location from = position;
            // Substeps prevent the boost from jumping over a wall or narrow gap.
            for (int i = 0; i < 3; i++) {
                var point = position.clone().add(delta.clone().multiply(distance / 3));
                if (point.distanceSquared(start) > 12 * 12) break;
                var next = road(point);
                if (next == null) break;
                position = next;
            }
            if (position != from) position.setDirection(delta);
            if (boost > 0) owner.spawnParticle(Particle.CLOUD, from.clone().add(0, .18, 0), 2, .05, 0, .05, .01);
        }
        if (boost > 0) boost -= 2;
        if (to(position, target).setY(0).lengthSquared() < .62 * .62 && Math.abs(position.getY() - target.getY()) < 1.25) {
            reward();
            if (score == 3) {
                hint("三颗星到手！用时 " + age / 20.0 + " 秒");
                return false;
            }
            hint("已经收集 " + score + " 颗星");
            target = nextStar();
            if (target == null) {
                hint("前面没路了，换块空地再试");
                return false;
            }
        }
        return model.pose(position, target.clone().add(0, .12 * Math.sin(age * .16), 0));
    }

    private boolean fetch() {
        if (age > 1200) return false;
        Location master = owner.getLocation();
        Vector forward = direction(master.getYaw());
        var follow = master.clone().add(forward.clone().multiply(1.45)).add(0, .52, 0);
        if (state == Fetch.THROW && age - thrown >= 12) state = Fetch.CHASE;
        Location destination = state == Fetch.CHASE ? target : follow;
        Vector delta = to(position, destination);
        double distance = delta.length();
        if (distance > .21) {
            double step = Math.min(distance, state == Fetch.FOLLOW ? .36 : .58);
            var next = position.clone().add(delta.normalize().multiply(step));
            if (air(next) && clear(position, next)) {
                position = next;
                blocked = 0;
            } else if (++blocked > 25) {
                hint("橘子被挡住了，换块空地再叫它吧");
                return false;
            }
        } else {
            blocked = 0;
            if (state == Fetch.CHASE) {
                state = Fetch.RETURN;
                sound(Sound.ENTITY_WOLF_PANT, 1.35f);
            } else if (state == Fetch.RETURN) {
                state = Fetch.FOLLOW;
                reward();
                model.removeProp();
                hint("橘子叼回了第 " + score + " 根骨头");
                owner.spawnParticle(Particle.HEART, position.clone().add(0, .95, 0), 3, .1, .1, .1, 0);
            }
        }
        Vector facing = distance > .21 ? delta : to(position, master);
        facing.setY(0);
        if (facing.lengthSquared() > .001) position.setDirection(facing);
        var body = position.clone().add(0, .07 * Math.sin(age * .36), 0);
        Location bone = null;
        if (state == Fetch.THROW) {
            double t = (age - thrown) / 12.0;
            var hand = owner.getEyeLocation();
            bone = hand.clone().add(to(hand, target).multiply(t)).add(0, .6 * Math.sin(t * Math.PI), 0);
        } else if (state == Fetch.CHASE) bone = target;
        else if (state == Fetch.RETURN) bone = body.clone().add(body.getDirection().multiply(.59)).add(0, .31, 0);
        return model.pose(body, bone);
    }

    @Override public void swing() {
        if (kind == Kind.RACER) {
            if (boost <= 0) {
                boost = 8;
                sound(Sound.ENTITY_BREEZE_SHOOT, 1.6f);
            }
        } else if (state == Fetch.FOLLOW) {
            Location eye = owner.getEyeLocation();
            Vector ray = eye.getDirection();
            var hit = eye.getWorld().rayTraceBlocks(eye, ray, 6, FluidCollisionMode.NEVER, true);
            double length = hit == null ? 6 : eye.toVector().distance(hit.getHitPosition()) - .55;
            var landing = eye.clone().add(ray.multiply(length));
            if (length < 2 || !air(landing) || !clear(position, landing)) {
                hint("对准前方空地再扔");
                return;
            }
            target = landing;
            thrown = age;
            state = Fetch.THROW;
            model.prop(eye, Material.BONE);
            sound(Sound.ENTITY_SNOWBALL_THROW, 1.45f);
        }
    }

    @Override public boolean advance() {
        if (owner.isSneaking() || owner.getWorld() != start.getWorld() || core.visuals(owner) == 0
                || owner.getLocation().distanceSquared(position) > 14 * 14) return false;
        if (++age % 2 != 0) return true;
        return kind == Kind.RACER ? drive() : fetch();
    }

    @Override public void close() { model.clear(); }
}
