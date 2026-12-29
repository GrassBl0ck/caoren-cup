package cn.caotaicup.gravity;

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

public final class GravityPlugin extends ArenaPlugin {
    private final List<Stone> stones = new ArrayList<>();
    private final Map<UUID, Polarity> fields = new HashMap<>();

    public GravityPlugin() {
        super("gravity", "引力战争", Material.AMETHYST_SHARD,
                "左键推开对手，右键拉近对手或吸住矿石。", "把对手推下平台，活到最后。",
                """
                把对手推下平台

                拿着紫水晶碎片，
                靠近对手按左键，
                把他推下去。

                离得远？用右键
                把他拉向你。
                你也可以把他拉进
                你们之间的洞里。""",
                """
                用矿石砸人

                试试瞄准漂浮的
                紫色矿石按右键。
                它会停在你面前。

                两秒内瞄准对手，
                按左键把矿石扔出。
                飞来的矿石也能用
                右键接住，再打回去。""",
                """
                怎么保住自己？

                站在地上蹲下，
                不容易被推走或拉走。
                朝脚下按左键能跳高。

                掉下去时，赶快
                吸引就绪时对准中心，
                按右键拉回自己。
                每次落地前只能用
                一次。""");
    }

    @Override protected MapVote.Option[] venues() {
        return new MapVote.Option[]{
                new MapVote.Option("星轨天台", "六块矿石沿浅蓝色的圈移动", Material.SEA_LANTERN, Skyline.Style.ORBIT),
                new MapVote.Option("樱庭四桥", "站在粉色地板上更难被推走，蹲下更稳", Material.CHERRY_PLANKS, Skyline.Style.LOTUS),
                new MapVote.Option("紫晶涡眼", "矿石飞越紫色中区会向右弯", Material.AMETHYST_BLOCK, Skyline.Style.VORTEX)
        };
    }

    private final class Stone {
        final Location home;
        final double angle;
        final Orb orb;
        Location at;
        Vector velocity;
        UUID holder;
        UUID source;
        int deadline;

        Stone(int index) {
            angle = Math.PI * index / 3;
            home = new Location(world(), .5 + 6 * Math.cos(angle), FLOOR + 2.3, .5 + 6 * Math.sin(angle));
            orb = new Orb(home, Material.AMETHYST_BLOCK, .85f);
            reset();
        }

        private Location resting() {
            double rotation = angle + (layout() == 0 ? elapsed() * Math.PI / 280 : 0);
            return home.clone().set(.5 + 6 * Math.cos(rotation),
                    home.getY() + .21 * Math.sin((elapsed() + home.getX()) / 8), .5 + 6 * Math.sin(rotation));
        }

        void reset() {
            at = resting();
            velocity = null;
            holder = source = null;
            orb.skin(Material.AMETHYST_BLOCK);
            orb.caption("右键吸住", LIGHT_PURPLE);
            orb.move(at);
        }

        void grab(Player p) {
            source = null;
            holder = p.getUniqueId();
            velocity = null;
            deadline = elapsed() + 40;
            orb.skin(Material.SEA_LANTERN);
            sound(at, Sound.BLOCK_AMETHYST_BLOCK_CHIME, 1.75f);
        }

        void fire(Player p) {
            // A held projectile converges on the reticle. A parry keeps its impact point.
            if (holder != null) at = p.getEyeLocation().add(p.getEyeLocation().getDirection().multiply(1.25));
            holder = null;
            source = p.getUniqueId();
            deadline = elapsed() + 32;
            velocity = p.getEyeLocation().getDirection().multiply(1.15);
            orb.skin(Material.ORANGE_GLAZED_TERRACOTTA);
            orb.caption("右键接住", GOLD);
            sound(at, Sound.ENTITY_ARROW_SHOOT, .85f);
        }

