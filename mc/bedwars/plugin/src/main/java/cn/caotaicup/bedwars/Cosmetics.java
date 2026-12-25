package cn.caotaicup.bedwars;

import cn.caotaicup.bedwars.BedWarsMatch.Hit;
import cn.caotaicup.core.CaotaiCupCore;
import java.time.Duration;
import java.util.HashMap;
import java.util.Map;
import java.util.UUID;
import net.kyori.adventure.text.Component;
import net.kyori.adventure.text.format.NamedTextColor;
import net.kyori.adventure.text.format.TextDecoration;
import net.kyori.adventure.title.Title;
import org.bukkit.Bukkit;
import org.bukkit.Location;
import org.bukkit.Material;
import org.bukkit.NamespacedKey;
import org.bukkit.Particle;
import org.bukkit.Sound;
import org.bukkit.entity.Player;
import org.bukkit.entity.Projectile;
import org.bukkit.event.EventHandler;
import org.bukkit.event.Listener;
import org.bukkit.event.entity.ProjectileLaunchEvent;
import org.bukkit.event.inventory.InventoryClickEvent;
import org.bukkit.inventory.Inventory;
import org.bukkit.inventory.InventoryHolder;
import org.bukkit.inventory.ItemStack;
import org.bukkit.persistence.PersistentDataType;
import org.bukkit.plugin.java.JavaPlugin;

final class Cosmetics implements Listener {
    private enum Style {
        FINAL(Material.DIAMOND_SWORD, "最终击杀", "碎星"),
        BED(Material.RED_BED, "拆床", "落樱"),
        WIN(Material.FIREWORK_ROCKET, "胜利之舞", "环形星轨"),
        TRAIL(Material.ARROW, "投掷拖尾", "青焰"),
        SOUND(Material.NOTE_BLOCK, "击杀音效", "双音风铃"),
        MESSAGE(Material.PAPER, "击杀消息", "下班打卡"),
        SHOP(Material.CHEST, "商店皮肤", "深海集市");

        final Material icon;
        final String title;
        final String name;

        Style(Material icon, String title, String name) {
            this.icon = icon;
            this.title = title;
            this.name = name;
        }
    }

    private record Trail(Projectile entity, UUID match) {}
    private static final class Page implements InventoryHolder {
        final Inventory inventory = Bukkit.createInventory(this, 54, Component.text("起床战争 · 装扮"));
        @Override public Inventory getInventory() { return inventory; }
    }

    private final BedWarsPlugin plugin;
    private final CaotaiCupCore core = JavaPlugin.getPlugin(CaotaiCupCore.class);
    private final NamespacedKey key;
    private final Map<UUID, Trail> trails = new HashMap<>();
    private int ticks;
    private long secondBedBeat;

    Cosmetics(BedWarsPlugin plugin) {
        this.plugin = plugin;
        key = new NamespacedKey(plugin, "styles_v1");
        Bukkit.getPluginManager().registerEvents(this, plugin);
    }

    private boolean selected(Player player, Style style) {
        return !plugin.retro() && player != null && (player.getPersistentDataContainer().getOrDefault(key,
                PersistentDataType.INTEGER, 0) & (1 << style.ordinal())) != 0;
    }

    boolean ocean(Player player) { return selected(player, Style.SHOP); }

    void open(Player player) {
        Page page = new Page();
        for (Style style : Style.values()) {
            boolean active = selected(player, style);
            var item = new ItemStack(style.icon);
            String title = (active ? "◆ " : "") + style.title + " · " + style.name;
            item.editMeta(meta -> meta.itemName(Component.text(title, active ? NamedTextColor.AQUA : NamedTextColor.WHITE)));
            page.inventory.setItem(19 + style.ordinal(), item);
        }
        page.inventory.setItem(50, Messages.controls("左键启用，再点恢复默认", "右键预览", "◆ 已启用"));
        player.openInventory(page.inventory);
    }

    @EventHandler public void click(InventoryClickEvent event) {
        if (!(event.getView().getTopInventory().getHolder() instanceof Page page)) return;
        event.setCancelled(true);
        int index = event.getRawSlot() - 19;
        if (!(event.getWhoClicked() instanceof Player player) || index < 0 || index >= Style.values().length) return;
        boolean preview = event.isRightClick();
        if (!preview && !event.isLeftClick()) return;
        Style style = Style.values()[index];
        Bukkit.getScheduler().runTask(plugin, () -> {
            if (!plugin.active(player) || player.getOpenInventory().getTopInventory() != page.inventory) return;
            if (preview) {
                player.closeInventory();
                preview(player, style);
            } else {
                var tags = player.getPersistentDataContainer();
                int mask = tags.getOrDefault(key, PersistentDataType.INTEGER, 0);
                tags.set(key, PersistentDataType.INTEGER, mask ^ (1 << index));
                core.cue(player);
                open(player);
            }
        });
    }

