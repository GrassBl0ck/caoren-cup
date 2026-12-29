package cn.caotaicup.vector;

import cn.caotaicup.arena.Objective;
import cn.caotaicup.arena.StagePlugin;
import cn.caotaicup.venue.MapVote;
import cn.caotaicup.venue.Skyline;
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

public final class VectorPlugin extends StagePlugin {
    private static final Material[] COLORS = {Material.CYAN_CONCRETE, Material.RED_CONCRETE,
            Material.GREEN_CONCRETE, Material.LIGHT_BLUE_CONCRETE, Material.PURPLE_CONCRETE, Material.ORANGE_CONCRETE};
    private final Map<UUID, Traveller> travellers = new HashMap<>();
    private Cube goal = Cube.BOTTOM;
    private boolean contested;

    private static final class Traveller {
        Cube face = Cube.BOTTOM;
        int canTurn, canDash;
        boolean falling;
    }

    public VectorPlugin() {
        super("vector", "重力竞技场", Material.ECHO_SHARD, Objective.POINTS,
                "对准墙按右键换面，左键冲开对手。", "独占金色区域，每秒得一分。",
                """
                追着金色区域跑

                踩进金色方框，
                里面只有你一人时，
                每秒得一分。

                每隔十五秒，
                金色区域会换个面。
                找到亮金色的墙，
                对准它按右键。""",
                """
                让墙变成脚下的地

                换面时保留原有速度。
                你离墙越远，
                落下来的距离越长。

                落地会震开附近的人。
                想抢位置，也可以
                对准对手按左键冲刺。
                找不到金墙时，
                先换到任意侧面。""");
    }

    @Override protected MapVote.Option[] venues() {
        return new MapVote.Option[]{
                new MapVote.Option("日晷中庭", "争夺正中央的金色方框", Material.CLOCK, Skyline.Style.ORBIT),
                new MapVote.Option("偏心星港", "金色方框靠近一侧墙面", Material.PRISMARINE, Skyline.Style.TIDE),
                new MapVote.Option("逆行星环", "目标反向移动，留意金墙", Material.COMPASS, Skyline.Style.VORTEX)
        };
    }

    private static int floor(Cube face) { return FLOOR - face.ordinal() * Cube.STRIDE; }
    private int padX() { return layout() == 1 ? 4 : 0; }
    private int padZ() { return layout() == 2 ? -4 : 0; }
    private static Material color(Cube face) { return COLORS[face.ordinal()]; }

    @Override protected void buildArena() {
        goal = Cube.BOTTOM;
        for (Cube face : Cube.values()) {
            int y = floor(face);
            for (int x = -11; x <= 11; x++) for (int z = -11; z <= 11; z++) {
                int rim = Math.max(Math.abs(x), Math.abs(z));
                if (rim == 11) {
                    Cube wall = face.wall(new Vector(x, 0, z));
                    for (int h = 1; h <= 21; h++) {
                        boolean beam = Math.abs(x) == 11 && Math.abs(z) == 11 || h == 1 || h == 21;
                        boolean cross = Math.min(Math.abs(x), Math.abs(z)) % 5 == 0 && h % 5 == 0;
                        block(x, y + h, z, beam ? Material.POLISHED_DEEPSLATE
                                : cross ? Material.SEA_LANTERN : color(wall));
                    }
                } else {
                    boolean rail = x == 0 || z == 0 || rim == 9;
                    block(x, y, z, rail ? color(face)
                            : (x + z) % 2 == 0 ? Material.SMOOTH_QUARTZ : Material.CALCITE);
                    block(x, y + 22, z, rim == 10 ? Material.SEA_LANTERN : Material.GLASS);
                    if (rim == 10) {
                        block(x, y + 23, z, Material.GLASS);
                        block(x, y + 24, z, Material.GLASS);
                    }
                }
            }
        }
        signals();
    }

    private void signals() {
        for (Cube face : Cube.values()) {
            int y = floor(face);
            for (int x = -2; x <= 2; x++) for (int z = -2; z <= 2; z++) {
                boolean border = Math.max(Math.abs(x), Math.abs(z)) == 2;
                block(padX() + x, y, padZ() + z, face != goal ? color(face)
                        : border ? Material.GOLD_BLOCK : Material.YELLOW_CONCRETE);
            }
            for (int sign : new int[]{-1, 1}) {
                Cube east = face.wall(new Vector(sign, 0, 0));
                Cube south = face.wall(new Vector(0, 0, sign));
                for (int i = -3; i <= 3; i++) for (int h = 2; h <= 8; h++) {
                    block(sign * 11, y + h, i, east == goal ? Material.GOLD_BLOCK : color(east));
                    block(i, y + h, sign * 11, south == goal ? Material.GOLD_BLOCK : color(south));
                }
            }
        }
    }

    // The six sealed rooms are stacked. The existing transparent roof of each
    // one is a safe viewing platform, unlike the generic deck behind its wall.
    @Override protected Location gallery() {
        Location spot = point(padX(), floor(goal) + 23, padZ() + 3);
        spot.setYaw(180);
        spot.setPitch(80);
        return spot;
    }

