package cn.caotaicup.chain;

import cn.caotaicup.arena.ArenaPlugin;
import cn.caotaicup.arena.Orb;
import cn.caotaicup.venue.MapVote;
import cn.caotaicup.venue.Skyline;
import java.util.ArrayList;
import java.util.Comparator;
import java.util.HashMap;
import java.util.List;
import java.util.Map;
import java.util.UUID;
import org.bukkit.Location;
import org.bukkit.Material;
import org.bukkit.Particle;
import org.bukkit.Sound;
import org.bukkit.entity.Player;
import org.bukkit.util.Vector;

import static net.kyori.adventure.text.format.NamedTextColor.*;

public final class ChainPlugin extends ArenaPlugin {
    private final List<Bomb> bombs = new ArrayList<>();
    private final Map<UUID, Fuse.Ammo> stores = new HashMap<>();

    public ChainPlugin() {
        super("chain", "连锁爆破", Material.BLAZE_ROD,
                "右键扔炸弹，左键把炸弹打回去。", "用炸弹把对手炸下平台，活到最后。",
                """
                把对手炸下平台

                拿着烈焰棒，瞄准
                对手脚边按右键。
                蹲着扔会更快爆炸。

                看见炸弹飞过来？
                对准它按左键，
                把它打回去。
                倒计时不会重置。""",
                """
                留意脚下

                爆炸会炸开地板，
                也会引爆附近的弹。
                数字变红时只剩
                半秒，赶紧躲开！

                两秒补一颗炸弹，
                最多存两颗。
                练习时会自动朝你
                扔炸弹，试试回击。""");
    }

    @Override protected MapVote.Option[] venues() {
        return new MapVote.Option[]{
                new MapVote.Option("铜轮工厂", "黄板会把落地的炸弹再次弹高", Material.CUT_COPPER, Skyline.Style.TURBINE),
                new MapVote.Option("逐浪船坞", "蓝色地板会把炸弹推向场地中线", Material.OAK_BOAT, Skyline.Style.HARBOR),
                new MapVote.Option("赤焰鸟居", "弹落红线后最多再等 1 秒", Material.RED_NETHER_BRICKS, Skyline.Style.SHRINE)
        };
    }

    private final class Bomb {
        final Fuse fuse;
        final Orb display;
        final Location at;
        UUID owner;
        Vector velocity;
        boolean triggered;

        Bomb(Location from, Vector velocity, UUID owner, boolean quick) {
            this.at = from;
            this.owner = owner;
            this.velocity = velocity;
            fuse = new Fuse(elapsed(), quick);
            display = new Orb(at, Material.TNT, Flight.SIDE);
        }

        void fly() {
            Material surface = Flight.step(at, velocity, FLOOR, (x, z) -> world().getBlockAt(x, FLOOR, z).getType());
            if (!triggered && (surface == Material.YELLOW_CONCRETE || surface == Material.RED_CONCRETE)) {
                triggered = true;
                if (surface == Material.YELLOW_CONCRETE) {
                    velocity.setY(.52);
                    sound(at, Sound.BLOCK_NOTE_BLOCK_BANJO, 1.4f);
                } else {
                    fuse.shorten(elapsed());
                    sound(at, Sound.BLOCK_FIRE_EXTINGUISH, 1.9f);
                }
            }
            display.move(at);
            int remaining = fuse.deadline - elapsed();
            int tenths = (remaining + 1) / 2;
            display.caption((fuse.chained ? "↯ " : "") + (tenths / 10) + "." + tenths % 10,
                    remaining <= 10 ? RED : fuse.chained ? GOLD : WHITE);
            if (remaining <= 10) {
                display.skin(remaining % 4 < 2 ? Material.RED_CONCRETE : Material.TNT);
                world().spawnParticle(Particle.FLAME, at, 3, .15, .23, .15, .01);
                if (remaining % 5 == 0) sound(at, Sound.BLOCK_NOTE_BLOCK_HAT, 1.8f);
            }
        }
    }

    @Override protected void startGame() {
        for (Player p : fighters()) stores.put(p.getUniqueId(), new Fuse.Ammo());
    }

