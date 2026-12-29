package cn.caotaicup.core;

import java.util.ArrayList;
import java.util.HashMap;
import java.util.List;
import java.util.Map;
import java.util.Set;
import java.util.UUID;
import java.util.function.Consumer;
import net.kyori.adventure.bossbar.BossBar;
import net.kyori.adventure.text.Component;
import net.kyori.adventure.text.format.NamedTextColor;
import org.bukkit.Bukkit;
import org.bukkit.Location;
import org.bukkit.Material;
import org.bukkit.Sound;
import org.bukkit.SoundCategory;
import org.bukkit.entity.Player;
import org.bukkit.event.EventHandler;
import org.bukkit.event.EventPriority;
import org.bukkit.event.Listener;
import org.bukkit.event.player.PlayerTeleportEvent;

import static cn.caotaicup.core.Effect.*;
import static net.kyori.adventure.text.format.NamedTextColor.*;

/** One server task services all short effects. Only a game's authoritative event chooses its recipients. */
public final class GameEffects implements Listener {
    private static final List<Effect> DEMO = List.of(PICKUP, JUMP, ACTION, HIT, TRAIL, KILL, SOUND, FINAL, DEATH,
            BED, ISLAND, SPRAY, MESSAGE, VICTORY);
    private static final int MAX_SCENES = 5;
    private final CaotaiCupCore core;
    private final Preferences preferences;
    private final EffectMenu menu;
    private final SharedEffects shared;
    private final List<EffectScene> scenes = new ArrayList<>();
    private final Map<UUID, Preview> previews = new HashMap<>();
    private final Map<UUID, Receipt> receipts = new HashMap<>();
    private int tick;

    private static final class Preview {
        final Player player;
        final List<Effect> effects;
        int index;
        int delay;

        Preview(Player player, Effect single) {
            this.player = player;
            effects = single == null ? DEMO : List.of(single);
        }
    }

    private static final class Receipt {
        final Player player;
        final PickupBurst batch = new PickupBurst();
        final BossBar bar = BossBar.bossBar(Component.empty(), 1, BossBar.Color.YELLOW, BossBar.Overlay.PROGRESS);
        boolean retro;
        boolean sound;
        boolean preview;
        int expires;
        int nextGlyph;

        Receipt(Player player) { this.player = player; }
    }

    GameEffects(CaotaiCupCore core, Preferences preferences) {
        this.core = core;
        this.preferences = preferences;
        menu = new EffectMenu(core, preferences);
        shared = new SharedEffects(this, System.getProperty("caotaicup.mode", ""));
        var plugins = Bukkit.getPluginManager();
        plugins.registerEvents(this, core);
        plugins.registerEvents(menu, core);
        if (shared.enabled()) plugins.registerEvents(shared, core);
        Bukkit.getScheduler().runTaskTimer(core, this::advance, 1, 1);
    }

    public int style(Player player, Effect effect) {
        return player == null ? 0 : preferences.style(player, effect);
    }

    public void importStyles(Player player, Set<Effect> selected) {
        preferences.importStyles(player, selected);
    }

    public void open(Player player, Consumer<Player> back, Consumer<Player> shopPreview) {
        menu.open(player, back, shopPreview);
    }

    public Material shopGlass(Player player, int slot) {
        return EffectMenu.sceneGlass(style(player, SHOP), slot);
    }

    public void receive(Player player, Material type, int count, boolean retro, boolean sound) {
        if (count <= 0 || !player.isOnline()) return;
        if (style(player, PICKUP) == 0 && style(player, GLYPH) == 0) return;
        Receipt current = receipts.get(player.getUniqueId());
        if (current != null && current.preview) dismiss(player);
        var receipt = receipts.computeIfAbsent(player.getUniqueId(), id -> new Receipt(player));
        receipt.retro = retro;
        receipt.sound |= sound;
        receipt.batch.received(type, count, tick);
        receipt.expires = tick + 32;
    }

    private static Component resource(Material type, boolean retro, int count) {
        String name;
        NamedTextColor color;
        switch (type) {
            case IRON_INGOT -> { name = retro ? "银" : "铁"; color = WHITE; }
            case COPPER_INGOT -> { name = "铜"; color = GOLD; }
            case GOLD_INGOT -> { name = "金"; color = YELLOW; }
            case DIAMOND -> { name = "钻石"; color = AQUA; }
            case EMERALD -> { name = "绿宝石"; color = GREEN; }
            default -> throw new IllegalArgumentException("未知资源：" + type);
        }
        return Component.text(name + " +" + count, color);
    }

