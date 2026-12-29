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
import net.kyori.adventure.key.Key;
import net.kyori.adventure.text.Component;
import net.kyori.adventure.text.format.TextDecoration;
import net.kyori.adventure.text.object.ObjectContents;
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
    private static final Component FOOTER = Component.text("草台杯", NamedTextColor.YELLOW);
    private static final Component KILLS = statIcon("iron_sword", "击杀");
    private static final Component FINALS = statIcon("diamond_sword", "最终击杀");
    private static final Component BEDS = statIcon("iron_pickaxe", "拆床");

    private static Component statIcon(String item, String label) {
        var sprite = ObjectContents.sprite(Key.key("minecraft:items"), Key.key("minecraft:item/" + item));
        return Component.object(sprite).append(Component.text(" " + label + "  ", NamedTextColor.WHITE));
    }

    private static final class Display {
        final Scoreboard previous;
        final int previousOrder;
        final Scoreboard board = Bukkit.getScoreboardManager().getNewScoreboard();
        final Map<String, Team> teams = new HashMap<>();
        final Set<UUID> concealed = new HashSet<>();
        final Objective sidebar;
        final Objective health;
        final BossBar alert = BossBar.bossBar(Component.empty(), 1, BossBar.Color.RED, BossBar.Overlay.PROGRESS);
        boolean visible;

        Display(Player viewer, ArenaMap map, boolean playing) {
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
                    Component.text(map.retro() ? "复古起床" : "起床战争", NamedTextColor.YELLOW, TextDecoration.BOLD));
            sidebar.setDisplaySlot(DisplaySlot.SIDEBAR);
            sidebar.numberFormat(NumberFormat.blank());
            health = board.registerNewObjective("health", Criteria.DUMMY, Component.text("♥", NamedTextColor.RED));
            if (playing) health.setDisplaySlot(DisplaySlot.BELOW_NAME);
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
    private final Map<UUID, Integer> lastHealth = new HashMap<>();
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

    private String mapLabel() {
        String name = plugin.map().id();
        return name.equals("court") ? "四合院" : name;
    }

    void waiting(Player viewer, BedWarsMatch.LobbyStatus status) {
        if (running) return;
        var match = plugin.match();
        var member = match.participant(viewer.getUniqueId());
        var display = displays.computeIfAbsent(viewer.getUniqueId(), id -> new Display(viewer, plugin.map(), false));
        Component team = member.team() == null ? Component.text("自动分队", NamedTextColor.GRAY)
                : plugin.teamName(member.team());
        boolean watching = member.state() == BedWarsMatch.State.SPECTATOR;
        Component state = watching ? Component.text("旁观", NamedTextColor.AQUA)
                : member.ready() ? Component.text("已准备", NamedTextColor.GREEN)
                : Component.text("未准备", NamedTextColor.GRAY);
        display.line(0, Component.empty());
        var rotation = plugin.rotation().mode();
        boolean fixed = rotation == MapRotation.Mode.FIXED;
        display.line(1, Component.text(fixed ? "地图  " : "预览  ", NamedTextColor.WHITE)
                .append(Component.text(mapLabel(), NamedTextColor.GREEN)));
        display.line(2, Component.text("模式  ", NamedTextColor.WHITE)
                .append(Component.text((plugin.retro() ? "复古  " : "经典  ") + plugin.map().bases().size() + " 队", NamedTextColor.AQUA)));
        display.line(3, fixed ? Component.empty() : Component.text("开局" + rotation.label + "选图", NamedTextColor.YELLOW));
        display.line(4, watching ? state : Component.text("队伍  ", NamedTextColor.WHITE).append(team));
        display.line(5, watching ? Component.empty() : Component.text("状态  ", NamedTextColor.WHITE).append(state));
        display.line(6, "参赛 " + status.entrants() + " 人  已准备 " + status.prepared() + " 人", NamedTextColor.WHITE);
        if (!status.canStart()) display.line(7, status.startHint(), NamedTextColor.YELLOW);
        else if (viewer.hasPermission("caotaicup.manage.match")) display.line(7, "可用指南针开局", NamedTextColor.GREEN);
        else display.line(7, "等待管理员开局", NamedTextColor.WHITE);
        display.line(8, Component.empty());
        display.line(9, FOOTER);
    }

    void start() {
        clear(); // Automatic rotation may have changed the team colours.
        running = true;
    }

    void attach(Player player) {
        if (!running) return;
        displays.computeIfAbsent(player.getUniqueId(), id -> new Display(player, plugin.map(), true));
        syncPlayers();
        syncVisibility();
        ticks = 0;
        render(player);
    }

    void detach(Player player) {
        Display display = displays.remove(player.getUniqueId());
        if (display != null) {
            if (player.getScoreboard() == display.board) player.setScoreboard(display.previous);
            player.setPlayerListOrder(display.previousOrder);
            player.hideBossBar(display.alert);
            for (UUID id : display.concealed) {
                Player target = Bukkit.getPlayer(id);
                if (target != null) player.showPlayer(plugin, target);
            }
        }
        for (var entry : displays.entrySet()) {
            Display other = entry.getValue();
            if (other.concealed.remove(player.getUniqueId())) {
                Player viewer = Bukkit.getPlayer(entry.getKey());
                if (viewer != null) viewer.showPlayer(plugin, player);
            }
            Team team = other.board.getEntryTeam(player.getName());
            if (team != null) team.removeEntry(player.getName());
            other.board.resetScores(player.getName());
        }
        hidden.remove(player.getUniqueId());
        lastHealth.remove(player.getUniqueId());
    }

    void clear() {
        for (var id : List.copyOf(displays.keySet())) {
            Player player = Bukkit.getPlayer(id);
            if (player != null) detach(player);
        }
        displays.clear();
        hidden.clear();
        lastHealth.clear();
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

    // Paper also uses canSee when checking projectile hits and block placement.
    // Restore only the visibility changes owned by this plugin.
    private void syncVisibility() {
        boolean playing = plugin.match().phase() == BedWarsMatch.Phase.PLAYING;
        for (var entry : displays.entrySet()) {
            Player viewer = Bukkit.getPlayer(entry.getKey());
            if (viewer == null) continue;
            boolean active = playing && plugin.events().alive(viewer);
            boolean limited = playing && plugin.compass().restricted(viewer);
            Set<UUID> concealed = entry.getValue().concealed;
            for (UUID id : displays.keySet()) {
                Player target = Bukkit.getPlayer(id);
                if (target == null || target == viewer) continue;
                boolean hide = active && !plugin.events().alive(target)
                        || limited && !java.util.Objects.equals(side(target), side(viewer));
                if (hide && concealed.add(id)) viewer.hidePlayer(plugin, target);
                if (!hide && concealed.remove(id)) viewer.showPlayer(plugin, target);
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
        display.line(line++, Component.text(mapLabel(), NamedTextColor.AQUA)
                .append(Component.text("  " + format(seconds), NamedTextColor.GRAY)));
        if (match.phase() == BedWarsMatch.Phase.PLAYING && stage < Timeline.ENDS.size()) {
            Component next = stage < 4
                    ? Messages.resource(stage % 2 == 0 ? Material.DIAMOND : Material.EMERALD)
                            .appendSpace().append(Messages.level(stage < 2 ? 2 : 3))
                    : Component.text(EVENTS.get(stage - 4), NamedTextColor.GOLD);
            display.line(line++, next.append(Component.text("  " + format(remaining),
                    remaining <= 10 ? NamedTextColor.RED : NamedTextColor.WHITE)));
        } else display.line(line++, "本局结束", NamedTextColor.GOLD);
        // Eight teams use all 15 visible lines. Leave extra space on smaller maps.
        boolean compact = plugin.map().bases().size() == 8;
        if (!compact) display.line(line++, Component.empty());
        var beds = match.beds();
        for (var base : plugin.map().bases()) {
            String team = base.team();
            int count = match.remaining(team);
            Component state;
            if (count == 0) state = Component.text("✘", NamedTextColor.RED);
            else if (beds.contains(team)) state = Component.text("✔ " + count, NamedTextColor.GREEN);
            else state = Component.text(count + " 人", NamedTextColor.GOLD);
            Component row = Component.text("■ ", color(team))
                    .append(Component.text(plugin.menu().label(team) + "  ", NamedTextColor.WHITE))
                    .append(state);
            if (team.equals(member.team())) row = row.append(Component.text(" ◀ 我", NamedTextColor.GRAY));
            display.line(line++, row);
        }
        Component life = switch (member.state()) {
            case ALIVE -> Component.empty();
            case RESPAWNING -> Component.text("复活中", NamedTextColor.GOLD);
            case ELIMINATED -> Component.text("已淘汰", NamedTextColor.RED);
            default -> Component.text("旁观", NamedTextColor.AQUA);
        };
        display.line(line++, life);
        var stats = match.combatStats(id);
        display.line(line++, (plugin.retro() ? Component.text("击杀：") : KILLS).append(Component.text(stats.kills(), NamedTextColor.GREEN)));
        display.line(line++, (plugin.retro() ? Component.text("终杀：") : FINALS).append(Component.text(stats.finalKills(), NamedTextColor.GREEN)));
        display.line(line++, (plugin.retro() ? Component.text("拆床：") : BEDS).append(Component.text(match.brokenBeds(id), NamedTextColor.GREEN)));
        if (!compact) display.line(line++, Component.empty());
        display.line(line, FOOTER);
        boolean eroding = stage == 6 && seconds < 1770;
        boolean show = match.phase() == BedWarsMatch.Phase.PLAYING && stage >= 4 && stage < Timeline.ENDS.size()
                && (eroding || remaining <= 60);
        if (show) {
            int left = eroding ? 1770 - seconds : remaining;
            String label = eroding ? "虚空侵蚀，向中岛撤离" : EVENTS.get(stage - 4);
            display.alert.name(Component.text(label, NamedTextColor.GOLD)
                    .append(Component.text("  " + format(left), left <= 10 ? NamedTextColor.RED : NamedTextColor.WHITE)));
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
        if (refresh) syncVisibility();
        var players = plugin.world().getPlayers();
        for (Player target : players) {
            UUID id = target.getUniqueId();
            if (refresh) render(target);
            boolean invisible = target.hasPotionEffect(PotionEffectType.INVISIBILITY);
            boolean change = invisible ? hidden.add(id) : hidden.remove(id);
            // Sample after healing and combat every tick. Only fan out a changed
            // value; the independently refreshed sidebar still updates at 2 Hz.
            int hp = !plugin.events().alive(target) || target.isSneaking()
                    ? -1 : (int) Math.ceil(target.getHealth() + target.getAbsorptionAmount());
            Integer previous = lastHealth.put(id, hp);
            if (!refresh && !change && previous != null && previous == hp) continue;
            var changes = new EnumMap<EquipmentSlot, ItemStack>(EquipmentSlot.class);
            if (invisible && refresh || change) {
                for (var slot : ARMOR) changes.put(slot, invisible ? new ItemStack(Material.AIR) : target.getInventory().getItem(slot));
            }
            for (Player viewer : players) {
                Display display = displays.get(viewer.getUniqueId());
                if (display == null || viewer == target) continue;
                boolean ally = java.util.Objects.equals(side(target), side(viewer));
                if (!ally && !changes.isEmpty()) viewer.sendEquipmentChange(target, changes);
                var health = display.health.getScore(target.getName());
                if (hp < 0 || !ally && (invisible || plugin.compass().restricted(viewer))) {
                    if (health.isScoreSet()) health.resetScore();
                } else {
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