    @Override protected void endGame() {
        bombs.forEach(b -> b.display.remove());
        bombs.clear();
        stores.clear();
    }

    @Override protected String status(Player p) {
        Fuse.Ammo supply = stores.get(p.getUniqueId());
        int ammo = supply.available(elapsed());
        if (ammo == 0) return "补弹还需 " + ((supply.reloadTicks(elapsed()) + 19) / 20) + " 秒   左键回击";
        return "炸弹 " + ammo + "/2   右键投弹   左键回击";
    }

    @Override protected void use(Player user, boolean left) {
        Location eye = user.getEyeLocation();
        UUID id = user.getUniqueId();
        if (!left) {
            Fuse.Ammo supply = stores.get(id);
            if (!supply.spend(elapsed())) {
                if (supply.reloadTicks(elapsed()) > 0) soundFor(user, eye, Sound.BLOCK_DISPENSER_FAIL, .8f);
                return;
            }
            Vector velocity = eye.getDirection().multiply(user.isSneaking() ? .51 : .83);
            velocity.setY(velocity.getY() + .16);
            bombs.add(new Bomb(eye, velocity, id, user.isSneaking()));
            sound(eye, Sound.ENTITY_SNOWBALL_THROW, .78f);
            return;
        }
        Bomb bomb = bombs.stream()
                .filter(b -> Orb.aimed(eye, b.at, 4.6, 1.6) || eye.distanceSquared(b.at) <= 2.1)
                .min(Comparator.comparingDouble(b -> eye.distanceSquared(b.at))).orElse(null);
        if (bomb == null || !bomb.fuse.parry(elapsed())) {
            soundFor(user, eye, Sound.BLOCK_NOTE_BLOCK_BASS, .55f);
            return;
        }
        bomb.owner = id;
        bomb.velocity = eye.getDirection().multiply(1.02);
        bomb.velocity.setY(Math.max(.20, bomb.velocity.getY() + .1));
        world().spawnParticle(Particle.CRIT, bomb.at, 12, .2, .2, .2);
        sound(bomb.at, Sound.ENTITY_PLAYER_ATTACK_SWEEP, 1.5f);
    }

    @Override protected void update() {
        if (practice() && elapsed() % 100 == 40) {
            var player = fighters().getFirst();
            Location origin = new Location(world(), .5, FLOOR + 2.5, .5);
            Vector velocity = player.getLocation().toVector().subtract(origin.toVector()).multiply(.40 / 9);
            velocity.setY(.43);
            bombs.add(new Bomb(origin, velocity, player.getUniqueId(), false));
        }
        List<Bomb> bursting = new ArrayList<>();
        for (var it = bombs.iterator(); it.hasNext();) {
            Bomb bomb = it.next();
            if (bomb.at.getY() < FLOOR - 7 || Math.abs(bomb.at.getX()) > 24 || Math.abs(bomb.at.getZ()) > 24) {
                bomb.display.remove();
                it.remove();
            } else if (elapsed() >= bomb.fuse.deadline) {
                bursting.add(bomb);
                bomb.display.remove();
                it.remove();
            } else bomb.fly();
        }
        for (Bomb bomb : bursting) explode(bomb);
    }

    private void explode(Bomb bomb) {
        Location center = bomb.at;
        sound(center, Sound.ENTITY_GENERIC_EXPLODE, 1.3f);
        world().spawnParticle(Particle.EXPLOSION, center, 2, .4, .25, .4);
        for (Bomb other : bombs) {
            if (other.at.distanceSquared(center) <= 25) other.fuse.ignite(elapsed());
        }
        crater(center, bomb.fuse.chained ? 2.5 : 1.8);
        for (Player target : fighters()) {
            Vector offset = target.getLocation().add(0, 1, 0).toVector().subtract(center.toVector());
            double distance = offset.length();
            if (distance >= 6) continue;
            Vector impulse = offset.setY(0);
            if (impulse.lengthSquared() > .01) impulse.normalize();
            double power = 1 - distance / 6;
            impulse.multiply(1.62 * power);
            impulse.setY(.20 + power * (target.isSneaking() ? .56 : .94));
            launch(target, bomb.owner, impulse);
        }
    }
}
