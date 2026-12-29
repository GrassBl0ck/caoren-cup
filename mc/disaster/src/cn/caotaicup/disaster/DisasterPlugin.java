package cn.caotaicup.disaster;

import cn.caotaicup.arena.Objective;
import cn.caotaicup.arena.Orb;
import cn.caotaicup.arena.StagePlugin;
import cn.caotaicup.disaster.Blight.Tile;
import cn.caotaicup.venue.MapVote;
import cn.caotaicup.venue.Skyline;
import java.util.HashMap;
import java.util.Map;
import java.util.UUID;
import org.bukkit.Location;
import org.bukkit.Material;
import org.bukkit.Particle;
import org.bukkit.Sound;
import org.bukkit.entity.Player;
import org.bukkit.util.Vector;
import static net.kyori.adventure.text.format.NamedTextColor.*;

public final class DisasterPlugin extends StagePlugin {
    private Blight blight;
    private final Map<UUID, Integer> toss = new HashMap<>();
    private final Map<UUID, Integer> cut = new HashMap<>();
    private final Map<UUID, Integer> blast = new HashMap<>();
    private Location storm;
    private Orb cloud;
    private Location lure;
    private Orb beacon;
    private int expires;

    public DisasterPlugin() {
        super("disaster", "有生命的灾难", Material.BREEZE_ROD, Objective.RESCUE,
                "对准地面，右键放诱饵，左键拆路。", "避开风暴和紫色地板，撑到救援。",
                """
                风暴会追人

                它先追人多的地方。
                被卷进去会被吹飞。

                对准远处的地面
                按右键放下诱饵。
                风暴会改追诱饵。
                新诱饵会替换旧的。""",
                """
                紫色地板会蔓延

                橙色地板快变紫了，
                先离开那里。
                站在紫色地板上
                会失去一条命。

                沿桥向你蔓延时，
                左键拆断桥面。
                白灯不会被腐化。""");
    }

    @Override protected MapVote.Option[] venues() {
        return new MapVote.Option[]{
                new MapVote.Option("漂流灯岛", "八条桥把小岛连到一起", Material.SEA_LANTERN, Skyline.Style.HARBOR),
                new MapVote.Option("断弦花园", "窄桥连接两圈避难地", Material.AZALEA, Skyline.Style.LOTUS),
                new MapVote.Option("余烬哨所", "腐化沿着斜桥蔓延", Material.CAMPFIRE, Skyline.Style.FOUNDRY)
        };
    }

    private Material terrain(int x, int z) {
        int a = Math.abs(x), b = Math.abs(z);
        double r = Math.hypot(x,z);
        if (r > 16) return Material.AIR;
        if (r < 3.1 || r >= 7.55 && r <= 10.45 || r > 13.5 && layout() == 1)
            return (a + b) % 2 == 0 ? Material.MOSS_BLOCK : Material.MOSSY_STONE_BRICKS;
        boolean path = switch (layout()) {
            case 1 -> Math.min(a,b) == 0 || Math.abs(a-b) <= 1 || (a + b == 5 && r < 5);
            case 2 -> Math.abs(a - b) <= 1 || r > 10 && Math.min(a,b) <= 1;
            default -> Math.min(a,b) <= 1 || Math.abs(a - b) <= 1;
        };
        if (path) return Material.OAK_PLANKS;
        return Material.AIR;
    }

    @Override protected void buildArena() {
        blight = new Blight();
        for (int x = -16; x <= 16; x++) for (int z = -16; z <= 16; z++) {
            Material type = terrain(x, z);
            block(x, FLOOR, z, type);
            if (type != Material.AIR) blight.deck.add(new Tile(x, z));
        }
    }

    @Override protected Location spawnPoint(int index, int count) {
        Location at = super.spawnPoint(index, count);
        Tile pad = new Tile(at.getBlockX(), at.getBlockZ());
        blight.cut(pad);
        paint(pad, Material.SEA_LANTERN);
        return at;
    }

    private void paint(Tile tile, Material material) { block(tile.x(), FLOOR, tile.z(), material); }

    @Override protected void startGame() {
        storm = point(-4, FLOOR + 2, -4);
        cloud = new Orb(storm, Material.GRAY_STAINED_GLASS, 1.65f);
        cloud.caption("风暴", WHITE);
        wave();
    }

    private void wave() {
        for (Tile tile : blight.active) paint(tile, terrain(tile.x(), tile.z()));
        for (Tile tile : blight.warning) paint(tile, terrain(tile.x(), tile.z()));
        blight.active.clear();
        blight.warning.clear();
        var start = new Tile(0, 0);
        if (!blight.deck.contains(start)) {
            start = blight.deck.stream().min(java.util.Comparator.comparingInt(t -> t.x()*t.x()+t.z()*t.z())).orElse(null);
        }
        if (start != null) {
            blight.warning.add(start);
            paint(start, Material.ORANGE_CONCRETE);
        }
    }

