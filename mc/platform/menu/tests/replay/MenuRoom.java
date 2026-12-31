package cn.caotaicup.replay;

import cn.caotaicup.menu.CaotaiCupMenu;
import cn.caotaicup.menu.MenuIcon;
import cn.caotaicup.venue.MapVote;
import cn.caotaicup.venue.Skyline;
import java.util.ArrayDeque;
import java.util.ArrayList;
import java.util.HashMap;
import java.util.IdentityHashMap;
import java.util.List;
import java.util.Map;
import java.util.concurrent.ExecutorService;
import java.util.function.Consumer;
import net.kyori.adventure.text.Component;
import net.kyori.adventure.text.serializer.plain.PlainTextComponentSerializer;
import org.bukkit.Bukkit;
import org.bukkit.Material;
import org.bukkit.command.ConsoleCommandSender;
import org.bukkit.entity.Player;
import org.bukkit.event.inventory.ClickType;
import org.bukkit.event.inventory.InventoryClickEvent;
import org.bukkit.inventory.Inventory;
import org.bukkit.inventory.InventoryHolder;
import org.bukkit.inventory.InventoryView;
import org.bukkit.inventory.ItemStack;
import org.bukkit.inventory.PlayerInventory;
import org.bukkit.inventory.meta.ItemMeta;
import org.bukkit.persistence.PersistentDataContainer;
import org.bukkit.plugin.Plugin;
import org.bukkit.scheduler.BukkitScheduler;
import org.mockito.MockedStatic;
import org.mockito.MockedConstruction;

import static org.mockito.Mockito.*;

/** Only the Paper boundary and database scheduling are simulated; plugins own all buttons and actions. */
public final class MenuRoom implements AutoCloseable {
    private final MockedStatic<Bukkit> bukkit = mockStatic(Bukkit.class);
    private final MockedStatic<MenuIcon> icons = mockStatic(MenuIcon.class);
    private final MockedConstruction<ItemStack> stacks;
    private final List<Player> players = new ArrayList<>();
    private final Map<Player, Inventory> top = new IdentityHashMap<>();
    private final Map<ItemStack, String> names = new IdentityHashMap<>();
    private final ArrayDeque<Runnable> ticks = new ArrayDeque<>();
    private final List<Runnable> timers = new ArrayList<>();
    public final ArrayDeque<Runnable> queries = new ArrayDeque<>();
    public final ExecutorService worker = mock(ExecutorService.class);
    public final CaotaiCupMenu route = mock(CaotaiCupMenu.class);
    public final MapVote maps = mock(MapVote.class);

    public MenuRoom() {
        var console = mock(ConsoleCommandSender.class);
        var scheduler = mock(BukkitScheduler.class);
        bukkit.when(Bukkit::getConsoleSender).thenReturn(console);
        bukkit.when(Bukkit::getScheduler).thenReturn(scheduler);
        bukkit.when(Bukkit::getOnlinePlayers).thenAnswer(call -> players);
        doAnswer(call -> { ticks.add(call.getArgument(1)); return null; })
                .when(scheduler).runTask(any(Plugin.class), any(Runnable.class));
        doAnswer(call -> { timers.add(call.getArgument(1)); return null; })
                .when(scheduler).runTaskTimer(any(Plugin.class), any(Runnable.class), anyLong(), anyLong());
        doAnswer(call -> { queries.add(call.getArgument(0)); return null; }).when(worker).execute(any());
        bukkit.when(() -> Bukkit.createInventory(any(InventoryHolder.class), eq(54), any(Component.class)))
                .thenAnswer(call -> inventory(Inventory.class, call.getArgument(0)));
        when(route.connected(any())).thenReturn(true);
        when(route.canTravel(any())).thenReturn(true);
        when(maps.option(anyInt())).thenReturn(new MapVote.Option("甲", "地图", Material.GRASS_BLOCK, Skyline.Style.METRO));
        icons.when(() -> MenuIcon.of(any(), any())).thenAnswer(call -> {
            ItemStack item = mock(ItemStack.class);
            Material material = call.getArgument(0);
            when(item.getType()).thenReturn(material);
            label(item, call.getArgument(1));
            return item;
        });
        stacks = mockConstruction(ItemStack.class, (item, context) -> {
            if (context.arguments().isEmpty() || !(context.arguments().getFirst() instanceof Material material)) return;
            when(item.getType()).thenReturn(material);
            when(item.clone()).thenReturn(item);
            ItemMeta meta = mock(ItemMeta.class);
            var tags = mock(PersistentDataContainer.class);
            when(meta.getPersistentDataContainer()).thenReturn(tags);
            doAnswer(call -> { label(item, call.getArgument(0)); return null; }).when(meta).itemName(any(Component.class));
            doAnswer(call -> {
                Consumer<ItemMeta> edit = call.getArgument(0);
                edit.accept(meta);
                return true;
            }).when(item).editMeta(any());
        });
    }

