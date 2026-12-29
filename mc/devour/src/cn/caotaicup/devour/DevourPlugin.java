package cn.caotaicup.devour;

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
import org.bukkit.NamespacedKey;
import org.bukkit.Particle;
import org.bukkit.Sound;
import org.bukkit.attribute.Attribute;
import org.bukkit.attribute.AttributeModifier;
import org.bukkit.entity.Player;
import org.bukkit.util.BoundingBox;
import org.bukkit.util.Vector;

public final class DevourPlugin extends StagePlugin {
    private static final NamespacedKey SIZE = new NamespacedKey("caotaicup", "devour_size");
    private final Map<UUID, Body> bodies = new HashMap<>();
    private final List<Seed> seeds = new ArrayList<>();
    private Dummy dummy;

    private static final class Body {
        final Player owner;
        final Mass mass = new Mass();
        Location previous;
        int nextEat, nextShot, nextCrash, dashing;

        Body(Player p) {
            owner = p;
            previous = p.getLocation();
        }

        void reset() {
            owner.getAttribute(Attribute.SCALE).removeModifier(SIZE);
            owner.getAttribute(Attribute.MOVEMENT_SPEED).removeModifier(SIZE);
        }

        void resize() {
            reset();
            if (mass.amount() == 0) return;
            owner.getAttribute(Attribute.SCALE).addTransientModifier(new AttributeModifier(SIZE, mass.scale() - 1,
                    AttributeModifier.Operation.ADD_SCALAR));
            owner.getAttribute(Attribute.MOVEMENT_SPEED).addTransientModifier(new AttributeModifier(SIZE,
                    -mass.amount() * .026, AttributeModifier.Operation.ADD_SCALAR));
        }
    }

    private final class Seed {
        final Player shooter;
        final Orb model;
        final Location at;
        final Vector speed;
        final int expires;

        Seed(Player p, Vector aim) {
            shooter = p;
            at = p.getEyeLocation();
            speed = aim.clone().multiply(1.04);
            expires = elapsed() + 35;
            model = new Orb(at, food(), .43f);
        }

        boolean step(List<Player> players) {
            if (elapsed() >= expires) return false;
            var wall = world().rayTraceBlocks(at, speed, speed.length(), FluidCollisionMode.NEVER, true);
            double reach = wall == null ? speed.length() : wall.getHitPosition().distance(at.toVector());
            Vector direction = speed.clone().normalize();
            Vector start = at.toVector();
            if (dummy != null && BoundingBox.of(dummy.at(), .6, .95, .6).rayTrace(start, direction, reach) != null) {
                dummy.push(speed.clone().setY(.5));
                return false;
            }
            for (Player other : players) {
                if (other == shooter || protectedNow(other)) continue;
                var box = other.getBoundingBox().expand(.2);
                if (!box.contains(start) && box.rayTrace(start, direction, reach) == null) continue;
                launch(other, shooter.getUniqueId(), speed.clone().setY(.48));
                return false;
            }
            if (wall != null) return false;
            at.add(speed);
            speed.setY(speed.getY() - .036);
            model.move(at);
            return true;
        }
    }

    public DevourPlugin() {
        super("devour", "方块吞噬者", Material.IRON_SHOVEL, Objective.LIVES,
                "左键吃方块，右键喷射，蹲下右键冲刺。", "吃大自己，把对手撞下平台。",
                """
                越大撞得越远

                左键吃掉西瓜、蜜脾块
                或红色疣块。
                每吃一块长大一点。
                变大后撞人更有力，
                但转弯会慢一些。

                蹲下按右键向前冲，
                会消耗两块。""",
                """
                反向喷射也能救命

                按右键吐出一块，
                既能打人，
                自己也会向后退。

                快掉下去时，
                背对平台，朝斜下方
                按右键把自己弹回来。
                别把脚下吃空了！""");
    }

    @Override protected MapVote.Option[] venues() {
        return new MapVote.Option[]{
                new MapVote.Option("夏日瓜田", "西瓜排成一圈圈矮墙", Material.MELON, Skyline.Style.LOTUS),
                new MapVote.Option("蜂蜜工坊", "蜜脾块围着四条通路", Material.HONEYCOMB_BLOCK, Skyline.Style.TURBINE),
                new MapVote.Option("红树林", "吃穿红色疣块开条路", Material.NETHER_WART_BLOCK, Skyline.Style.SHRINE)
        };
    }

    private Material food() {
        return switch (layout()) {
            case 1 -> Material.HONEYCOMB_BLOCK;
            case 2 -> Material.NETHER_WART_BLOCK;
            default -> Material.MELON;
        };
    }

    @Override protected void buildArena() {
        for (int x = -15; x <= 15; x++) for (int z = -15; z <= 15; z++) {
            int a = Math.abs(x), b = Math.abs(z);
            int outer = Math.max(a, b), inner = Math.min(a, b);
            double r = Math.hypot(x, z);
            boolean inside = r < 15.5;
            boolean spawn = r >= 7.5 && r < 10.5;
            Material tile = !inside ? Material.AIR : spawn ? Material.BAMBOO_PLANKS
                    : r < 2.1 ? Material.SEA_LANTERN : food();
            block(x, FLOOR, z, tile);
            int height = 0;
            if (inside && !spawn) {
                height = switch (layout()) {
                    case 1 -> inner > 0 && (a % 4 == 2 || b % 4 == 2) ? 2 : 0;
                    case 2 -> (a + 2 * b) % 5 <= 1 && outer >= 3 ? 2 : 0;
                    default -> (outer == 5 || outer == 12) && inner != 3 ? 1 : 0;
                };
            }
            for (int h = 1; h <= 2; h++) block(x, FLOOR + h, z, height >= h ? food() : Material.AIR);
        }
    }

