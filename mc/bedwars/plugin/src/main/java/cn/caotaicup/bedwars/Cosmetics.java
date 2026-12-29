package cn.caotaicup.bedwars;

import cn.caotaicup.bedwars.BedWarsMatch.Hit;
import cn.caotaicup.core.CaotaiCupCore;
import cn.caotaicup.core.Effect;
import cn.caotaicup.core.GameEffects;
import java.time.Duration;
import java.util.EnumSet;
import java.util.HashMap;
import java.util.HashSet;
import java.util.Map;
import java.util.Set;
import java.util.UUID;
import net.kyori.adventure.text.Component;
import net.kyori.adventure.text.format.NamedTextColor;
import net.kyori.adventure.text.format.TextDecoration;
import net.kyori.adventure.title.Title;
import org.bukkit.Bukkit;
import org.bukkit.Location;
import org.bukkit.NamespacedKey;
import org.bukkit.Particle;
import org.bukkit.Sound;
import org.bukkit.entity.Player;
import org.bukkit.entity.Projectile;
import org.bukkit.event.EventHandler;
import org.bukkit.event.EventPriority;
import org.bukkit.event.Listener;
import org.bukkit.event.entity.ProjectileLaunchEvent;
import org.bukkit.persistence.PersistentDataType;
import org.bukkit.potion.PotionEffectType;

import static cn.caotaicup.core.Effect.*;

final class Cosmetics implements Listener {
    // Bit positions from styles_v1 never follow the presentation order of the shared menu.
    private static final Effect[] LEGACY = {FINAL, BED, VICTORY, TRAIL, SOUND, MESSAGE, SHOP};
    private record Trail(Projectile entity, Player shooter, int style, int launched) {}
    private final BedWarsPlugin plugin;
    private final CaotaiCupCore core;
    private final GameEffects effects;
    private final NamespacedKey key;
    private final Map<UUID, Trail> trails = new HashMap<>();
    private final Map<UUID, Integer> sprayed = new HashMap<>();
    private final Set<UUID> welcomed = new HashSet<>();
    private int ticks;
    private long secondBedBeat;

    Cosmetics(BedWarsPlugin plugin) {
        this.plugin = plugin;
        core = plugin.core();
        effects = core.effects();
        key = new NamespacedKey(plugin, "styles_v1");
        Bukkit.getPluginManager().registerEvents(this, plugin);
    }

    void importLegacy(Player player) {
        var tags = player.getPersistentDataContainer();
        if (!tags.has(key, PersistentDataType.INTEGER)) return;
        int mask = tags.getOrDefault(key, PersistentDataType.INTEGER, 0);
        var selected = EnumSet.noneOf(Effect.class);
        for (int index = 0; index < LEGACY.length; index++) {
            if ((mask & (1 << index)) != 0) selected.add(LEGACY[index]);
        }
        effects.importStyles(player, selected);
    }

    void open(Player player) {
        effects.open(player, plugin.menu()::show, plugin.events()::previewShop);
    }

    static boolean hidden(Player player) {
        return player.isInvisible() || player.hasPotionEffect(PotionEffectType.INVISIBILITY);
    }

    private boolean maySee(Player viewer, Player subject) {
        if (viewer == subject) return true;
        if (plugin.compass().restricted(viewer) || !viewer.canSee(subject) || hidden(subject)) return false;
        return viewer.getLocation().distanceSquared(subject.getLocation()) <= 24 * 24 && viewer.hasLineOfSight(subject);
    }

    void island(Player player, ArenaMap.Base base) {
        if (!welcomed.add(player.getUniqueId())) return;
        Location spawn = base.spawn(plugin.world());
        Location flag = spawn.clone().add(spawn.getDirection().setY(0).multiply(3)).add(0, 2.15, 0);
        effects.play(player, flag, ISLAND, effects.style(player, ISLAND));
    }

    boolean canSpray(Player player) {
        return plugin.events().alive(player) && effects.style(player, SPRAY) != 0 && !hidden(player);
    }