    private boolean updateReceipt(Receipt receipt) {
        Player player = receipt.player;
        int choice = style(player, PICKUP);
        if (!player.isOnline() || tick >= receipt.expires) {
            player.hideBossBar(receipt.bar);
            return true;
        }
        var items = receipt.batch.drain(tick);
        if (items.isEmpty()) return false;
        var gem = PickupGlyph.from(items, receipt.retro);
        if (gem != null && tick >= receipt.nextGlyph) {
            int glyph = style(player, GLYPH);
            if (receipt.preview) PickupGlyph.flash(player, gem, Math.max(1, glyph), 2);
            else PickupGlyph.flash(player, gem, glyph, core.visuals(player));
            receipt.nextGlyph = tick + PickupGlyph.INTERVAL;
            receipt.expires = Math.max(receipt.expires, receipt.nextGlyph);
        }
        if (!receipt.preview && choice == 0) {
            player.hideBossBar(receipt.bar);
            receipt.sound = false;
            return false;
        }
        if (receipt.sound && core.volume(player) > 0) {
            player.playSound(player.getLocation(), Sound.ENTITY_ITEM_PICKUP, SoundCategory.PLAYERS,
                    core.volume(player) * .14f, choice == 2 ? 1.4f : 1.8f);
            receipt.sound = false;
        }
        if (receipt.preview || core.visuals(player) > 0) {
            var line = Component.text();
            if (receipt.preview) line.append(Component.text("预览  ", GRAY));
            for (var entry : items.entrySet()) {
                line.append(resource(entry.getKey(), receipt.retro, entry.getValue())).append(Component.text("  "));
            }
            receipt.bar.name(line.build()).color(choice == 2 ? BossBar.Color.YELLOW : BossBar.Color.GREEN);
            player.showBossBar(receipt.bar);
            if (!receipt.preview && core.visuals(player) == 2) {
                play(player, player.getLocation().add(0, .25, 0), PICKUP, choice);
            }
        }
        return false;
    }

    public void chime(Player player, int choice) {
        float volume = core.volume(player);
        if (choice == 0 || volume == 0) return;
        player.playSound(player.getLocation(), choice == 2 ? Sound.BLOCK_NOTE_BLOCK_CHIME
                : Sound.ENTITY_EXPERIENCE_ORB_PICKUP, volume, 1f);
        if (choice == 2) player.playSound(player.getLocation(), Sound.BLOCK_NOTE_BLOCK_CHIME, volume * .65f, 1.5f);
    }

    public void trail(Player viewer, Location point, int choice) {
        if (choice == 0 || viewer.getWorld() != point.getWorld()) return;
        int level = core.visuals(viewer);
        if (level == 0 || level == 1 && tick % 6 != 0) return;
        if (viewer.getLocation().distanceSquared(point) > 24 * 24 || !viewer.hasLineOfSight(point)) return;
        EffectScene.trail(viewer, point, choice);
    }

    public void personal(Player player, Effect effect) {
        int choice = style(player, effect);
        if (choice == 0 || core.visuals(player) == 0) return;
        Location anchor;
        if (effect == VICTORY) {
            // Waiting decks look down across a railing. Never bury the podium under the floor.
            Location feet = player.getLocation().add(0, .61, 0);
            anchor = feet.clone().add(feet.getDirection().setY(0).multiply(1.45));
            if (!player.hasLineOfSight(anchor)) anchor = feet;
        } else {
            anchor = inFront(player, 1.25);
            if (!player.hasLineOfSight(anchor)) anchor = player.getEyeLocation().subtract(0, .36, 0);
        }
        play(player, anchor, effect, choice);
    }

    private static Location inFront(Player player, double distance) {
        var eye = player.getEyeLocation();
        return eye.add(eye.getDirection().multiply(distance)).subtract(0, .3, 0);
    }

    public void play(Player viewer, Location origin, Effect effect, int choice) {
        if (choice == 0 || core.visuals(viewer) == 0 || viewer.getWorld() != origin.getWorld()) return;
        if (viewer.getLocation().distanceSquared(origin) > 32 * 32) return;
        schedule(new EffectScene(viewer, origin, effect, choice, false));
    }

