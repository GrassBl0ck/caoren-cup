package cn.caotaicup.bedwars;

import io.papermc.paper.scoreboard.numbers.NumberFormat;
import java.util.EnumMap;
import java.util.HashMap;
import java.util.HashSet;
import java.util.List;
import java.util.Map;
import java.util.Set;
import java.util.UUID;
import net.kyori.adventure.bossbar.BossBar;
import net.kyori.adventure.text.Component;
import net.kyori.adventure.text.format.NamedTextColor;
import org.bukkit.Bukkit;
import org.bukkit.Material;
import org.bukkit.entity.Player;
import org.bukkit.inventory.EquipmentSlot;
import org.bukkit.inventory.ItemStack;
import org.bukkit.potion.PotionEffectType;
import org.bukkit.scoreboard.Criteria;
import org.bukkit.scoreboard.DisplaySlot;
import org.bukkit.scoreboard.Objective;
import org.bukkit.scoreboard.Scoreboard;
import org.bukkit.scoreboard.Team;

/** One viewer-specific board. The client still sees real hands on an invisible player. */
final class TeamVisibility {
    private static final List<EquipmentSlot> ARMOR = List.of(EquipmentSlot.HEAD, EquipmentSlot.CHEST,
            EquipmentSlot.LEGS, EquipmentSlot.FEET);
    private static final List<String> EVENTS = List.of("全场毁床", "虚空侵蚀", "对局结束");
    private static final class Display {
        final Scoreboard previous;
        final int previousOrder;
        final Scoreboard board = Bukkit.getScoreboardManager().getNewScoreboard();
        final Map<String, Team> teams = new HashMap<>();
        final Objective sidebar;
        final Objective health;
        final BossBar alert = BossBar.bossBar(Component.empty(), 1, BossBar.Color.RED, BossBar.Overlay.PROGRESS);
        boolean visible;

        Display(Player viewer, ArenaMap map) {
            previous = viewer.getScoreboard();
            previousOrder = viewer.getPlayerListOrder();
            for (var base : map.bases()) {
                Team team = board.registerNewTeam("bw" + teams.size());
                team.setAllowFriendlyFire(false);
                team.setCanSeeFriendlyInvisibles(true);
                team.color(color(base.team()));
                teams.put(base.team(), team);
            }
            sidebar = board.registerNewObjective("bw", Criteria.DUMMY,
                    Component.text("经典起床战争", NamedTextColor.GOLD));
            sidebar.setDisplaySlot(DisplaySlot.SIDEBAR);
            sidebar.numberFormat(NumberFormat.blank());
            health = board.registerNewObjective("health", Criteria.DUMMY, Component.text("♥", NamedTextColor.RED));
            health.setDisplaySlot(DisplaySlot.BELOW_NAME);
            viewer.setScoreboard(board);
        }

        void line(int index, String message, NamedTextColor color) {
            line(index, Component.text(message, color));
        }

        void line(int index, Component label) {
            var score = sidebar.getScore("bw-line-" + index);
            if (!score.isScoreSet()) score.setScore(15 - index);
            if (!label.equals(score.customName())) score.customName(label);
        }
    }

    private final Map<UUID, Display> displays = new HashMap<>();
    private final Set<UUID> hidden = new HashSet<>();
    private final BedWarsPlugin plugin;
    private boolean running;
    private int ticks;

    TeamVisibility(BedWarsPlugin plugin) { this.plugin = plugin; }

    static NamedTextColor color(String name) {
        if (name == null) return NamedTextColor.GRAY;
        return switch (name.toLowerCase(java.util.Locale.ROOT)) {
            case "red" -> NamedTextColor.RED;
            case "blue" -> NamedTextColor.BLUE;
            case "green", "lime" -> NamedTextColor.GREEN;
            case "aqua", "cyan" -> NamedTextColor.AQUA;
            case "yellow" -> NamedTextColor.YELLOW;
            case "pink" -> NamedTextColor.LIGHT_PURPLE;
            case "white" -> NamedTextColor.WHITE;
            default -> NamedTextColor.GRAY;
        };
    }

    void start() { running = true; }

    void attach(Player player) {
        if (!running) return;
        displays.computeIfAbsent(player.getUniqueId(), id -> new Display(player, plugin.map()));
        syncPlayers();
        render(player);
    }

    void detach(Player player) {
        Display display = displays.remove(player.getUniqueId());
        if (display != null) {
            if (player.getScoreboard() == display.board) player.setScoreboard(display.previous);
            player.setPlayerListOrder(display.previousOrder);
            player.hideBossBar(display.alert);
        }
        for (var other : displays.values()) {
            Team team = other.board.getEntryTeam(player.getName());
            if (team != null) team.removeEntry(player.getName());
            other.board.resetScores(player.getName());
        }
        hidden.remove(player.getUniqueId());
    }

    void clear() {
        for (var id : List.copyOf(displays.keySet())) {
            Player player = Bukkit.getPlayer(id);
            if (player != null) detach(player);
        }
        displays.clear();
        hidden.clear();
        running = false;
    }

    private String side(Player player) {
        return plugin.match().participant(player.getUniqueId()).team();
    }

