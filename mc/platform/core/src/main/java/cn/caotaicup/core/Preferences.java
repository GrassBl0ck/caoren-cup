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
    static final int RESET = 40;
    private static final int CLOSE = 49;
    private final CaotaiCupCore plugin;
    private final Path directory;
    private final Map<UUID, YamlConfiguration> cache = new HashMap<>();

    private static final class Page implements InventoryHolder {
        private final Inventory inventory;
        private final boolean confirming;

        Page(boolean confirming) {
            this.confirming = confirming;
            inventory = Bukkit.createInventory(this, 54, Component.text(confirming ? "恢复音效和视觉设置？" : "个人设置"));
        }

        @Override public Inventory getInventory() { return inventory; }

        void button(int slot, Material type, String title, String... hints) {
            ItemStack stack = new ItemStack(type);
            stack.editMeta(meta -> {
                meta.itemName(Component.text(title, NamedTextColor.WHITE));
                if (hints.length > 0) meta.lore(java.util.Arrays.stream(hints)
                        .map(line -> Component.text(line, NamedTextColor.GRAY)
                                .decoration(net.kyori.adventure.text.format.TextDecoration.ITALIC, false))
                        .toList());
            });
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

    private java.util.function.Function<Player, String> voiceStatus;
    private java.util.function.Consumer<Player> toys;

    void voiceCheck(java.util.function.Function<Player, String> status) { voiceStatus = status; }

    void lobbyToys(java.util.function.Consumer<Player> open) { toys = open; }

    int style(Player player, Effect effect) {
        var config = cache.get(player.getUniqueId());
        if (config == null) return effect.initial;
        int value = config.getInt(effect.key(), effect.initial);
        return value >= 0 && value <= 2 ? value : effect.initial;
    }

    void importStyles(Player player, java.util.Set<Effect> selected) {
        var config = cache.get(player.getUniqueId());
        if (config == null) return;
        boolean changed = false;
        for (Effect effect : selected) {
            if (!config.contains(effect.key())) {
                config.set(effect.key(), 2);
                changed = true;
            }
        }
        if (changed) save(player, config);
    }

    boolean cycle(Player player, Effect effect) {
        var config = cache.get(player.getUniqueId());
        if (config == null) {
            CaotaiCupCore.commonReply(player, "无法保存装扮，请稍后再试");
            return false;
        }
        config.set(effect.key(), (style(player, effect) + 1) % 3);
        if (!save(player, config)) return false;
        cue(player);
        return true;
    }

    void open(Player player) {
        var config = cache.get(player.getUniqueId());
        if (config == null) {
            player.sendMessage(ChatIcon.CUP.line(NamedTextColor.GREEN, "个人设置无法读取"));
            return;
        }
        plugin.effects().endPreview(player);
        var page = new Page(false);
        int effects = Math.clamp(config.getInt("effects", 100), 0, 100);
        page.button(10, Material.NOTE_BLOCK, "音效：" + effects + "%", "左键调低，右键调高");
        if (voiceStatus != null) {
            page.button(12, Material.JUKEBOX, "语音：" + voiceStatus.apply(player) + "（点击检测）");
        }
        page.button(14, Material.AMETHYST_SHARD, "特效与装扮");
        if (toys != null) page.button(16, Material.FIREWORK_STAR, "大厅玩具");
        int level = visuals(player);
        String[] labels = {"关闭", "精简", "完整"};
        page.button(29, Material.SPYGLASS, "视觉效果：" + labels[level],
                "点击切换到" + labels[(level + 2) % labels.length]);
        page.button(31, Material.FIREWORK_ROCKET, "胜利庆祝：" + toggle(config, "celebrate"));
        page.button(46, Material.SUNFLOWER, "标准视觉", "显示完整特效，开启胜利庆祝");
        page.button(52, Material.FEATHER, "精简视觉", "精简特效，关闭胜利庆祝");
        if (effects != 100 || level != 2 || !celebrate(player)) {
            page.button(RESET, Material.MILK_BUCKET, "恢复音效和视觉设置", "保留你选的装扮");
        }
        page.button(CLOSE, Material.ARROW, "关闭设置");
        player.openInventory(page.inventory);
    }

    @EventHandler public void drag(InventoryDragEvent event) {
        if (event.getView().getTopInventory().getHolder() instanceof Page) event.setCancelled(true);
    }

    @EventHandler public void click(InventoryClickEvent event) {
        if (!(event.getView().getTopInventory().getHolder() instanceof Page page)) return;
        event.setCancelled(true);
        if (!(event.getWhoClicked() instanceof Player player)) return;
        if (event.getClick() != org.bukkit.event.inventory.ClickType.LEFT
                && event.getClick() != org.bukkit.event.inventory.ClickType.RIGHT) return;
        int slot = event.getRawSlot();
        if (slot < 0 || slot >= page.inventory.getSize() || page.inventory.getItem(slot) == null) return;
        int delta = event.isRightClick() ? 10 : -10;
        Bukkit.getScheduler().runTask(plugin, () -> {
            if (!player.isOnline() || player.getOpenInventory().getTopInventory() != page.inventory) return;
            if (page.confirming) {
                if (slot == 21) update(player, RESET, 0);
                else open(player);
            } else if (slot == RESET) {
                var confirm = new Page(true);
                confirm.button(21, Material.LIME_DYE, "确认恢复", "音效调到 100%，显示完整特效", "开启胜利庆祝，保留装扮");
                confirm.button(23, Material.ARROW, "取消");
                player.openInventory(confirm.inventory);
            } else if (slot == CLOSE) {
                player.closeInventory();
            } else if (slot == 14) {
                plugin.effects().open(player, this::open, null);
            } else if (slot == 16 && toys != null) {
                toys.accept(player);
            } else if (slot == 12 && voiceStatus != null) {
                player.sendMessage(ChatIcon.CUP.line(NamedTextColor.GREEN,
                        "语音：" + voiceStatus.apply(player) + "。按 V → 设置 → 麦克风测试。"));
                open(player);
            } else update(player, slot, delta);
        });
    }

    static boolean edit(YamlConfiguration config, int slot, int delta) {
        switch (slot) {
            case 10 -> {
                int current = Math.clamp(config.getInt("effects", 100), 0, 100);
                config.set("effects", Math.clamp(current + delta, 0, 100));
            }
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
            case RESET -> {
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
        var config = cache.get(player.getUniqueId());
        if (config == null || !edit(config, slot, delta)) return;
        if (!save(player, config)) return;
        plugin.refreshMusic(player);
        cue(player);
        open(player);
    }

    private boolean save(Player player, YamlConfiguration config) {
        UUID id = player.getUniqueId();
        Path temp = null;
        try {
            temp = Files.createTempFile(directory, id.toString(), ".pending");
            config.save(temp.toFile());
            Files.move(temp, directory.resolve(id + ".yml"), StandardCopyOption.ATOMIC_MOVE,
                    StandardCopyOption.REPLACE_EXISTING);
            return true;
        } catch (IOException error) {
            if (temp != null) {
                try {
                    Files.deleteIfExists(temp);
                } catch (IOException cleanup) {
                    error.addSuppressed(cleanup);
                }
            }
            plugin.getLogger().log(Level.WARNING, "[草台杯] 偏好写入失败", error);
            cache.remove(id);
            load(player);
            plugin.refreshMusic(player);
            player.closeInventory();
            player.sendMessage(ChatIcon.CUP.line(NamedTextColor.GREEN, "个人设置保存失败"));
            return false;
        }
    }
}