    private Body body(Player p) {
        return bodies.computeIfAbsent(p.getUniqueId(), key -> new Body(p));
    }

    @Override protected void startGame() {
        if (practice()) dummy = new Dummy(point(7, FLOOR + 2, 4), "跑过来撞我");
        for (Player player : fighters()) body(player).reset();
    }

    @Override protected void release(UUID id) {
        var old = bodies.remove(id);
        if (old != null) old.reset();
        seeds.removeIf(seed -> {
            if (!seed.shooter.getUniqueId().equals(id)) return false;
            seed.model.remove();
            return true;
        });
    }

    @Override protected void endGame() {
        bodies.values().forEach(Body::reset);
        bodies.clear();
        seeds.forEach(seed -> seed.model.remove());
        seeds.clear();
        if (dummy != null) dummy.remove();
        dummy = null;
    }

    @Override protected void use(Player player, boolean left) {
        Body body = body(player);
        if (left) {
            if (body.nextEat > elapsed()) return;
            body.nextEat = elapsed() + 5;
            var block = player.getTargetBlockExact(6);
            if (block == null || block.getType() != food() || block.getY() < FLOOR || block.getY() > FLOOR + 2
                    || Math.hypot(block.getX(), block.getZ()) >= 15.5 || !body.mass.eat()) {
                miss(player);
                return;
            }
            block.setType(Material.AIR, false);
            body.resize();
            world().spawnParticle(Particle.HAPPY_VILLAGER, block.getLocation().add(.5,.5,.5), 9, .25,.25,.25);
            sound(player.getLocation(), Sound.ENTITY_GENERIC_EAT, 1.42f);
            return;
        }
        if (body.nextShot > elapsed()) return;
        boolean sprint = player.isSneaking();
        if (!body.mass.spend(sprint ? 2 : 1)) { miss(player); return; }
        body.nextShot = elapsed() + 8;
        body.resize();
        Vector aim = player.getEyeLocation().getDirection();
        if (sprint) {
            body.dashing = elapsed() + 8;
            launch(player, player.getUniqueId(), horizontal(aim).multiply(1.6).setY(.41));
            sound(player.getLocation(), Sound.ENTITY_BREEZE_SHOOT, 1.45f);
        } else {
            seeds.add(new Seed(player, aim));
            launch(player, player.getUniqueId(), Mass.recoil(aim));
            sound(player.getLocation(), Sound.ENTITY_SNOWBALL_THROW, .72f);
        }
    }

    private static Vector steering(Player p) {
        var keys = p.getCurrentInput();
        double forward = (keys.isForward() ? 1 : 0) - (keys.isBackward() ? 1 : 0);
        double side = (keys.isRight() ? 1 : 0) - (keys.isLeft() ? 1 : 0);
        double yaw = Math.toRadians(p.getLocation().getYaw());
        return horizontal(new Vector(-side,0,forward).rotateAroundY(-yaw));
    }

    private void move(Body body, List<Player> players) {
        Player p = body.owner;
        Location now = p.getLocation();
        Vector direction = now.toVector().subtract(body.previous.toVector()).setY(0);
        body.previous = now;
        boolean sprint = body.dashing > elapsed();
        if (!sprint && body.mass.amount() > 0 && grounded(p)) {
            Vector extra = body.mass.steer(steering(p));
            if (extra.lengthSquared() > .0001 && p.getVelocity().lengthSquared() < .3)
                p.setVelocity(p.getVelocity().add(extra));
        }
        if (body.nextCrash > elapsed() || (!sprint && direction.lengthSquared() < .0225)) return;
        if (sprint) direction = p.getEyeLocation().getDirection();
        direction = horizontal(direction);
        double reach = body.mass.scale() * .45 + .74;
        Vector force = direction.clone().multiply(body.mass.impact() + (sprint ? .78 : 0)).setY(.56);
        for (Player other : players) {
            if (p == other || protectedNow(other)) continue;
            Vector delta = other.getLocation().subtract(now).toVector();
            if (delta.length() > reach + other.getWidth() * .5 || delta.dot(direction) <= 0) continue;
            if (launch(other, p.getUniqueId(), force)) {
                body.nextCrash = elapsed() + 14;
                sound(now, Sound.ENTITY_PLAYER_ATTACK_KNOCKBACK, .82f);
                return;
            }
        }
        if (dummy != null) {
            Vector delta = dummy.at().clone().subtract(now).toVector().setY(dummy.at().getY() - now.getY() - 1);
            if (delta.length() <= reach + .5 && delta.dot(direction) > 0) {
                dummy.push(force);
                body.nextCrash = elapsed() + 14;
                sound(now, Sound.ENTITY_PLAYER_ATTACK_KNOCKBACK, 1.42f);
            }
        }
    }

    @Override protected void update() {
        var players = fighters();
        for (Player p : players) move(body(p), players);
        if (dummy != null) dummy.move();
        seeds.removeIf(seed -> {
            if (seed.step(players)) return false;
            seed.model.remove();
            world().spawnParticle(Particle.CRIT, seed.at, 8, .2,.2,.2);
            return true;
        });
    }

    @Override protected String status(Player p) {
        int amount = body(p).mass.amount();
        return "储备 " + amount + "/" + Mass.CAP + (amount < 1 ? "   左键吃方块"
                : amount < 2 ? "   右键喷射" : "   右键喷射   蹲下右键冲刺");
    }
}
