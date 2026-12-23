package cn.caotaicup.bedwars;

import cn.caotaicup.core.CaotaiCupCore;
import java.time.Duration;
import java.util.HashMap;
import java.util.List;
import java.util.Map;
import java.util.UUID;
import net.kyori.adventure.text.Component;
import net.kyori.adventure.text.format.NamedTextColor;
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
        FINAL(Material.DIAMOND_SWORD, "终杀", "碎星"),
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

    Cosmetics(BedWarsPlugin plugin) {
        this.plugin = plugin;
        key = new NamespacedKey(plugin, "styles_v1");
        Bukkit.getPluginManager().registerEvents(this, plugin);
    }

    private boolean selected(Player player, Style style) {
        return player != null && (player.getPersistentDataContainer().getOrDefault(key,
                PersistentDataType.INTEGER, 0) & (1 << style.ordinal())) != 0;
    }

    boolean ocean(Player player) { return selected(player, Style.SHOP); }

    void open(Player player) {
        Page page = new Page();
        for (Style style : Style.values()) {
            boolean active = selected(player, style);
            var item = new ItemStack(style.icon);
            item.editMeta(meta -> {
                meta.displayName(Component.text(style.title + " · " + (active ? style.name : "默认"), NamedTextColor.AQUA));
                meta.lore(List.of(Component.text("左键切换为" + (active ? "默认" : style.name), NamedTextColor.WHITE),
                        Component.text("右键预览 · " + style.name, NamedTextColor.GRAY)));
            });
            page.inventory.setItem(19 + style.ordinal(), item);
        }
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
            case MESSAGE -> Messages.tell(player, "预览：" + player.getName() + " 送对手下班了");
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

    void broken(Player player, ArenaMap.Base base) {
        var loc = base.bed(plugin.world()).getLocation().toCenterLocation();
        boolean petals = selected(player, Style.BED);
        for (var viewer : plugin.world().getPlayers()) {
            if (base.team().equals(plugin.match().participant(viewer.getUniqueId()).team())) {
                viewer.showTitle(Title.title(Component.text("床已被摧毁", NamedTextColor.RED),
                        Component.text("下一次死亡将被淘汰", NamedTextColor.YELLOW)));
                viewer.playSound(viewer.getLocation(), Sound.ENTITY_WITHER_DEATH, .55f * core.volume(viewer), 1.15f);
            }
            if (core.visuals(viewer) > 0) {
                viewer.spawnParticle(petals ? Particle.CHERRY_LEAVES : Particle.CLOUD, loc,
                        core.visuals(viewer) * 10, .65, .4, .65, .04);
            }
        }
    }

    void death(Player victim, UUID killerId, boolean fell) {
        var match = plugin.match();
        var state = match.participant(victim.getUniqueId());
        boolean eliminated = state.state() == BedWarsMatch.State.ELIMINATED;
        Player killer = killerId == null ? null : Bukkit.getPlayer(killerId);
        String text = victim.getName() + (fell ? " 掉入虚空" : " 阵亡");
        if (killer != null && killer != victim) {
            text = selected(killer, Style.MESSAGE) ? killer.getName() + " 送 " + victim.getName() + " 下班了"
                    : killer.getName() + (fell ? " 将 " : " 击杀了 ") + victim.getName() + (fell ? " 击落虚空" : "");
            sound(killer, selected(killer, Style.SOUND));
        }
        plugin.announce((eliminated ? "终杀 · " : "") + text);
        if (eliminated) {
            plugin.events().announceElimination(victim.getUniqueId());
            for (var viewer : plugin.world().getPlayers()) {
                if (core.visuals(viewer) > 0) viewer.spawnParticle(selected(killer, Style.FINAL)
                                ? Particle.END_ROD : Particle.CLOUD, victim.getLocation().add(0, 1, 0),
                        12 * core.visuals(viewer), .35, .5, .35, .07);
            }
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
                    Component.text("击杀 " + stats.kills() + " · 终杀 " + stats.finalKills()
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
