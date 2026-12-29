package cn.caotaicup.core;

import java.nio.file.Files;
import java.nio.file.Path;
import java.util.HashMap;
import java.util.Map;
import java.util.Properties;
import java.util.UUID;
import java.util.logging.Level;
import net.kyori.adventure.text.Component;
import net.kyori.adventure.text.format.NamedTextColor;
import org.bukkit.Bukkit;
import org.bukkit.Difficulty;
import org.bukkit.GameRules;
import org.bukkit.SoundCategory;
import org.bukkit.World;
import org.bukkit.command.CommandSender;
import org.bukkit.entity.Player;
import org.bukkit.event.EventHandler;
import org.bukkit.event.EventPriority;
import org.bukkit.event.Listener;
import org.bukkit.event.player.PlayerJoinEvent;
import org.bukkit.event.player.PlayerQuitEvent;
import org.bukkit.inventory.InventoryHolder;
import org.bukkit.permissions.PermissionAttachment;
import org.bukkit.plugin.java.JavaPlugin;

public final class CaotaiCupCore extends JavaPlugin implements Listener {
    public static Component notice(NamedTextColor channel, String text) {
        return Component.text("[草台杯] ", channel).append(Component.text(text, NamedTextColor.WHITE));
    }

    /** Shared operations (ready, voting, etc.) keep the cup even on a game backend. */
    public static void commonReply(CommandSender recipient, String text) {
        recipient.sendMessage(recipient instanceof Player
                ? ChatIcon.CUP.line(NamedTextColor.GREEN, text) : notice(NamedTextColor.GREEN, text));
    }

    public static void commonAnnouncement(Iterable<? extends Player> recipients, String text) {
        Component message = ChatIcon.CUP.line(NamedTextColor.RED, text);
        for (Player recipient : recipients) recipient.sendMessage(message);
    }

    public enum MusicScene { SILENT, LOBBY, WAITING, START, DECISIVE, END }

    public enum Role {
        PLAYER, MANAGER, SUPER;

        public boolean mayRemove(Role target) {
            return this == SUPER || this == MANAGER && target == PLAYER;
        }
    }

    private final Map<UUID, Role> roles = new HashMap<>();
    private final Map<UUID, PermissionAttachment> permissions = new HashMap<>();
    private Preferences preferences;
    private GameEffects gameEffects;
    private final Map<UUID, MusicPlayback> music = new HashMap<>();
    private Map<MusicScene, MusicPack.Clip> clips = Map.of();
    private static final String CHAT = "caotaicup:chat";
    private final ChatRouter chat = new ChatRouter(this::sendGlobal,
            CaotaiCupCore::commonReply);

    public static void configureMinigame(World world) {
        world.setDifficulty(Difficulty.NORMAL);
        world.setGameRule(GameRules.SPAWN_MOBS, false);
        world.setGameRule(GameRules.SPAWN_PATROLS, false);
        world.setGameRule(GameRules.SPAWN_PHANTOMS, false);
        world.setGameRule(GameRules.SPAWN_WANDERING_TRADERS, false);
        world.setGameRule(GameRules.SPAWN_WARDENS, false);
        world.setGameRule(GameRules.SPAWNER_BLOCKS_WORK, false);
        world.setGameRule(GameRules.RAIDS, false);
        world.setGameRule(GameRules.MOB_GRIEFING, false);
        world.setGameRule(GameRules.SHOW_ADVANCEMENT_MESSAGES, false);
        world.setGameRule(GameRules.SHOW_DEATH_MESSAGES, false);
        world.setGameRule(GameRules.ADVANCE_WEATHER, false);
        world.setGameRule(GameRules.ADVANCE_TIME, false);
        world.setTime(6000);
        world.setStorm(false);
        world.setThundering(false);
    }

    @Override public void onEnable() {
        try {
            Path shared = Path.of(System.getProperty("caotaicup.control", getDataFolder().getPath()));
            if (!Bukkit.getOnlineMode()) verifyProxy(shared);
            Path file = shared.resolve("roles.properties");
            if (Files.exists(file)) {
                Properties config = new Properties();
                try (var stream = Files.newBufferedReader(file)) {
                    config.load(stream);
                }
                for (String id : config.stringPropertyNames()) {
                    roles.put(UUID.fromString(id), Role.valueOf(config.getProperty(id).strip()));
                }
            }
            preferences = new Preferences(this, Files.createDirectories(shared.resolve("preferences")));
            gameEffects = new GameEffects(this, preferences);
            clips = MusicPack.forCurrentRelease(shared.resolve("caotaicup.zip"), getLogger());
            Bukkit.getMessenger().registerOutgoingPluginChannel(this, CHAT);
            Bukkit.getPluginManager().registerEvents(this, this);
            Bukkit.getPluginManager().registerEvents(preferences, this);
            Bukkit.getOnlinePlayers().forEach(this::assign);
        } catch (Exception error) {
            getLogger().log(Level.SEVERE, "[草台杯] 公共角色或偏好目录无效", error);
            Bukkit.shutdown();
            Bukkit.getPluginManager().disablePlugin(this);
        }
    }

    private static void verifyProxy(Path control) throws Exception {
        var paper = new org.bukkit.configuration.file.YamlConfiguration();
        paper.load(Path.of("config/paper-global.yml").toFile());
        String expected = Files.readString(control.resolveSibling("proxy").resolve("forwarding.secret")).strip();
        if (!"127.0.0.1".equals(Bukkit.getIp()) || expected.isBlank()
                || !paper.getBoolean("proxies.velocity.enabled")
                || !paper.getBoolean("proxies.velocity.online-mode")
                || !expected.equals(paper.getString("proxies.velocity.secret"))) {
            throw new IllegalStateException("正版身份转发配置不匹配");
        }
    }