        void move(List<Player> players) {
            if (holder != null) {
                Player player = getServer().getPlayer(holder);
                if (player == null || !active(holder) || elapsed() >= deadline) { reset(); return; }
                Location eye = player.getEyeLocation();
                // Keep the crosshair clear even while looking straight up or down.
                Vector right = horizontal(eye).crossProduct(new Vector(0, 1, 0));
                at = eye.clone().add(eye.getDirection().multiply(1.85)).add(right.multiply(.96));
                at.subtract(0, .22, 0);
                orb.caption("左键扔出  " + ((deadline - elapsed() + 19) / 20) + " 秒", AQUA);
            } else if (velocity != null) {
                if (layout() == 2 && world().getBlockAt(at.getBlockX(), FLOOR, at.getBlockZ())
                        .getType() == Material.PURPLE_CONCRETE) {
                    velocity.rotateAroundY(-.115);
                    world().spawnParticle(Particle.REVERSE_PORTAL, at, 3, .16, .1, .16, .02);
                }
                at.add(velocity);
                velocity.setY(velocity.getY() - .012);
                if (at.getY() < FLOOR + .9 || elapsed() >= deadline || Math.abs(at.getX()) > 22
                        || Math.abs(at.getZ()) > 22) { reset(); return; }
                for (Player target : players) {
                    if (target.getUniqueId().equals(source)) continue;
                    if (body(target).distanceSquared(at) > 1.8) continue;
                    Vector impact = velocity.clone().normalize().multiply(1.78);
                    impact.setY(.63);
                    strike(target, source, impact);
                    world().spawnParticle(Particle.CRIT, at, 14, .3, .2, .3);
                    reset();
                    return;
                }
            } else {
                at = resting();
            }
            orb.move(at);
        }
    }

    @Override protected void startGame() {
        for (int i = 0; i < 6; i++) stones.add(new Stone(i));
        for (Player p : fighters()) fields.put(p.getUniqueId(), new Polarity());
    }

    @Override protected void endGame() {
        stones.forEach(s -> s.orb.remove());
        stones.clear();
        fields.clear();
    }

    private Stone held(UUID player) {
        for (Stone stone : stones) if (player.equals(stone.holder)) return stone;
        return null;
    }

    @Override protected void release(UUID player) {
        Stone stone = held(player);
        if (stone != null) stone.reset();
        fields.put(player, new Polarity());
    }

    @Override protected String status(Player player) {
        var field = fields.get(player.getUniqueId());
        String tips;
        if (held(player.getUniqueId()) != null) tips = "瞄准对手，左键扔出";
        else if (field.remaining(elapsed(), false) == 0 && canRecall(player, field)) tips = "对准中心，右键回场";
        else if (field.missed(elapsed())) tips = practice() ? "没吸到，瞄准紫色矿石" : "没吸到，瞄准对手或矿石";
        else if (braced(player)) tips = "蹲下了，更难被推拉";
        else if (anchored(player)) tips = "粉色地板减弱推拉";
        else tips = "";
        return "左键推开 " + timer(field.remaining(elapsed(), true)) + "   右键吸引 " + timer(field.remaining(elapsed(), false))
                + "    " + tips;
    }

    private static String timer(int ticks) {
        return ticks == 0 ? "就绪" : ((ticks + 1) / 2) / 10.0 + " 秒";
    }

    private static Vector horizontal(Location eye) {
        Location heading = eye.clone();
        heading.setPitch(0);
        return heading.getDirection();
    }

    private static Location body(Player player) { return player.getLocation().add(0, 1, 0); }

    private static boolean grounded(Player p) {
        return p.wouldCollideUsing(p.getBoundingBox().shift(0, -.035, 0));
    }

    private static boolean braced(Player player) { return player.isSneaking() && grounded(player); }

    private boolean anchored(Player player) {
        if (layout() != 1 || !grounded(player)) return false;
        Location feet = player.getLocation();
        return world().getBlockAt(feet.getBlockX(), FLOOR, feet.getBlockZ()).getType() == Material.PINK_CONCRETE;
    }

    private void strike(Player to, UUID source, Vector velocity) {
        Polarity field = fields.get(to.getUniqueId());
        if (!field.accept(elapsed())) return;
        velocity.multiply(Polarity.resistance(braced(to), anchored(to)));
        if (launch(to, source, velocity)) sound(body(to), Sound.ENTITY_PLAYER_ATTACK_KNOCKBACK, .95f);
    }

    @Override protected void update() {
        var players = fighters();
        for (Player p : players) {
            if (grounded(p)) fields.get(p.getUniqueId()).grounded();
        }
        for (Stone stone : stones) stone.move(players);
    }

