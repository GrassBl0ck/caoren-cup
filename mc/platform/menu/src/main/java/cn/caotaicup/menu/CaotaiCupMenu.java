package cn.caotaicup.menu;

import io.papermc.paper.connection.PlayerGameConnection;
import io.papermc.paper.event.player.PlayerCustomClickEvent;
import java.util.function.Consumer;
import net.kyori.adventure.key.Key;
import net.kyori.adventure.text.Component;
import net.kyori.adventure.text.format.NamedTextColor;
import org.bukkit.Bukkit;
import org.bukkit.entity.Player;
import org.bukkit.event.EventHandler;
import org.bukkit.event.Listener;
import org.bukkit.event.server.PluginDisableEvent;
import org.bukkit.plugin.Plugin;
import org.bukkit.plugin.java.JavaPlugin;

/** One active menu owner per backend. The dialog carries no permissions or player IDs. */
public final class CaotaiCupMenu extends JavaPlugin implements Listener {
    static Component notice(NamedTextColor channel, String text) {
        return Component.text("[草台杯] ", channel).append(Component.text(text, NamedTextColor.WHITE));
    }

    static final String CHANNEL = "caotaicup:route";
    private static final Key OPEN = Key.key("caotaicup:open");
    private static final Key LOBBY = Key.key("caotaicup:lobby");
    private GameSwitch switches;
    private Plugin owner;
    private Consumer<Player> menu;
    private Consumer<Player> back;

    @Override public void onEnable() {
        Bukkit.getPluginManager().registerEvents(this, this);
        Bukkit.getMessenger().registerOutgoingPluginChannel(this, CHANNEL);
        switches = new GameSwitch(this);
    }

    public void bind(Plugin plugin, Consumer<Player> menu, Consumer<Player> back) {
        if (owner != null) throw new IllegalStateException("已有菜单入口：" + owner.getName());
        this.owner = plugin;
        this.menu = menu;
        this.back = back;
    }

    public boolean supports(String id) { return switches.supports(id); }

    public boolean switchPage(org.bukkit.inventory.InventoryHolder holder) { return GameSwitch.owns(holder); }

    public boolean hasAlternatives() { return switches.enabled(); }

    public java.util.Map<String, String> games() { return switches.games(); }

    public void confirmSwitch(Player player, String target) { switches.confirm(player, target); }

    public String currentGame() { return switches.label(); }

    public void switchMenu(Player player) { switches.open(player); }

    public void switchHandler(java.util.function.Supplier<String> state, java.util.function.BooleanSupplier prepare) {
        switches.bind(state, prepare);
    }

    public boolean switching() { return switches.holding(); }

    @EventHandler public void disabled(PluginDisableEvent event) {
        if (event.getPlugin() == owner) {
            owner = null;
            menu = null;
            back = null;
        }
    }

    @EventHandler public void click(PlayerCustomClickEvent event) {
        if (!(event.getCommonConnection() instanceof PlayerGameConnection connection)) return;
        Key key = event.getIdentifier();
        if (!OPEN.equals(key) && !LOBBY.equals(key)) return;
        Bukkit.getScheduler().runTask(this, () -> {
            Player player = connection.getPlayer();
            if (!player.isOnline() || owner == null || !owner.isEnabled()) return;
            if (OPEN.equals(key)) menu.accept(player);
            else back.accept(player);
        });
    }

    public void available(boolean available) throws java.io.IOException {
        String path = System.getProperty("caotaicup.ready");
        if (path == null) return;
        var marker = java.nio.file.Path.of(path);
        String pid = Long.toString(ProcessHandle.current().pid());
        if (available) {
            java.nio.file.Files.writeString(marker, pid);
        } else if (java.nio.file.Files.isRegularFile(marker) && java.nio.file.Files.readString(marker).equals(pid)) {
            java.nio.file.Files.deleteIfExists(marker);
        }
    }

    @Override public void onDisable() {
        try {
            available(false);
        } catch (java.io.IOException error) {
            getLogger().warning("[草台杯] 关闭时未能撤销服务就绪标记：" + error.getMessage());
        }
    }

    public boolean connected(Player player) {
        return player.isOnline() && player.getListeningPluginChannels().contains(CHANNEL);
    }

    public boolean canTravel(Player player) {
        if (connected(player)) return true;
        player.sendMessage(notice(NamedTextColor.GREEN, "跨服入口尚未就绪，请稍后重试"));
        return false;
    }

    public void eject(Player player) {
        if (canTravel(player)) player.sendPluginMessage(this, CHANNEL, new byte[]{1, 2});
    }

    public void travel(Player player, boolean toLobby) {
        if (!canTravel(player)) return;
        player.sendPluginMessage(this, CHANNEL, new byte[]{1, (byte) (toLobby ? 0 : 1)});
        player.sendMessage(notice(NamedTextColor.GREEN, toLobby ? "正在返回大厅" : "正在准备" + currentGame()));
    }
}