    public void teamChat(java.util.function.BiPredicate<Player, String> handler) {
        chat.bind(handler);
    }

    /** Main thread. Publish again after a team change even if the channel stays selected. */
    public void setTeamChatIntent(UUID id, boolean team) {
        chat.publish(id, team);
    }

    public void resetTeamChatIntents() {
        chat.reset();
    }

    @EventHandler(priority = EventPriority.HIGHEST, ignoreCancelled = true)
    public void chat(io.papermc.paper.event.player.AsyncChatEvent event) {
        // The third-party collection owns local team and spectator routing.
        if ("partyhub".equals(System.getProperty("caotaicup.mode"))) return;
        Player sender = event.getPlayer();
        var intent = chat.capture(sender.getUniqueId());
        event.setCancelled(true);
        String input = net.kyori.adventure.text.serializer.plain.PlainTextComponentSerializer.plainText()
                .serialize(event.message()).strip();
        if (input.isBlank()) return;
        Bukkit.getScheduler().runTask(this, () -> chat.deliver(sender, intent, input));
    }

    /** Main-thread entry for a mode which already checked the sender's current chat phase. */
    public void sendGlobal(Player sender, String text) {
        if (sender.getListeningPluginChannels().contains(CHAT)) {
            sender.sendPluginMessage(this, CHAT, text.getBytes(java.nio.charset.StandardCharsets.UTF_8));
        } else if (Bukkit.getOnlineMode()) {
            Bukkit.broadcast(notice(NamedTextColor.RED, sender.getName() + " » " + text));
        } else {
            commonReply(sender, "全局聊天尚未连接，请重试");
        }
    }

    public Role role(Player player) {
        return roles.getOrDefault(player.getUniqueId(), Role.PLAYER);
    }

    public void settings(Player player) {
        preferences.open(player);
    }

    public GameEffects effects() { return gameEffects; }

    public void lobbyToys(java.util.function.Consumer<Player> open) {
        preferences.lobbyToys(open);
    }

    /** A backend may offer its own voice check without affecting settings in any other game. */
    public void voiceCheck(java.util.function.Function<Player, String> status) {
        preferences.voiceCheck(status);
    }

    public boolean ownsSettings(InventoryHolder holder) {
        return Preferences.owns(holder) || EffectMenu.owns(holder);
    }

    /** Called on the server thread by the backend that currently owns this player. */
    public void music(Player player, MusicScene scene) {
        UUID id = player.getUniqueId();
        if (scene == MusicScene.SILENT) {
            MusicPlayback current = music.remove(id);
            if (current != null) current.stop();
            return;
        }
        if (clips.isEmpty() || !isEnabled() || !player.isOnline()) return;
        MusicPlayback current = music.computeIfAbsent(id, ignored -> playback(player));
        current.enter(scene, clips.get(scene), preferences.musicVolume(id, scene));
    }

    private MusicPlayback playback(Player player) {
        return new MusicPlayback(new MusicPlayback.Output() {
            @Override public void play(String key, float volume) {
                player.playSound(player, key, SoundCategory.MUSIC, volume, 1f);
            }

            @Override public void stop(String key) {
                player.stopSound(key, SoundCategory.MUSIC);
            }

            @Override public Runnable later(long ticks, Runnable action) {
                return Bukkit.getScheduler().runTaskLater(CaotaiCupCore.this, action, ticks)::cancel;
            }
        });
    }

    void refreshMusic(Player player) {
        UUID id = player.getUniqueId();
        MusicPlayback current = music.get(id);
        if (current != null) current.volume(preferences.musicVolume(id, current.scene()));
    }

    @Override public void onDisable() {
        chat.close();
        if (gameEffects != null) gameEffects.close();
        music.values().forEach(MusicPlayback::stop);
        music.clear();
    }

    public int visuals(Player player) { return preferences.visuals(player); }
    public boolean celebrations(Player player) { return preferences.celebrate(player); }
    public float volume(Player player) { return preferences.volume(player); }

    public void cue(Player player) {
        preferences.cue(player);
    }

    private void assign(Player player) {
        UUID id = player.getUniqueId();
        chat.join(player);
        if (permissions.containsKey(id)) return;
        Role role = role(player);
        PermissionAttachment attachment = player.addAttachment(this);
        permissions.put(id, attachment);
        attachment.setPermission("caotaicup.manage.match", role != Role.PLAYER);
        attachment.setPermission("caotaicup.manage.move", role != Role.PLAYER);
        attachment.setPermission("caotaicup.manage.kick", role != Role.PLAYER);
        attachment.setPermission("caotaicup.super", role == Role.SUPER);
        preferences.load(player);
        // The previous backend may have lost its connection before sending its stop packet.
        for (var clip : clips.values()) player.stopSound(clip.key(), SoundCategory.MUSIC);
    }

    @EventHandler(priority = EventPriority.LOWEST) public void join(PlayerJoinEvent event) {
        // A backend transfer is not a new login. Let each game announce its own state changes.
        if (System.getProperty("caotaicup.instance") != null) event.joinMessage(null);
        assign(event.getPlayer());
    }

    @EventHandler public void quit(PlayerQuitEvent event) {
        if (System.getProperty("caotaicup.instance") != null) event.quitMessage(null);
        gameEffects.clear(event.getPlayer());
        chat.quit(event.getPlayer());
        music(event.getPlayer(), MusicScene.SILENT);
        UUID id = event.getPlayer().getUniqueId();
        PermissionAttachment attachment = permissions.remove(id);
        if (attachment != null) attachment.remove();
        preferences.forget(id);
    }
}
