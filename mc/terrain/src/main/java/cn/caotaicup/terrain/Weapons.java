package cn.caotaicup.terrain;

import cn.caotaicup.core.Effect;
import cn.caotaicup.core.GameEffects;

import java.util.HashMap;
import java.util.List;
import java.util.Map;
import java.util.UUID;
import java.util.function.Predicate;
import net.kyori.adventure.text.Component;
import net.kyori.adventure.text.format.NamedTextColor;
import org.bukkit.FluidCollisionMode;
import org.bukkit.Location;
import org.bukkit.Material;
import org.bukkit.Particle;
import org.bukkit.Sound;
import org.bukkit.block.Block;
import org.bukkit.block.BlockFace;
import org.bukkit.entity.Player;
import org.bukkit.util.BoundingBox;
import org.bukkit.util.RayTraceResult;
import org.bukkit.util.Vector;

import static cn.caotaicup.terrain.Field.Cell;
import static cn.caotaicup.terrain.Match.Side;

final class Weapons {
    private final Arena arena;
    private final Match match;
    private final GameEffects effects;
    private final Map<UUID, Kit> kits = new HashMap<>();

    Weapons(Arena arena, Match match, GameEffects effects) {
        this.arena = arena;
        this.match = match;
        this.effects = effects;
        match.alive.forEach(id -> kits.put(id, new Kit()));
    }

    Kit kit(Player player) { return kits.get(player.getUniqueId()); }

    private boolean red(Player player) { return match.teams.get(player.getUniqueId()) == Side.RED; }

    private void refresh(Player player) {
        Controls.materials(player, kit(player), red(player));
    }

    private void hint(Player player, String message) {
        Kit kit = kit(player);
        kit.feedback = message;
        kit.feedbackUntil = match.elapsed + 19;
        hud(player, true);
    }

    void hud(Player player) {
        hud(player, false);
    }

    private void hud(Player player, boolean immediateFeedback) {
        var kit = kit(player);
        int now = match.elapsed;
        String team = match.training ? "" : match.teams.get(player.getUniqueId()).label + "队  ";
        String status = team + "子弹 " + kit.ammo + "/" + Kit.CAPACITY;
        var next = arena.field.next();
        int slot = player.getInventory().getHeldItemSlot();
        boolean empty = slot > 1 || slot == 1 && kit.stock == 0;
        if (falling(player) && !immediateFeedback) {
            if (!kit.canRescue()) status += "  自救需要三份建材";
            else status += empty ? "  拿地形枪，右键自救！" : "  右键自救！";
        } else if (next != null && now >= next.second() * 20 - 100 && !next.inside(Arena.floor(player.getLocation()))) {
            status += "  这里快塌了！";
        } else if (now < kit.feedbackUntil) {
            status += "  " + kit.feedback;
        } else if (empty) {
            status += "  拿地形枪拆地或搭桥";
        } else if (slot == 1) {
            status += "  右键放一格";
        } else if (match.round == 1 && now < 120) {
            status += "  左键拆地   右键搭桥";
        }
        player.sendActionBar(Component.text(status, NamedTextColor.GREEN));
    }

    private boolean falling(Player player) {
        return player.getFallDistance() >= 0.35 || player.getVelocity().getY() < -0.23;
    }

    private static boolean lookingDown(Player player) {
        return player.getLocation().getPitch() >= 55;
    }

    private RayTraceResult aim(Player player, double tolerance, Predicate<Player> target) {
        Location eye = player.getEyeLocation();
        return arena.world.rayTrace(eye, eye.getDirection(), 36, FluidCollisionMode.NEVER,
                true, tolerance, entity -> entity instanceof Player other && other != player
                        && match.alive.contains(other.getUniqueId()) && target.test(other));
    }

