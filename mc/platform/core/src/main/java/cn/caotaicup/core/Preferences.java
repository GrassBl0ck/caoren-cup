package cn.caotaicup.core;

import java.io.IOException;
import java.nio.file.Files;
import java.nio.file.Path;
import java.nio.file.StandardCopyOption;
import java.util.HashMap;
import java.util.Map;
import java.util.UUID;
import java.util.logging.Level;
import net.kyori.adventure.text.Component;
import net.kyori.adventure.text.format.NamedTextColor;
import org.bukkit.Bukkit;
import org.bukkit.Material;
import org.bukkit.SoundCategory;
import org.bukkit.configuration.file.YamlConfiguration;
import org.bukkit.entity.Player;
import org.bukkit.event.EventHandler;
import org.bukkit.event.Listener;
import org.bukkit.event.inventory.InventoryClickEvent;
import org.bukkit.event.inventory.InventoryDragEvent;
import org.bukkit.inventory.Inventory;
import org.bukkit.inventory.InventoryHolder;
import org.bukkit.inventory.ItemStack;

final class Preferences implements Listener {
    private static final int DEFAULT_MUSIC = 30;
    private final CaotaiCupCore plugin;
    private final Path directory;
    private final Map<UUID, YamlConfiguration> cache = new HashMap<>();

    private static final class Page implements InventoryHolder {
        private final Inventory inventory = Bukkit.createInventory(this, 54, Component.text("个人设置"));
        @Override public Inventory getInventory() { return inventory; }

        void button(int slot, Material type, String title) {
            ItemStack stack = new ItemStack(type);
            stack.editMeta(meta -> meta.itemName(Component.text(title, NamedTextColor.WHITE)));
            inventory.setItem(slot, stack);
        }
    }

    Preferences(CaotaiCupCore plugin, Path directory) {
        this.plugin = plugin;
        this.directory = directory;
    }

    void load(Player player) {
        UUID id = player.getUniqueId();
        try {
            var config = new YamlConfiguration();
            Path file = directory.resolve(id + ".yml");
            if (!Files.notExists(file)) config.load(file.toFile());
            cache.put(id, config);
        } catch (Exception error) {
            plugin.getLogger().log(Level.WARNING, "[草台杯] 偏好读取失败，保留原件", error);
        }
    }

    void forget(UUID id) { cache.remove(id); }

    static boolean owns(InventoryHolder holder) { return holder instanceof Page; }

    private static int musicPercent(YamlConfiguration config) {
        return Math.clamp(config.getInt("music", DEFAULT_MUSIC), 0, 100);
    }

    float musicVolume(UUID id, CaotaiCupCore.MusicScene scene) {
        return musicVolume(cache.get(id), scene);
    }

    static float musicVolume(YamlConfiguration config, CaotaiCupCore.MusicScene scene) {
        if (config == null || scene == CaotaiCupCore.MusicScene.SILENT) return 0;
        String key = scene == CaotaiCupCore.MusicScene.LOBBY ? "lobbyMusic" : "gameMusic";
        return config.getBoolean(key, true) ? musicPercent(config) / 100f : 0;
    }

    int visuals(Player player) {
        var config = cache.get(player.getUniqueId());
        if (config == null) return 2;
        return switch (config.getString("visual", "完整")) {
            case "精简" -> 1;
            case "关闭" -> 0;
            default -> 2;
        };
    }

    boolean celebrate(Player player) {
        var config = cache.get(player.getUniqueId());
        return config == null || config.getBoolean("celebrate", true);
    }

    float volume(Player player) {
        return effectsVolume(cache.get(player.getUniqueId()));
    }

    static float effectsVolume(YamlConfiguration config) {
        return config == null ? 1.0f : Math.clamp(config.getInt("effects", 100), 0, 100) / 100.0f;
    }

    void cue(Player player) {
        float level = volume(player);
        if (level > 0) player.playSound(player, "caotaicup:confirm", SoundCategory.PLAYERS, level, 1);
    }

    private static String toggle(YamlConfiguration config, String key) {
        return config.getBoolean(key, true) ? "开" : "关";
    }

    void open(Player player) {
        var config = cache.get(player.getUniqueId());
        if (config == null) {
            player.sendMessage(CaotaiCupCore.notice(NamedTextColor.GREEN, "个人设置无法读取"));
            return;
        }
        var page = new Page();
        page.button(10, Material.NOTE_BLOCK, "音效： " + config.getInt("effects", 100) + "% · 左减右加");
        page.button(29, Material.SPYGLASS, "视觉效果：" + config.getString("visual", "完整"));
        page.button(31, Material.FIREWORK_ROCKET, "庆祝：" + toggle(config, "celebrate"));
        page.button(46, Material.SUNFLOWER, "标准视觉");
        page.button(52, Material.FEATHER, "精简视觉");
        page.button(49, Material.MILK_BUCKET, "恢复默认");
        player.openInventory(page.inventory);
    }

    @EventHandler public void drag(InventoryDragEvent event) {
        if (event.getView().getTopInventory().getHolder() instanceof Page) event.setCancelled(true);
    }

    @EventHandler public void click(InventoryClickEvent event) {
        if (!(event.getView().getTopInventory().getHolder() instanceof Page page)) return;
        event.setCancelled(true);
        if (!(event.getWhoClicked() instanceof Player player) || !(event.isLeftClick() || event.isRightClick())) return;
        int slot = event.getRawSlot();
        int delta = event.isRightClick() ? 10 : -10;
        Bukkit.getScheduler().runTask(plugin, () -> {
            if (!player.isOnline() || player.getOpenInventory().getTopInventory() != page.inventory) return;
            update(player, slot, delta);
        });
    }

    static boolean edit(YamlConfiguration config, int slot, int delta) {
        switch (slot) {
            case 10 -> config.set("effects", Math.clamp(config.getInt("effects", 100) + delta, 0, 100));
            case 31 -> config.set("celebrate", !config.getBoolean("celebrate", true));
            case 29 -> config.set("visual", switch (config.getString("visual", "完整")) {
                case "完整" -> "精简";
                case "精简" -> "关闭";
                default -> "完整";
            });
            case 46, 52 -> {
                boolean standard = slot == 46;
                config.set("visual", standard ? "完整" : "精简");
                config.set("celebrate", standard);
            }
            case 49 -> {
                // Reset only visible controls. Preserve historical music and decoration settings.
                config.set("effects", null);
                config.set("visual", null);
                config.set("celebrate", null);
            }
            default -> { return false; }
        }
        return true;
    }

    private void update(Player player, int slot, int delta) {
        UUID id = player.getUniqueId();
        var config = cache.get(id);
        if (config == null || !edit(config, slot, delta)) return;
        try {
            Path temp = Files.createTempFile(directory, id.toString(), ".pending");
            config.save(temp.toFile());
            Files.move(temp, directory.resolve(id + ".yml"), StandardCopyOption.ATOMIC_MOVE,
                    StandardCopyOption.REPLACE_EXISTING);
            cache.put(id, config);
            plugin.refreshMusic(player);
            cue(player);
            open(player);
        } catch (IOException error) {
            plugin.getLogger().log(Level.WARNING, "[草台杯] 偏好写入失败", error);
            cache.remove(id);
            load(player);
            plugin.refreshMusic(player);
            player.closeInventory();
            player.sendMessage(CaotaiCupCore.notice(NamedTextColor.GREEN, "个人设置保存失败"));
        }
    }
}