    private void label(ItemStack item, Component title) {
        names.put(item, PlainTextComponentSerializer.plainText().serialize(title));
    }

    // JavaPlugin instances normally receive their dependencies from a running Paper classloader.
    public static void inject(Object target, Class<?> owner, String name, Object value) throws Exception {
        var field = owner.getDeclaredField(name);
        field.setAccessible(true);
        field.set(target, value);
    }

    public static void inject(Object target, String name, Object value) throws Exception {
        inject(target, target.getClass(), name, value);
    }

    private <T extends Inventory> T inventory(Class<T> type, InventoryHolder holder) {
        var inventory = mock(type);
        Map<Integer, ItemStack> cells = new HashMap<>();
        when(inventory.getHolder()).thenReturn(holder);
        when(inventory.getHolder(false)).thenReturn(holder);
        when(inventory.getSize()).thenReturn(54);
        when(inventory.getItem(anyInt())).thenAnswer(call -> cells.get(call.getArgument(0)));
        doAnswer(call -> cells.put(call.getArgument(0), call.getArgument(1)))
                .when(inventory).setItem(anyInt(), nullable(ItemStack.class));
        doAnswer(call -> cells.remove(call.getArgument(0))).when(inventory).clear(anyInt());
        doAnswer(call -> { cells.clear(); return null; }).when(inventory).clear();
        return inventory;
    }

    public Player player(String name, boolean manager) {
        Player player = mock(Player.class);
        players.add(player);
        var inventory = inventory(PlayerInventory.class, player);
        var view = mock(InventoryView.class);
        when(player.getUniqueId()).thenReturn(java.util.UUID.randomUUID());
        when(player.getName()).thenReturn(name);
        when(player.isOnline()).thenReturn(true);
        when(player.hasPermission("caotaicup.manage.match")).thenReturn(manager);
        when(player.getInventory()).thenReturn(inventory);
        when(player.getOpenInventory()).thenReturn(view);
        when(view.getTopInventory()).thenAnswer(call -> top.getOrDefault(player, inventory));
        when(player.openInventory(any(Inventory.class))).thenAnswer(call -> {
            top.put(player, call.getArgument(0));
            return view;
        });
        doAnswer(call -> top.remove(player)).when(player).closeInventory();
        return player;
    }

    public Inventory current(Player player) { return top.get(player); }
    public String title(Player player, int slot) { return names.get(current(player).getItem(slot)); }
    public Material hand(Player player, int slot) { return player.getInventory().getItem(slot).getType(); }

    public void click(Player player, int slot, Consumer<InventoryClickEvent> handler) {
        var event = mock(InventoryClickEvent.class);
        var view = player.getOpenInventory();
        var item = current(player).getItem(slot);
        assert item != null : "按钮不存在：" + slot;
        when(event.getWhoClicked()).thenReturn(player);
        when(event.getView()).thenReturn(view);
        when(event.getClick()).thenReturn(ClickType.LEFT);
        when(event.isLeftClick()).thenReturn(true);
        when(event.getHotbarButton()).thenReturn(-1);
        when(event.getRawSlot()).thenReturn(slot);
        when(event.getCurrentItem()).thenReturn(item);
        handler.accept(event);
        runTicks();
    }

    public void completeQuery() {
        queries.remove().run();
        runTicks();
    }

    public void refresh() {
        timers.forEach(Runnable::run);
        runTicks();
    }

    private void runTicks() {
        while (!ticks.isEmpty()) ticks.remove().run();
    }

    @Override public void close() {
        stacks.close();
        icons.close();
        bukkit.close();
    }
}