    void spray(Player player) {
        if (!canSpray(player)) return;
        UUID id = player.getUniqueId();
        if (ticks < sprayed.getOrDefault(id, 0)) {
            Messages.tell(player, "喷绘还没干，请稍等");
            return;
        }
        var hit = player.rayTraceBlocks(5);
        Location point = player.getEyeLocation();
        var direction = point.getDirection();
        if (hit == null) point.add(direction.multiply(3.2));
        else point = hit.getHitPosition().toLocation(player.getWorld()).subtract(direction.multiply(.15));
        sprayed.put(id, ticks + 120);
        int choice = effects.style(player, SPRAY);
        for (var viewer : plugin.world().getPlayers()) {
            if (maySee(viewer, player)) effects.play(viewer, point, SPRAY, choice);
        }
    }

    void forget(UUID id) {
        sprayed.remove(id);
        trails.values().removeIf(trail -> trail.shooter.getUniqueId().equals(id));
    }

    private void bedTitle(Player viewer, String title) {
        viewer.showTitle(Title.title(Component.text(title, NamedTextColor.RED),
                Component.text("下一次死亡将被淘汰", NamedTextColor.GOLD),
                Title.Times.times(Duration.ofMillis(150), Duration.ofMillis(2100), Duration.ofMillis(450))));
    }

    void broken(Player player, ArenaMap.Base base) {
        Location point = base.bed(plugin.world()).getLocation().toCenterLocation();
        int choice = effects.style(player, BED);
        for (var viewer : plugin.world().getPlayers()) {
            boolean own = base.team().equals(plugin.match().participant(viewer.getUniqueId()).team());
            if (own) bedTitle(viewer, "你的床已被摧毁");
            Sound sound = own ? Sound.ENTITY_WITHER_DEATH : Sound.ENTITY_ENDER_DRAGON_GROWL;
            viewer.playSound(viewer.getLocation(), sound, (own ? .65f : .35f) * core.volume(viewer), 1.2f);
            if (!plugin.compass().restricted(viewer)) effects.play(viewer, point, BED, choice);
        }
    }

    private void bedBeat(Player viewer, float pitch) {
        float volume = core.volume(viewer);
        if (volume > 0) viewer.playSound(viewer.getLocation(), Sound.BLOCK_NOTE_BLOCK_BASEDRUM, volume, pitch);
    }

    void allBeds(java.util.Set<String> alreadyGone) {
        secondBedBeat = plugin.gameMillis() + 350;
        for (var viewer : plugin.world().getPlayers()) {
            bedTitle(viewer, "所有床已被摧毁");
            bedBeat(viewer, .75f);
            for (var base : plugin.map().bases()) {
                if (alreadyGone.contains(base.team()) || core.visuals(viewer) == 0) continue;
                Location point = base.bed(plugin.world()).getLocation().toCenterLocation();
                if (viewer.getLocation().distanceSquared(point) <= 24 * 24 && viewer.hasLineOfSight(point)) {
                    viewer.spawnParticle(Particle.EXPLOSION, point, 1);
                }
            }
        }
    }

    void erosionStarts() {
        for (var viewer : plugin.world().getPlayers()) {
            viewer.showTitle(Title.title(Component.text("虚空侵蚀", NamedTextColor.LIGHT_PURPLE),
                    Component.text("边界外禁建，4～5 秒后崩塌", NamedTextColor.GOLD)));
            viewer.playSound(viewer.getLocation(), Sound.ENTITY_ENDER_DRAGON_GROWL, .5f * core.volume(viewer), .85f);
        }
    }

    void warning(int seconds, boolean beds) {
        float pitch = beds ? 1f + (5 - seconds) * .22f : (seconds <= 3 ? 1.6f : 1.1f);
        for (var viewer : plugin.world().getPlayers()) {
            viewer.showTitle(Title.title(Component.text(seconds, seconds <= 3 ? NamedTextColor.RED : NamedTextColor.GOLD),
                    Component.text(beds ? "全场毁床" : "虚空侵蚀，撤往中岛", NamedTextColor.WHITE),
                    Title.Times.times(Duration.ZERO, Duration.ofMillis(750), Duration.ofMillis(150))));
            viewer.playSound(viewer.getLocation(), Sound.BLOCK_NOTE_BLOCK_PLING,
                    .55f * core.volume(viewer), pitch);
        }
    }