    @Override protected boolean onGallery(Location at) {
        if (Math.abs(at.getX() - .5) > 10 || Math.abs(at.getZ() - .5) > 10) return false;
        for (Cube face : Cube.values()) {
            double above = at.getY() - (floor(face) + 23);
            if (above >= -.1 && above < 4) return true;
        }
        return false;
    }

    @Override protected String galleryAction(Player player) {
        return Math.abs(player.getY() - (floor(goal) + 23)) > 4 ? "俯瞰当前金框" : null;
    }

    @Override protected void startGame() {
        for (Player p : fighters()) travellers.put(p.getUniqueId(), new Traveller());
    }

    @Override protected void release(UUID id) { travellers.replace(id, new Traveller()); }
    @Override protected void endGame() { travellers.clear(); }

    @Override protected boolean outside(Player player) {
        Location at = player.getLocation();
        int y = floor(travellers.get(player.getUniqueId()).face);
        return at.getY() < y || at.getY() > y + 22 || Math.abs(at.getX() - .5) > 11 || Math.abs(at.getZ() - .5) > 11;
    }

    @Override protected void use(Player p, boolean left) {
        Traveller t = travellers.get(p.getUniqueId());
        Vector aim = horizontal(p.getEyeLocation().getDirection());
        if (aim.lengthSquared() < .5) { miss(p); return; }
        if (left) {
            if (elapsed() < t.canDash) return;
            t.canDash = elapsed() + 26;
            launch(p, p.getUniqueId(), aim.clone().multiply(1.05).setY(.15));
            strike(p, fighters(), aim);
            return;
        }
        if (elapsed() < t.canTurn) return;
        Cube old = t.face;
        Location origin = point(0, floor(old) + 1, 0);
        Vector feet = p.getLocation().subtract(origin).toVector();
        Cube next = old.aimedWall(feet, aim);
        Vector out = old.destination(next, feet);
        Vector speed = next.local(old.absolute(p.getVelocity()));
        Location at = point(0, floor(next) + 1, 0).add(out);
        // A stock client cannot roll its camera. Face the playable interior at arrival.
        at.setDirection(new Vector(.5 - at.getX(), -out.getY() * .7, .5 - at.getZ()));
        if (!p.teleport(at)) return;
        t.face = next;
        t.canTurn = elapsed() + 14;
        t.falling = true;
        p.setFallDistance(0);
        p.setVelocity(speed);
        sound(at, Sound.ENTITY_ENDERMAN_TELEPORT, 1.35f);
        world().spawnParticle(Particle.REVERSE_PORTAL, at, 18, .3, .4, .3, 0);
    }

    private void strike(Player p, List<Player> players, Vector direction) {
        Location at = p.getLocation();
        world().spawnParticle(Particle.GUST, at.clone().add(0, .6, 0), 3, .35, .1, .35, 0);
        sound(at, Sound.ENTITY_PLAYER_ATTACK_KNOCKBACK, .9f);
        for (Player target : players) {
            if (p == target || target.getLocation().distanceSquared(at) > 20) continue;
            Vector away = horizontal(target.getLocation().subtract(at).toVector());
            if (direction != null && away.dot(direction) < .35) continue;
            if (away.lengthSquared() < .1) away = new Vector(1, 0, 0);
            launch(target, p.getUniqueId(), away.multiply(1.55).setY(.56));
        }
    }

    private boolean inside(Player p) {
        Location at = p.getLocation();
        return at.getY() < floor(goal) + 1.3 && Math.abs(at.getBlockX() - padX()) <= 2
                && Math.abs(at.getBlockZ() - padZ()) <= 2;
    }

    @Override protected void update() {
        Cube target = Cube.objective(elapsed(), layout());
        if (target != goal) {
            goal = target;
            signals();
            broadcast("目标移到了" + goal.title + "，找金色的墙。");
        }
        List<Player> players = fighters();
        Player holder = null;
        int count = 0;
        for (Player p : players) {
            Traveller t = travellers.get(p.getUniqueId());
            if (t.falling && grounded(p)) {
                t.falling = false;
                strike(p, players, null);
            }
            if (t.face == goal && inside(p)) {
                count++;
                holder = p;
            }
        }
        contested = count > 1;
        if (elapsed() % 20 == 0 && count == 1) {
            score(holder, 1);
            world().spawnParticle(Particle.HAPPY_VILLAGER, holder.getLocation(), 6, .45, .35, .45, 0);
        }
    }

    @Override protected String status(Player p) {
        Cube face = travellers.get(p.getUniqueId()).face;
        if (face == goal) {
            if (!inside(p)) return face.title + "   走进金框";
            return contested ? "多人争夺，左键冲开对手" : "独占金框，每秒得一分";
        }
        if (face.direction(goal).getY() != 0) return "目标在对面，先换到任意侧面";
        return "目标在" + goal.title + "，对准金墙按右键";
    }
}