    private void preview(Player player, Style style) {
        Location ahead = player.getEyeLocation().add(player.getEyeLocation().getDirection().multiply(2));
        switch (style) {
            case SOUND -> sound(player, true);
            case MESSAGE -> Messages.tell(player, "预览： " + player.getName() + " 击败了对手 · 下班了");
            case SHOP -> plugin.events().previewShop(player);
            case FINAL -> player.spawnParticle(Particle.END_ROD, ahead, 22, .4, .6, .4, .05);
            case BED -> player.spawnParticle(Particle.CHERRY_LEAVES, ahead, 24, .8, .5, .8, .05);
            case TRAIL -> player.spawnParticle(Particle.SOUL_FIRE_FLAME, ahead, 12, .3, .1, .3, .02);
            case WIN -> {
                for (int i = 0; i < 20; i++) {
                    int step = i;
                    UUID matchId = plugin.match().id();
                    Bukkit.getScheduler().runTaskLater(plugin, () -> {
                        if (plugin.active(player) && plugin.ready() && matchId.equals(plugin.match().id())) {
                            stars(player, player.getLocation(), step);
                        }
                    }, i * 2L);
                }
            }
        }
    }

    private void sound(Player player, boolean chime) {
        float volume = core.volume(player);
        if (volume == 0) return;
        player.playSound(player.getLocation(), chime ? Sound.BLOCK_NOTE_BLOCK_CHIME
                : Sound.ENTITY_EXPERIENCE_ORB_PICKUP, volume, 1f);
        if (chime) player.playSound(player.getLocation(), Sound.BLOCK_NOTE_BLOCK_CHIME, volume * .65f, 1.5f);
    }

    private void bedBurst(Player viewer, ArenaMap.Base base, boolean petals) {
        int level = core.visuals(viewer);
        if (level == 0) return;
        Location point = base.bed(plugin.world()).getLocation().toCenterLocation();
        if (viewer.getLocation().distanceSquared(point) > 96 * 96) return;
        viewer.spawnParticle(Particle.EXPLOSION, point, 1);
        viewer.spawnParticle(petals ? Particle.CHERRY_LEAVES : Particle.FIREWORK, point,
                14 * level, .65, .45, .65, .09);
    }

    private void bedTitle(Player viewer, String title) {
        viewer.showTitle(Title.title(Component.text(title, NamedTextColor.RED),
                Component.text("下一次死亡将被淘汰", NamedTextColor.GOLD),
                Title.Times.times(Duration.ofMillis(150), Duration.ofMillis(2100), Duration.ofMillis(450))));
    }