    private Component killLine(Component victim, Component killer, Hit cause, boolean fell, boolean chinese) {
        if (fell && killer != null) {
            String weapon = switch (cause) {
                case WIND -> "风弹";
                case EGG -> "搭桥蛋";
                case FIREBALL -> "火球";
                case TNT -> "TNT";
                case MACE -> "重锤";
                case SPEAR -> "长矛";
                case ARROW -> "箭";
                case TRIDENT -> "三叉戟";
                case GOLEM -> "铁傀儡";
                case SILVERFISH -> "蠹虫";
                default -> "";
            };
            Component line = Component.empty().append(killer);
            if (!weapon.isEmpty()) line = line.append(Component.text(" 用 ")).append(Component.text(weapon, NamedTextColor.GOLD));
            return line.append(Component.text(" 将 ")).append(victim).append(Component.text(" 击落虚空"));
        }
        // Let the client localize vanilla death messages, keeping each name in its own team color.
        if (killer == null) {
            String key = switch (cause) {
                case VOID -> "outOfWorld";
                case FALL -> "fall";
                case FIRE -> "onFire";
                case DROWN -> "drown";
                case LIGHTNING -> "lightningBolt";
                case SUFFOCATION -> "inWall";
                case TNT -> "explosion";
                default -> "generic";
            };
            return Component.translatable("death.attack." + key, chinese ? victim.appendSpace() : victim);
        }
        if (cause == Hit.GOLEM || cause == Hit.SILVERFISH) {
            return Component.empty().append(killer).append(Component.text(" 的 "))
                    .append(Component.text(cause == Hit.GOLEM ? "铁傀儡" : "蠹虫", NamedTextColor.GOLD))
                    .append(Component.text(" 击败了 ")).append(victim);
        }
        String key = switch (cause) {
            case ARROW -> "arrow";
            case TRIDENT -> "trident";
            case MACE -> "mace_smash";
            case SPEAR -> "spear";
            case TNT -> "explosion.player";
            case FIREBALL -> "fireball";
            default -> "player";
        };
        if (chinese) {
            victim = victim.appendSpace();
            killer = Component.space().append(killer).appendSpace();
        }
        return Component.translatable("death.attack." + key, victim, killer);
    }

    void death(Player victim, UUID killerId, Hit cause, BedWarsMatch.Finish finish, boolean concealed) {
        boolean fell = finish == BedWarsMatch.Finish.VOID;
        UUID id = victim.getUniqueId();
        boolean eliminated = plugin.match().participant(id).state() == BedWarsMatch.State.ELIMINATED;
        Player killer = killerId == null ? null : Bukkit.getPlayer(killerId);
        Component target = plugin.playerName(id);
        Component source = killerId == null ? null : plugin.playerName(killerId);
        Component suffix = Component.empty();
        int message = effects.style(killer, MESSAGE);
        if (message != 0) suffix = suffix.append(Component.text("，" + MESSAGE.label(message), NamedTextColor.GOLD));
        if (eliminated) suffix = suffix.appendSpace()
                .append(Component.text(killerId == null ? "已淘汰" : "最终击杀", NamedTextColor.AQUA, TextDecoration.BOLD));
        var standard = killLine(target, source, cause, fell, false).append(suffix);
        var chinese = killLine(target, source, cause, fell, true).append(suffix);
        plugin.announce(standard, chinese);
        if (eliminated) plugin.events().announceElimination(id);
        if (killer == null || !plugin.active(killer) || killer.getWorld() != plugin.world()) return;
        effects.chime(killer, effects.style(killer, SOUND));
        boolean impact = cause.meleeImpact(finish);
        if (impact) killer.playSound(killer.getLocation(), Sound.ENTITY_PLAYER_ATTACK_CRIT, .8f * core.volume(killer), 1f);

        Effect effect = eliminated ? FINAL : KILL;
        int style = effects.style(killer, effect);
        var point = victim.getLocation().add(0, .85, 0);
        for (Player viewer : plugin.world().getPlayers()) {
            if (viewer == victim) continue;
            // Off-screen void kills play beside the credited player, never at a hidden target.
            if (fell || concealed || !maySee(viewer, victim) || !viewer.hasLineOfSight(point)) {
                if (viewer == killer) effects.personal(killer, effect);
                continue;
            }
            if (impact && core.visuals(viewer) > 0) {
                viewer.spawnParticle(Particle.CRIT, point, core.visuals(viewer) * 9, .36, .52, .36, .3);
            }
            effects.play(viewer, point, effect, style);
        }
    }