    @Override protected void use(Player user, boolean push) {
        UUID id = user.getUniqueId();
        var field = fields.get(id);
        Stone held = held(id);
        if (held != null && !push) return;
        if (push) {
            if (!field.spend(elapsed(), true)) return;
            if (held != null) held.fire(user);
            else repel(user, user.getEyeLocation());
        } else if (field.remaining(elapsed(), false) == 0) {
            attract(user, user.getEyeLocation(), field);
        }
    }

    private void repel(Player user, Location eye) {
        Vector direction = eye.getDirection();
        if (direction.getY() < -.75 && grounded(user)) {
            launch(user, user.getUniqueId(), new Vector(0, .92, 0));
        }
        for (Stone stone : stones) {
            if (stone.holder == null && Orb.aimed(eye, stone.at, 4, 1.9)) stone.fire(user);
        }
        for (Player player : fighters()) {
            if (player == user) continue;
            Vector out = body(player).toVector().subtract(eye.toVector());
            double distance = out.length();
            if (distance < .01 || distance > 8 || out.normalize().dot(direction) < .52) continue;
            out.multiply(Polarity.power(distance)).setY(.46);
            strike(player, user.getUniqueId(), out);
        }
        for (double r = 1; r <= 7; r += .7) {
            Location at = eye.clone().add(direction.clone().multiply(r));
            world().spawnParticle(Particle.END_ROD, at, 4, .12 * r, .07 * r, .12 * r, .01);
        }
        sound(eye, Sound.ENTITY_PLAYER_ATTACK_SWEEP, .7f);
    }

    private boolean canRecall(Player user, Polarity field) {
        if (!field.recallAvailable() || grounded(user)) return false;
        Location feet = user.getLocation();
        return feet.getY() < FLOOR + 1
                || world().getBlockAt(feet.getBlockX(), FLOOR, feet.getBlockZ()).isEmpty();
    }

    private void attract(Player user, Location eye, Polarity field) {
        Location center = new Location(world(), .5, FLOOR + 2, .5);
        if (canRecall(user, field) && Orb.aimed(eye, center, 32, 9) && field.recall()) {
            Vector inward = center.toVector().subtract(eye.toVector()).setY(0);
            if (inward.lengthSquared() > .01) inward.normalize().multiply(1.08);
            launch(user, user.getUniqueId(), inward.setY(1.18));
            field.spend(elapsed(), false);
            sound(eye, Sound.ENTITY_ENDERMAN_TELEPORT, 1.5f);
            return;
        }
        Stone stone = stones.stream().filter(s -> s.holder == null && Orb.aimed(eye, s.at, 13, 1.2))
                .min(Comparator.comparingDouble(s -> eye.distanceSquared(s.at))).orElse(null);
        Player victim = fighters().stream().filter(p -> p != user && Orb.aimed(eye, body(p), 12, 1.3))
                .min(Comparator.comparingDouble(p -> eye.distanceSquared(body(p)))).orElse(null);
        if (stone != null && (victim == null || eye.distanceSquared(stone.at) <= eye.distanceSquared(body(victim)))) {
            trail(eye, stone.at);
            stone.grab(user);
            field.spend(elapsed(), false);
        } else if (victim != null) {
            Location target = body(victim);
            Vector inward = eye.toVector().subtract(target.toVector());
            if (inward.lengthSquared() < .01) return;
            trail(eye, target);
            strike(victim, user.getUniqueId(), inward.normalize().multiply(1.22).setY(.4));
            field.spend(elapsed(), false);
        } else if (field.miss(elapsed())) {
            soundFor(user, eye, Sound.BLOCK_NOTE_BLOCK_BASS, .55f);
            user.spawnParticle(Particle.SMOKE, eye.clone().add(eye.getDirection()), 3, .03, .03, .03, .005);
        }
    }

    private void trail(Location from, Location to) {
        Vector step = to.toVector().subtract(from.toVector()).multiply(1.0 / 16);
        Location point = from.clone();
        for (int i = 0; i < 16; i++) world().spawnParticle(Particle.REVERSE_PORTAL, point.add(step), 3);
    }
}