    void fire(Player player) {
        var kit = kit(player);
        boolean blast = player.isSneaking();
        if (!kit.shoot(match.elapsed, blast)) {
            if (kit.nextShot <= match.elapsed) hint(player, blast ? "重炮需要三发子弹" : "正在补充子弹");
            return;
        }
        Side side = match.teams.get(player.getUniqueId());
        var result = aim(player, 0.12, other -> match.teams.get(other.getUniqueId()) != side);
        Location eye = player.getEyeLocation();
        Vector end = result == null ? eye.toVector().add(eye.getDirection().multiply(30)) : result.getHitPosition();
        Vector step = end.clone().subtract(eye.toVector());
        int samples = (int) Math.ceil(step.length() / 0.7);
        if (samples > 0) step.multiply(1.0 / samples);
        for (int i = 0; i < samples; i++) {
            arena.world.spawnParticle(blast ? Particle.FLAME : Particle.ELECTRIC_SPARK, eye.add(step), 1, 0, 0, 0, 0);
        }
        arena.world.playSound(player.getLocation(), Sound.ENTITY_FIREWORK_ROCKET_BLAST, 0.45f, blast ? 0.7f : 1.7f);
        if (result == null) {
            hint(player, "未命中");
            return;
        }
        Cell hit;
        if (result.getHitEntity() instanceof Player enemy) {
            hit = Arena.floor(enemy.getLocation());
        } else {
            var block = result.getHitBlock();
            if (block == null) return;
            hit = new Cell(block.getX(), block.getY(), block.getZ());
        }
        int previousHits = arena.field.targetsHit;
        boolean vein = arena.field.vein(hit);
        int removed = arena.field.demolish(hit, blast);
        int before = kit.stock;
        kit.reclaim(removed, vein);
        if (kit.stock != before) refresh(player);
        if (removed > 0) {
            effects.personal(player, Effect.ACTION);
            Location impact = arena.stand(hit, 0);
            arena.world.spawnParticle(Particle.CLOUD, impact, 12, 0.55, 0.2, 0.55, 0.035);
            arena.world.playSound(impact, Sound.BLOCK_GLASS_BREAK, 0.7f, 0.85f);
        }
        if (arena.field.targetsHit > previousHits) {
            player.playSound(player.getLocation(), Sound.ENTITY_ARROW_HIT_PLAYER, 0.7f, 1.5f);
            hint(player, "命中靶心！" + arena.field.targetsHit + "/" + arena.field.targetsTotal);
        } else {
            hint(player, removed == 0 ? "未命中" : "拆掉 " + removed + " 格");
        }
    }

    private boolean occupied(Cell cell) {
        var area = new BoundingBox(cell.x(), cell.y(), cell.z(), cell.x() + 1, cell.y() + 1, cell.z() + 1);
        for (Player player : arena.world.getPlayers()) {
            if (match.alive.contains(player.getUniqueId()) && area.overlaps(player.getBoundingBox())) return true;
        }
        return false;
    }

    void updraft(Player player) {
        Kit kit = kit(player);
        if (match.elapsed < kit.nextLift || player.isSneaking()) return;
        var origin = Arena.floor(player.getLocation());
        if (!arena.field.lift(origin) || !player.wouldCollideUsing(player.getBoundingBox().shift(0, -.035, 0))) return;
        kit.nextLift = match.elapsed + 32;
        player.setVelocity(player.getVelocity().setY(1.25));
        effects.personal(player, Effect.JUMP);
        player.setFallDistance(0);
        arena.world.spawnParticle(Particle.CLOUD, player.getLocation(), 14, .32, .15, .32, .06);
        hint(player, "跳到旁边的平台上");
    }

    void use(Player player, boolean single, Block clicked, BlockFace face) {
        var kit = kit(player);
        int tick = match.elapsed;
        if (falling(player)) {
            rescue(player, player);
            return;
        }
        if (kit.nextBuild > tick) return;
        if (kit.stock == 0) {
            hint(player, "左键拆地补充建材");
            return;
        }
        if (!single) {
            var result = aim(player, 1.0, other -> red(other) == red(player) && falling(other));
            if (result != null && result.getHitEntity() instanceof Player ally) {
                rescue(player, ally);
                return;
            }
        }
        if (single || lookingDown(player)) {
            placeOne(player, clicked, face);
            return;
        }
        Location loc = player.getLocation();
        boolean wall = player.isSneaking();
        boolean stairs = loc.getPitch() < -22;
        var plan = Field.construction(Arena.floor(loc), loc.getYaw(), wall, stairs);
        if (!build(player, plan, 8)) hint(player, "前面没有空位");
    }