    @EventHandler(priority = EventPriority.MONITOR, ignoreCancelled = true)
    public void projectile(ProjectileLaunchEvent event) {
        var shot = event.getEntity();
        if (!(shot.getShooter() instanceof Player player) || !plugin.events().alive(player)
                || shot.getWorld() != plugin.world() || hidden(player) || trails.size() >= 64) return;
        int style = effects.style(player, TRAIL);
        if (style != 0) trails.put(shot.getUniqueId(), new Trail(shot, player, style, ticks));
    }

    void update() {
        if (secondBedBeat != 0 && plugin.gameMillis() >= secondBedBeat) {
            secondBedBeat = 0;
            for (Player viewer : plugin.world().getPlayers()) bedBeat(viewer, .5f);
        }
        if (++ticks % 2 != 0 || trails.isEmpty()) return;
        trails.values().removeIf(trail -> !trail.entity.isValid() || trail.entity.isOnGround()
                || ticks - trail.launched > 100 || !plugin.events().alive(trail.shooter) || hidden(trail.shooter));
        if (trails.isEmpty()) return;
        var players = plugin.world().getPlayers();
        var audience = new HashMap<Player, java.util.List<Player>>();
        for (Trail trail : trails.values()) {
            var point = trail.entity.getLocation();
            var visible = audience.computeIfAbsent(trail.shooter, shooter -> players.stream()
                    .filter(viewer -> core.visuals(viewer) > 0 && maySee(viewer, shooter)).toList());
            for (Player viewer : visible) {
                if (viewer.canSee(trail.entity)) effects.trail(viewer, point, trail.style);
            }
        }
    }

    void clear() {
        ticks = 0;
        secondBedBeat = 0;
        trails.clear();
        sprayed.clear();
        welcomed.clear();
    }

    void announceResult(String team) {
        for (Player viewer : plugin.world().getPlayers()) {
            var member = plugin.match().participant(viewer.getUniqueId());
            boolean won = team != null && team.equals(member.team())
                    && member.state() != BedWarsMatch.State.WITHDRAWN && member.state() != BedWarsMatch.State.REMOVED;
            String title = team == null ? "平局" : won ? "胜利" : plugin.menu().label(team) + "获胜";
            var stats = plugin.match().combatStats(viewer.getUniqueId());
            viewer.showTitle(Title.title(Component.text(title, won ? NamedTextColor.GOLD : NamedTextColor.AQUA),
                    Component.text("击杀 " + stats.kills() + "  最终击杀 " + stats.finalKills()
                            + "  拆床 " + plugin.match().brokenBeds(viewer.getUniqueId())),
                    Title.Times.times(Duration.ofMillis(300), Duration.ofSeconds(4), Duration.ofSeconds(1))));
        }
    }

    void celebrate(String team) {
        if (team == null || ticks++ % 100 != 0) return;
        for (var winner : plugin.world().getPlayers()) {
            var member = plugin.match().participant(winner.getUniqueId());
            if (!team.equals(member.team()) || member.state() == BedWarsMatch.State.WITHDRAWN
                    || member.state() == BedWarsMatch.State.REMOVED) continue;
            int style = effects.style(winner, VICTORY);
            var center = winner.getLocation().add(0, .58, 0);
            for (var viewer : plugin.world().getPlayers()) {
                if (core.celebrations(viewer) && maySee(viewer, winner)) {
                    effects.play(viewer, center, VICTORY, style);
                }
            }
        }
    }
}