    void broken(Player player, ArenaMap.Base base) {
        boolean petals = selected(player, Style.BED);
        for (var viewer : plugin.world().getPlayers()) {
            boolean own = base.team().equals(plugin.match().participant(viewer.getUniqueId()).team());
            if (own) bedTitle(viewer, "你的床已被摧毁");
            Sound sound = own ? Sound.ENTITY_WITHER_DEATH : Sound.ENTITY_ENDER_DRAGON_GROWL;
            viewer.playSound(viewer.getLocation(), sound, (own ? .65f : .35f) * core.volume(viewer), 1.2f);
            bedBurst(viewer, base, petals);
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
                if (!alreadyGone.contains(base.team())) bedBurst(viewer, base, false);
            }
        }
    }

    void erosionStarts() {
        for (var viewer : plugin.world().getPlayers()) {
            viewer.showTitle(Title.title(Component.text("虚空侵蚀", NamedTextColor.LIGHT_PURPLE),
                    Component.text("边界外禁建 · 4～5 秒后崩塌", NamedTextColor.GOLD)));
            viewer.playSound(viewer.getLocation(), Sound.ENTITY_ENDER_DRAGON_GROWL, .5f * core.volume(viewer), .85f);
        }
    }

    void warning(int seconds, boolean beds) {
        float pitch = beds ? 1f + (5 - seconds) * .22f : (seconds <= 3 ? 1.6f : 1.1f);
        for (var viewer : plugin.world().getPlayers()) {
            viewer.showTitle(Title.title(Component.text(seconds, seconds <= 3 ? NamedTextColor.RED : NamedTextColor.GOLD),
                    Component.text(beds ? "全场毁床" : "虚空侵蚀 · 撤往中岛", NamedTextColor.WHITE),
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

    void death(Player victim, UUID killerId, Hit cause, BedWarsMatch.Finish finish) {
        boolean fell = finish == BedWarsMatch.Finish.VOID;
        UUID id = victim.getUniqueId();
        boolean eliminated = plugin.match().participant(id).state() == BedWarsMatch.State.ELIMINATED;
        Player killer = killerId == null ? null : Bukkit.getPlayer(killerId);
        Component target = plugin.playerName(id);
        Component source = killerId == null ? null : plugin.playerName(killerId);
        Component suffix = Component.empty();
        if (selected(killer, Style.MESSAGE)) suffix = suffix.append(Component.text(" · 下班了", NamedTextColor.GOLD));
        if (eliminated) suffix = suffix.appendSpace()
                .append(Component.text("最终击杀", NamedTextColor.AQUA, TextDecoration.BOLD));
        var standard = killLine(target, source, cause, fell, false).append(suffix);
        var chinese = killLine(target, source, cause, fell, true).append(suffix);
        plugin.announce(standard, chinese);
        if (eliminated) plugin.events().announceElimination(id);
        boolean impact = killerId != null && cause.meleeImpact(finish);
        if (killer != null && killer.getWorld() == plugin.world()) {
            sound(killer, selected(killer, Style.SOUND));
            if (impact) {
                killer.playSound(killer.getLocation(), Sound.ENTITY_PLAYER_ATTACK_CRIT, .8f * core.volume(killer), 1f);
            }
        }
        if (!impact && !eliminated) return;
        Location point = victim.getLocation().add(0, 1, 0);
        for (var viewer : plugin.world().getPlayers()) {
            int level = core.visuals(viewer);
            if (level == 0) continue;
            if (impact) viewer.spawnParticle(Particle.CRIT, point, level * 14, .36, .52, .36, .3);
            if (eliminated) viewer.spawnParticle(selected(killer, Style.FINAL) ? Particle.END_ROD : Particle.FIREWORK,
                    point, level * 12, .35, .5, .35, .07);
        }
    }

    @EventHandler(ignoreCancelled = true) public void projectile(ProjectileLaunchEvent event) {
        var shot = event.getEntity();
        if (shot.getShooter() instanceof Player player && plugin.active(player) && plugin.ready()
                && shot.getWorld() == plugin.world() && selected(player, Style.TRAIL)) {
            trails.put(shot.getUniqueId(), new Trail(shot, plugin.match().id()));
        }
    }

    void update() {
        if (secondBedBeat != 0 && plugin.gameMillis() >= secondBedBeat) {
            secondBedBeat = 0;
            for (Player viewer : plugin.world().getPlayers()) bedBeat(viewer, .5f);
        }
        if (++ticks % 2 != 0) return;
        trails.values().removeIf(trail -> !trail.entity.isValid() || !trail.match.equals(plugin.match().id()));
        for (Trail trail : trails.values()) {
            for (Player viewer : plugin.world().getPlayers()) {
                int level = core.visuals(viewer);
                if (level == 2 || level == 1 && ticks % 6 == 0) {
                    viewer.spawnParticle(Particle.SOUL_FIRE_FLAME, trail.entity.getLocation(), 1, 0, 0, 0, 0);
                }
            }
        }
    }

    void clear() {
        ticks = 0;
        secondBedBeat = 0;
        trails.clear();
    }

    void announceResult(String team) {
        for (Player viewer : plugin.world().getPlayers()) {
            var member = plugin.match().participant(viewer.getUniqueId());
            boolean won = team != null && team.equals(member.team())
                    && member.state() != BedWarsMatch.State.WITHDRAWN && member.state() != BedWarsMatch.State.REMOVED;
            String title = team == null ? "平局" : won ? "胜利" : plugin.menu().label(team) + "获胜";
            var stats = plugin.match().combatStats(viewer.getUniqueId());
            viewer.showTitle(Title.title(Component.text(title, won ? NamedTextColor.GOLD : NamedTextColor.AQUA),
                    Component.text("击杀 " + stats.kills() + " · 最终击杀 " + stats.finalKills()
                            + " · 拆床 " + plugin.match().brokenBeds(viewer.getUniqueId())),
                    Title.Times.times(Duration.ofMillis(300), Duration.ofSeconds(4), Duration.ofSeconds(1))));
        }
    }

    private void stars(Player viewer, Location center, int tick) {
        double angle = tick * .35;
        viewer.spawnParticle(Particle.END_ROD, center.clone().add(Math.cos(angle) * 1.4,
                1 + Math.sin(tick * .4) * .6, Math.sin(angle) * 1.4), 2, .1, .1, .1, 0);
    }

    void celebrate(String team) {
        if (team == null || ++ticks % 3 != 0) return;
        var players = plugin.world().getPlayers();
        for (var viewer : players) {
            if (!core.celebrations(viewer) || core.visuals(viewer) == 0) continue;
            if (core.visuals(viewer) == 1 && ticks % 9 != 0) continue;
            for (var winner : players) {
                var member = plugin.match().participant(winner.getUniqueId());
                if (!team.equals(member.team()) || member.state() == BedWarsMatch.State.WITHDRAWN
                        || member.state() == BedWarsMatch.State.REMOVED) continue;
                if (selected(winner, Style.WIN)) stars(viewer, winner.getLocation(), ticks);
                else if (ticks % 15 == 0) viewer.spawnParticle(Particle.HAPPY_VILLAGER,
                        winner.getLocation().add(0, 1.5, 0), 4, .5, .4, .5, .1);
            }
        }
    }
}