    private void schedule(EffectScene scene) {
        // Merge repeated damage and cap all scene types together per viewer.
        int count = 0;
        for (EffectScene active : scenes) {
            if (active.viewer != scene.viewer) continue;
            if (!scene.preview && active.effect == scene.effect
                    && (scene.effect == HIT || scene.effect == ACTION || scene.effect == JUMP || scene.effect == PICKUP)) return;
            if (++count >= MAX_SCENES && !scene.preview) return;
        }
        scenes.add(scene);
    }

    void preview(Player player, Effect single) {
        endPreview(player);
        previews.put(player.getUniqueId(), new Preview(player, single));
    }

    public void endPreview(Player player) {
        previews.remove(player.getUniqueId());
        scenes.removeIf(scene -> {
            if (!scene.preview || scene.viewer != player) return false;
            scene.close();
            return true;
        });
        var receipt = receipts.get(player.getUniqueId());
        if (receipt != null && receipt.preview) dismiss(player);
    }

    private boolean updatePreview(Preview preview) {
        Player player = preview.player;
        if (preview.delay-- > 0) return false;
        if (preview.index == preview.effects.size()) return true;
        Effect effect = preview.effects.get(preview.index++);
        int choice = Math.max(1, style(player, effect));
        String label = effect == MESSAGE ? "你击败了对手，" + effect.label(choice)
                : effect.title + "：" + effect.label(choice);
        player.sendActionBar(Component.text(label, AQUA));
        Location eye = player.getEyeLocation();
        eye.setPitch(Math.clamp(eye.getPitch(), -22f, 7f));
        Location anchor = eye.clone().add(eye.getDirection().multiply(2.8)).subtract(0, .25, 0);
        if (!player.hasLineOfSight(anchor)) anchor = eye.clone().add(eye.getDirection().multiply(1.1));
        if (effect == VICTORY || effect == FINAL || effect == BED) anchor.subtract(0, .65, 0);
        if (effect == SOUND) chime(player, choice);
        if (effect == GLYPH) PickupGlyph.flash(player, PickupGlyph.Gem.DIAMOND, choice, 2);
        if (effect == PICKUP && !receipts.containsKey(player.getUniqueId())) {
            var receipt = new Receipt(player);
            receipt.preview = true;
            receipt.batch.received(Material.IRON_INGOT, 4, tick);
            receipt.batch.received(Material.GOLD_INGOT, 1, tick);
            receipt.batch.received(Material.EMERALD, 2, tick);
            receipt.expires = tick + 25;
            receipts.put(player.getUniqueId(), receipt);
        }
        if (effect != SOUND && effect != MESSAGE && effect != GLYPH) {
            schedule(new EffectScene(player, anchor, effect, choice, true));
        }
        preview.delay = effect == VICTORY || effect == ISLAND || effect == SPRAY ? 57 : 24;
        return false;
    }

    private void advance() {
        if (!Bukkit.getServerTickManager().isRunningNormally()) return;
        tick++;
        shared.tick(tick);
        if (!previews.isEmpty()) {
            for (Preview preview : List.copyOf(previews.values())) {
                if (!preview.player.isOnline() || preview.player.isSneaking()) endPreview(preview.player);
                else if (updatePreview(preview)) previews.remove(preview.player.getUniqueId());
            }
        }
        if (!receipts.isEmpty()) receipts.values().removeIf(this::updateReceipt);
        if (scenes.isEmpty()) return;
        scenes.removeIf(scene -> {
            try {
                if (scene.advance(core)) return false;
            } catch (RuntimeException error) {
                core.getLogger().log(java.util.logging.Level.WARNING, "[草台杯] 已结束异常特效 " + scene.effect, error);
            }
            scene.close();
            return true;
        });
    }

    private void dismiss(Player player) {
        Receipt old = receipts.remove(player.getUniqueId());
        if (old != null) player.hideBossBar(old.bar);
    }

    @EventHandler(priority = EventPriority.MONITOR, ignoreCancelled = true)
    public void teleport(PlayerTeleportEvent event) {
        clear(event.getPlayer());
    }

    public void clear(Player player) {
        previews.remove(player.getUniqueId());
        dismiss(player);
        shared.forget(player);
        scenes.removeIf(scene -> {
            if (scene.viewer != player) return false;
            scene.close();
            return true;
        });
    }

    void close() {
        scenes.forEach(EffectScene::close);
        scenes.clear();
        previews.clear();
        receipts.values().forEach(receipt -> receipt.player.hideBossBar(receipt.bar));
        receipts.clear();
        shared.clear();
    }
}