    private void syncPlayers() {
        List<ArenaMap.Base> bases = plugin.map().bases();
        for (var id : displays.keySet()) {
            Player player = Bukkit.getPlayer(id);
            if (player == null) continue;
            String name = side(player);
            int index = name == null ? bases.size() : bases.indexOf(plugin.map().base(name));
            player.setPlayerListOrder(100 - index);
            for (Display display : displays.values()) {
                Team team = display.teams.get(name);
                if (team != null && !team.hasEntry(player.getName())) team.addEntry(player.getName());
            }
        }
    }

    private void render(Player viewer) {
        UUID id = viewer.getUniqueId();
        Display display = displays.get(id);
        if (display == null) return;
        var match = plugin.match();
        int seconds = match.timeline().seconds();
        int stage = match.timeline().stage();
        int remaining = match.timeline().remaining();
        var member = match.participant(id);
        int line = 0;
        display.line(line++, plugin.map().id() + " · " + format(seconds), NamedTextColor.WHITE);
        if (match.phase() == BedWarsMatch.Phase.PLAYING && stage < Timeline.ENDS.size()) {
            Component next = stage < 4
                    ? Messages.resource(stage % 2 == 0 ? Material.DIAMOND : Material.EMERALD)
                            .appendSpace().append(Messages.level(stage < 2 ? 2 : 3))
                    : Component.text(EVENTS.get(stage - 4), NamedTextColor.GOLD);
            display.line(line++, next.append(Component.text("  " + format(remaining),
                    remaining <= 10 ? NamedTextColor.RED : NamedTextColor.WHITE)));
        } else display.line(line++, "本局结束", NamedTextColor.GOLD);
        var beds = match.beds();
        for (var base : plugin.map().bases()) {
            String team = base.team();
            int count = match.remaining(team);
            String state = count == 0 ? "淘汰" : (beds.contains(team) ? "有床 " : "无床 ") + count;
            String marker = team.equals(member.team()) ? " ◀" : "";
            display.line(line++, plugin.menu().label(team) + "  " + state + marker, color(team));
        }
        String life = switch (member.state()) {
            case ALIVE -> "生存";
            case RESPAWNING -> "复活中";
            case ELIMINATED -> "已淘汰";
            default -> "旁观";
        };
        var stats = match.combatStats(id);
        display.line(line++, life + " · 拆床 " + match.brokenBeds(id), NamedTextColor.AQUA);
        display.line(line, "击杀 " + stats.kills() + " · 最终击杀 " + stats.finalKills(), NamedTextColor.WHITE);
        boolean eroding = stage == 6 && seconds < 1770;
        boolean show = match.phase() == BedWarsMatch.Phase.PLAYING && stage >= 4 && stage < Timeline.ENDS.size()
                && (eroding || remaining <= 60);
        if (show) {
            int left = eroding ? 1770 - seconds : remaining;
            String label = eroding ? "虚空侵蚀 · 向中岛撤离" : EVENTS.get(stage - 4);
            display.alert.name(Component.text(label, NamedTextColor.GOLD)
                    .append(Component.text(" · " + format(left), left <= 10 ? NamedTextColor.RED : NamedTextColor.WHITE)));
            display.alert.progress(Math.clamp(left / (eroding ? 270f : 60f), 0f, 1f));
        }
        if (show != display.visible) {
            if (show) viewer.showBossBar(display.alert);
            else viewer.hideBossBar(display.alert);
            display.visible = show;
        }
    }

    private static String format(int seconds) {
        return "%02d:%02d".formatted(seconds / 60, seconds % 60);
    }

    void update() {
        boolean refresh = ticks++ % 10 == 0;
        var players = plugin.world().getPlayers();
        for (Player target : players) {
            UUID id = target.getUniqueId();
            if (refresh) render(target);
            boolean invisible = target.hasPotionEffect(PotionEffectType.INVISIBILITY);
            boolean change = invisible ? hidden.add(id) : hidden.remove(id);
            if (!refresh && !change) continue;
            var changes = new EnumMap<EquipmentSlot, ItemStack>(EquipmentSlot.class);
            if (invisible || change) {
                for (var slot : ARMOR) changes.put(slot, invisible ? new ItemStack(Material.AIR) : target.getInventory().getItem(slot));
            }
            for (Player viewer : players) {
                Display display = displays.get(viewer.getUniqueId());
                if (display == null || viewer == target) continue;
                boolean ally = java.util.Objects.equals(side(target), side(viewer));
                if (!ally && !changes.isEmpty()) viewer.sendEquipmentChange(target, changes);
                var health = display.health.getScore(target.getName());
                if (target.isSneaking() || target.getGameMode() == org.bukkit.GameMode.SPECTATOR
                        || !ally && (invisible || plugin.compass().restricted(viewer))) {
                    if (health.isScoreSet()) health.resetScore();
                } else {
                    int hp = (int) Math.ceil(target.getHealth() + target.getAbsorptionAmount());
                    if (!health.isScoreSet() || health.getScore() != hp) {
                        health.setScore(hp);
                        health.numberFormat(NumberFormat.styled(hp > 20 ? NamedTextColor.GOLD : hp > 10
                                ? NamedTextColor.GREEN : hp > 5 ? NamedTextColor.YELLOW : NamedTextColor.RED));
                    }
                }
            }
        }
    }
}