    private void placeOne(Player player, Block clicked, BlockFace face) {
        Cell floor = Arena.floor(player.getLocation());
        var field = arena.field;
        // At the lip of a block the player's centre can already be over air.
        if (lookingDown(player) && !field.blocks.containsKey(floor)
                && build(player, List.of(floor), 3)) return;
        Cell target = floor.plus(0, 1, 0);
        if (clicked != null && face != null) {
            var base = new Cell(clicked.getX(), clicked.getY(), clicked.getZ());
            if (!field.blocks.containsKey(base)) {
                hint(player, "这里不能搭建");
                return;
            }
            target = base.plus(face.getModX(), face.getModY(), face.getModZ());
            if (build(player, List.of(target), 3)) return;
        }
        if (lookingDown(player) && target.equals(floor.plus(0, 1, 0))
                && field.current().inside(target) && !field.blocks.containsKey(target)) {
            // The click can reach the server before the jump rises one whole block.
            var kit = kit(player);
            kit.jumpBlock = target;
            kit.jumpUntil = match.elapsed + 7;
            hint(player, "跳起来往脚下搭");
        } else {
            hint(player, clicked == null ? "对准方块的边缘，或低头往脚下搭" : "这里不能搭建");
        }
    }

    void jumpBuild(Player player) {
        var kit = kit(player);
        var cell = kit.jumpBlock;
        if (cell == null) return;
        var floor = Arena.floor(player.getLocation());
        if (match.elapsed > kit.jumpUntil || !lookingDown(player) || falling(player)
                || floor.x() != cell.x() || floor.z() != cell.z()
                || player.getInventory().getHeldItemSlot() > 1) {
            kit.jumpBlock = null;
        } else if (floor.equals(cell)) {
            kit.jumpBlock = null;
            build(player, List.of(cell), 3);
        }
    }

    private boolean build(Player player, List<Cell> plan, int delay) {
        var kit = kit(player);
        int count = arena.field.build(plan, kit.stock, red(player) ? Material.RED_STAINED_GLASS
                : Material.BLUE_STAINED_GLASS, this::occupied);
        if (count == 0) return false;
        kit.built(count, match.elapsed, delay);
        refresh(player);
        kit.feedbackUntil = 0;
        arena.world.playSound(player.getLocation(), Sound.BLOCK_AMETHYST_BLOCK_PLACE, 1, 1.3f);
        return true;
    }

    private void rescue(Player actor, Player target) {
        Kit kit = kit(actor);
        var floor = Arena.floor(target.getLocation());
        if (!kit.canRescue()) {
            hint(actor, "救援需要三份建材");
            return;
        }
        if (!arena.field.catchPlayer(floor, this::occupied)) {
            hint(actor, "脚下没有空间或超出场地");
            return;
        }
        kit.rescue();
        refresh(actor);
        target.setVelocity(new Vector());
        target.setFallDistance(0);
        effects.personal(actor, Effect.ACTION);
        if (target != actor) effects.personal(target, Effect.ACTION);
        if (actor == target) {
            hint(actor, "接住了！");
        } else {
            kit.nextBuild = match.elapsed + 20;
            hint(actor, "接住了 " + target.getName());
            hint(target, actor.getName() + " 接住了你");
        }
        var loc = target.getLocation();
        arena.world.spawnParticle(Particle.HAPPY_VILLAGER, loc, 18, 0.6, 0.3, 0.6, 0.1);
        arena.world.playSound(loc, Sound.BLOCK_BEACON_ACTIVATE, 0.8f, 1.5f);
    }
}