    @Override protected void endGame() {
        if (cloud != null) cloud.remove();
        cloud = null;
        removeLure();
        toss.clear();
        blast.clear();
        cut.clear();
    }

    private void removeLure() {
        if (beacon != null) beacon.remove();
        beacon = null;
        lure = null;
    }

    @Override protected void use(Player user, boolean left) {
        UUID id = user.getUniqueId();
        var timer = left ? cut : toss;
        if (timer.getOrDefault(id, 0) > elapsed()) return;
        var target = user.getTargetBlockExact(left ? 6 : 16);
        if (target == null || target.getY() != FLOOR || Math.hypot(target.getX(), target.getZ()) > 16) {
            miss(user);
            return;
        }
        Tile tile = new Tile(target.getX(), target.getZ());
        if (left) {
            if (!blight.deck.contains(tile) || user.getLocation().getBlockX() == tile.x()
                    && user.getLocation().getBlockZ() == tile.z()) { miss(user); return; }
            blight.cut(tile);
            paint(tile, Material.AIR);
            sound(target.getLocation(), Sound.BLOCK_WOOD_BREAK, .9f);
            if (lure != null && lure.getBlockX() == tile.x() && lure.getBlockZ() == tile.z()) removeLure();
            cut.put(id, elapsed() + 7);
        } else {
            removeLure();
            lure = point(tile.x(), FLOOR + 1.55, tile.z());
            beacon = new Orb(lure, Material.JACK_O_LANTERN, .84f);
            expires = elapsed() + 100;
            toss.put(id, elapsed() + 180);
            sound(lure, Sound.BLOCK_NOTE_BLOCK_BELL, 1.5f);
        }
    }

    @Override protected boolean outside(Player player) {
        if (super.outside(player)) return true;
        var at = player.getLocation();
        return !protectedNow(player) && at.getY() <= FLOOR + 1.1 && at.getY() >= FLOOR + .9
                && blight.active.contains(new Tile(at.getBlockX(), at.getBlockZ()));
    }

    @Override protected void update() {
        if (elapsed() % 700 == 0) wave();
        else if (elapsed() % 28 == 0) {
            for (Tile tile : blight.spread()) paint(tile, Material.PURPLE_CONCRETE);
            for (Tile tile : blight.warning) paint(tile, Material.ORANGE_CONCRETE);
        }
        if (lure != null && elapsed() >= expires) removeLure();
        var players = fighters();
        Vector destination;
        if (lure != null) {
            destination = lure.toVector();
            beacon.caption("诱饵 " + ((expires-elapsed()+19)/20) + " 秒", GOLD);
        } else {
            destination = Blight.target(storm.toVector(), players.stream()
                    .map(p -> p.getLocation().toVector().setY(storm.getY())).toList());
        }
        Vector offset = destination.clone().subtract(storm.toVector()).setY(0);
        double pace = .105 + elapsed() * .000022;
        if (offset.lengthSquared() > pace * pace) offset.normalize().multiply(pace);
        storm.add(offset);
        cloud.move(storm);
        cloud.caption(lure == null ? "风暴" : "追逐诱饵", lure == null ? WHITE : GOLD);
        if (elapsed() % 2 == 0) {
            for (int i = 0; i < 8; i++) {
                double angle = elapsed() * .19 + i * Math.PI / 4;
                Location ring = storm.clone().add(2.3 * Math.cos(angle), -.75, 2.3 * Math.sin(angle));
                world().spawnParticle(Particle.CLOUD, ring, 1, 0, .2, 0, 0);
            }
            if (lure != null && elapsed() % 10 == 0) trail(Particle.WAX_ON, storm, lure, .7);
        }
        for (Player p : players) {
            UUID id = p.getUniqueId();
            if (protectedNow(p) || blast.getOrDefault(id, 0) > elapsed()) continue;
            Vector away = p.getLocation().add(0, 1, 0).subtract(storm).toVector();
            if (away.lengthSquared() > 2.3 * 2.3) continue;
            if (away.setY(0).lengthSquared() < .01) away.setX(1);
            launch(p, id, away.normalize().multiply(1.25).setY(.8));
            sound(storm, Sound.ENTITY_BREEZE_SHOOT, .9f);
            blast.put(id, elapsed() + 26);
        }
    }

    @Override protected String status(Player p) {
        int wait = toss.getOrDefault(p.getUniqueId(), 0) - elapsed();
        return wait <= 0 ? "右键放诱饵   左键拆路" : "诱饵还需 " + ((wait + 19) / 20) + " 秒";
    }
}
