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
    private final CaotaiCupCore plugin;
    private final Path directory;
    private final Map<UUID, YamlConfiguration> cache = new HashMap<>();

    private static final class Page implements InventoryHolder {
        private final Inventory inventory = Bukkit.createInventory(this, 54, Component.text("个人设置"));
        @Override public Inventory getInventory() { return inventory; }

        void button(int slot, Material type, String title) {
            ItemStack stack = new ItemStack(type);
            stack.editMeta(meta -> meta.displayName(Component.text(title, NamedTextColor.WHITE)));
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
        var config = cache.get(player.getUniqueId());
        return config == null ? 1.0f : Math.clamp(config.getInt("effects", 100), 0, 100) / 100.0f;
    }

    void cue(Player player) {
        if (volume(player) > 0) player.playSound(player, "caotaicup:confirm", SoundCategory.PLAYERS, volume(player), 1);
    }

    private static String toggle(YamlConfiguration config, String key) {
        return config.getBoolean(key, true) ? "开" : "关";
    }

    void open(Player player) {
        var config = cache.get(player.getUniqueId());
        if (config == null) {
            player.sendMessage(Component.text("[草台杯] 个人设置无法读取", NamedTextColor.GREEN));
            return;
        }
        var page = new Page();
        page.button(10, Material.NOTE_BLOCK, "音效：" + config.getInt("effects", 100) + "% · 左减右加");
        page.button(12, Material.JUKEBOX, "音乐：" + config.getInt("music", 100) + "% · 左减右加");
        page.button(14, Material.MUSIC_DISC_CAT, "大厅音乐：" + toggle(config, "lobbyMusic"));
        page.button(16, Material.MUSIC_DISC_BLOCKS, "游戏音乐：" + toggle(config, "gameMusic"));
        page.button(29, Material.SPYGLASS, "视觉效果：" + config.getString("visual", "完整"));
        page.button(31, Material.FIREWORK_ROCKET, "庆祝：" + toggle(config, "celebrate"));
        page.button(33, Material.FLOWER_POT, "大厅装饰：" + toggle(config, "decorations"));
        page.button(46, Material.SUNFLOWER, "标准 · 完整视觉");
        page.button(52, Material.FEATHER, "精简 · 减少视觉，保留音量和音乐设置");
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

    private void update(Player player, int slot, int delta) {
        UUID id = player.getUniqueId();
        var config = cache.get(id);
        if (config == null) return;
        switch (slot) {
            case 10, 12 -> {
                String key = slot == 10 ? "effects" : "music";
                config.set(key, Math.clamp(config.getInt(key, 100) + delta, 0, 100));
            }
            case 14, 16, 31, 33 -> {
                String key = switch (slot) {
                    case 14 -> "lobbyMusic";
                    case 16 -> "gameMusic";
                    case 31 -> "celebrate";
                    default -> "decorations";
                };
                config.set(key, !config.getBoolean(key, true));
            }
            case 29 -> config.set("visual", switch (config.getString("visual", "完整")) {
                case "完整" -> "精简";
                case "精简" -> "关闭";
                default -> "完整";
            });
            case 46, 52 -> {
                boolean standard = slot == 46;
                config.set("visual", standard ? "完整" : "精简");
                config.set("celebrate", standard);
                config.set("decorations", standard);
            }
            case 49 -> config = new YamlConfiguration();
            default -> { return; }
        }
        try {
            Path temp = Files.createTempFile(directory, id.toString(), ".pending");
            config.save(temp.toFile());
            Files.move(temp, directory.resolve(id + ".yml"), StandardCopyOption.ATOMIC_MOVE,
                    StandardCopyOption.REPLACE_EXISTING);
            cache.put(id, config);
            cue(player);
            open(player);
        } catch (IOException error) {
            plugin.getLogger().log(Level.WARNING, "[草台杯] 偏好写入失败", error);
            cache.remove(id);
            load(player);
            player.closeInventory();
            player.sendMessage(Component.text("[草台杯] 个人设置保存失败", NamedTextColor.GREEN));
        }
    }
}
