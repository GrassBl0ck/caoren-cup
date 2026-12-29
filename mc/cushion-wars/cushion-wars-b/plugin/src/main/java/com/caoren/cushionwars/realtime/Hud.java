package com.caoren.cushionwars.realtime;

import com.caoren.cushionwars.realtime.rules.MatchEngine;
import com.caoren.cushionwars.realtime.rules.PlayerState;
import com.caoren.cushionwars.realtime.rules.Side;
import com.caoren.cushionwars.realtime.rules.Timeline;
import java.util.HashMap;
import java.util.HashSet;
import java.util.List;
import java.util.Map;
import java.util.Set;
import java.util.UUID;
import net.kyori.adventure.text.Component;
import io.papermc.paper.scoreboard.numbers.NumberFormat;
import net.kyori.adventure.bossbar.BossBar;
import net.kyori.adventure.key.Key;
import net.kyori.adventure.text.object.ObjectContents;
import org.bukkit.Bukkit;
import org.bukkit.entity.Entity;
import org.bukkit.entity.Player;
import org.bukkit.scoreboard.Criteria;
import org.bukkit.scoreboard.DisplaySlot;
import org.bukkit.scoreboard.Objective;
import org.bukkit.scoreboard.Scoreboard;

import static net.kyori.adventure.text.format.NamedTextColor.*;

/**
 * 独立计分板与准星血量。己方每名队员的生命、普通 AP、临时 AP、激活机会和比赛库存全部保留；
 * 敌方只在准星指向且无遮挡时显示当前/最大生命，不显示 AP、激活次数或库存。
 */
public class Hud {
    private static final String OBJECTIVE = "cwb_status";
    private final CushionWarsRealtimePlugin plugin;
    private final Map<UUID, Scoreboard> boards = new HashMap<>();
    private final DisplayLease<Scoreboard> display = new DisplayLease<>();
    private final Set<UUID> showingHealth = new HashSet<>();
    private final BossBar match = BossBar.bossBar(Component.empty(), 1, BossBar.Color.YELLOW,
            BossBar.Overlay.PROGRESS);
    private static final Component CLOCK = icon("clock_00");
    private static final Component RED_SEAT = icon("red_cushion");
    private static final Component BLUE_SEAT = icon("blue_cushion");
    private static final Component DOOR = icon("oak_door");
    private static final Component HEAL = icon("potion");
    private static final Component SPLASH = icon("splash_potion");
    private static final Component ARROW = icon("arrow");

    private static Component icon(String name) {
        return Component.object(ObjectContents.sprite(Key.key("minecraft:items"), Key.key("minecraft:item/" + name)));
    }

    public Hud(CushionWarsRealtimePlugin plugin) {
        this.plugin = plugin;
    }

    public void apply(Player player) {
        boards.computeIfAbsent(player.getUniqueId(), id -> {
            Scoreboard board = Bukkit.getScoreboardManager().getNewScoreboard();
            Objective objective = board.registerNewObjective(OBJECTIVE, Criteria.DUMMY,
                    Component.text("坐垫战争（即时制）", GOLD));
            objective.numberFormat(NumberFormat.blank());
            objective.setDisplaySlot(DisplaySlot.SIDEBAR);
            player.showBossBar(match);
            return board;
        });
        if (player.getScoreboard() != boards.get(player.getUniqueId())) {
            display.acquire(player.getUniqueId(), player.getScoreboard(), boards.get(player.getUniqueId()));
            player.setScoreboard(boards.get(player.getUniqueId()));
        }
    }

    public void clear(Player player) {
        if (boards.remove(player.getUniqueId()) == null) return;
        showingHealth.remove(player.getUniqueId());
        player.hideBossBar(match);
        display.release(player.getUniqueId(), player.getScoreboard(), player::setScoreboard);
        player.sendActionBar(Component.empty());
    }

    public void clearAll() {
        for (Player player : Bukkit.getOnlinePlayers()) {
            if (boards.containsKey(player.getUniqueId())) {
                clear(player);
            }
        }
        boards.clear();
        showingHealth.clear();
    }

    /** 每 10 tick 刷新一次；只读取已提交的规则状态。 */
    public void update(MatchEngine engine) {
        int width = engine.currentHalf() * 2 + 1;
        int remaining = Math.max(0, Timeline.DEADLINE_TICK - engine.tick());
        match.progress((float) remaining / Timeline.DEADLINE_TICK);
        match.name(Component.text("红 " + engine.aliveCount(Side.RED) + "人 " + engine.centerCount(Side.RED) + "格", RED)
                .append(Component.text("   " + Math.ceilDiv(remaining, 20) + "秒   ", YELLOW))
                .append(Component.text("蓝 " + engine.aliveCount(Side.BLUE) + "人 " + engine.centerCount(Side.BLUE) + "格", AQUA))
                .append(Component.text("   " + width + "×" + width, WHITE)));
        for (Player player : plugin.getServer().getOnlinePlayers()) {
            PlayerState state = engine.player(player.getUniqueId().toString());
            if (state == null || !plugin.arena().inWorld(player.getLocation())) {
                if (boards.containsKey(player.getUniqueId())) {
                    clear(player);
                }
                continue;
            }
            apply(player);
            render(player, state, engine);
            crosshair(player, state, engine);
        }
    }

    private void render(Player player, PlayerState state, MatchEngine engine) {
        Objective objective = boards.get(player.getUniqueId()).getObjective(OBJECTIVE);
        if (objective == null) return;
        // Eight players fit the sidebar's 15 rows by using the title for the viewer's own vitals.
        var team = engine.sidePlayers(state.side());
        Component title = vitals(state, true, engine.tick(), team);
        if (!title.equals(objective.displayName())) objective.displayName(title);
        int line = 15;
        set(objective, supplies(state, engine.tick()), line--);
        for (PlayerState mate : team) {
            if (mate == state) continue;
            set(objective, vitals(mate, false, engine.tick(), team), line--);
            set(objective, supplies(mate, engine.tick()), line--);
        }
    }

    private static final int[] NAME_SPLITS = {4, 3, 5, 2, 6, 1, 7, 0};

    private static String shortName(PlayerState mate, List<PlayerState> team) {
        String name = mate.name();
        if (name.length() <= 8) return name;
        // Keep the name within eight glyphs but shift the ellipsis for teammates
        // with a common prefix and suffix, e.g. PracticeNine and PracticePine.
        for (int split : NAME_SPLITS) {
            String head = name.substring(0, split);
            String tail = name.substring(name.length() - (7 - split));
            boolean ambiguous = team.stream().anyMatch(other -> other != mate
                    && other.name().startsWith(head) && other.name().endsWith(tail));
            if (!ambiguous) return head + "…" + tail;
        }
        int middle = (name.length() - 6) / 2;
        return "…" + name.substring(middle, middle + 6) + "…";
    }

    static Component vitals(PlayerState mate, boolean self, int tick, List<PlayerState> team) {
        String label = self ? mate.side().label() : mate.spawnIndex() + " " + shortName(mate, team);
        var line = Component.text().append(Component.text(label, mate.side() == Side.RED ? RED : AQUA));
        if (!mate.alive()) return line.append(Component.text(" 已淘汰", GRAY)).build();
        line.append(Component.text(" ♥" + fmt(mate.health()) + "/" + fmt(mate.maxHealth()), WHITE))
                .append(Component.text(" 行动点" + mate.ap().normal(), AQUA));
        int recovery = mate.ap().nextRecoveryTick();
        if (recovery > 0) {
            String untilNext = seconds(recovery, tick) + "秒";
            line.append(Component.text(self ? " 恢复还需" + untilNext : " " + untilNext, GRAY));
        } else if (self) {
            line.append(Component.text(" 已满", GRAY));
        }
        return line.build();
    }

    static Component supplies(PlayerState mate, int tick) {
        if (!mate.alive()) return Component.empty();
        var line = Component.text().append(CLOCK).append(Component.text(mate.ap().activationsLeft(), LIGHT_PURPLE));
        var times = mate.ap().tempExpiries();
        if (!times.isEmpty()) {
            String remaining = times.stream().map(t -> seconds(t, tick))
                    .collect(java.util.stream.Collectors.joining("/", " +", "秒"));
            line.append(Component.text(remaining, YELLOW));
        }
        return line.append(Component.space()).append(mate.side() == Side.RED ? RED_SEAT : BLUE_SEAT)
                .append(Component.text(mate.cushions()))
                .append(DOOR).append(Component.text(mate.doors())).append(Component.space())
                .append(HEAL).append(Component.text(mate.healingPotions()))
                .append(SPLASH).append(Component.text(mate.splashPotions()))
                .append(ARROW).append(Component.text(mate.tippedArrows())).build();
    }

    private static String seconds(int expiry, int tick) {
        return fmt(Math.ceilDiv(Math.max(0, expiry - tick), 2) / 10.0);
    }

    private void crosshair(Player player, PlayerState state, MatchEngine engine) {
        if (!state.alive()) {
            clearActionBar(player);
            return;
        }
        Entity target = player.getTargetEntity(40, false);
        if (!(target instanceof Player other) || !player.canSee(other) || !player.hasLineOfSight(other)) {
            clearActionBar(player);
            return;
        }
        PlayerState otherState = engine.player(other.getUniqueId().toString());
        if (otherState == null || otherState.side() == state.side() || !otherState.alive()) {
            clearActionBar(player);
            return;
        }
        // Refresh while aiming: a static action bar otherwise fades even with a valid target.
        String text = otherState.name() + "  生命 " + fmt(otherState.health()) + "/" + fmt(otherState.maxHealth());
        player.sendActionBar(Component.text(text, RED));
        showingHealth.add(player.getUniqueId());
    }

    private void clearActionBar(Player player) {
        if (showingHealth.remove(player.getUniqueId())) {
            player.sendActionBar(Component.empty());
        }
    }

    private void set(Objective objective, Component label, int line) {
        // Separate score identity from the rendered name. Equal stats or shared name prefixes must not merge rows.
        var score = objective.getScore("cwb_" + line);
        if (!score.isScoreSet()) score.setScore(line);
        if (!label.equals(score.customName())) score.customName(label);
    }

    private static String fmt(double value) {
        if (value == Math.rint(value)) {
            return Integer.toString((int) value);
        }
        return String.format(java.util.Locale.ROOT, "%.1f", value);
    }

    /** 供 /cwb config show 使用的缩圈时间文本。 */
    public static String timelineText(int teamSize) {
        StringBuilder out = new StringBuilder();
        int[] ticks = Timeline.shrinkTicks(teamSize);
        for (int i = 0; i < ticks.length; i++) {
            if (i > 0) {
                out.append("、");
            }
            out.append(ticks[i] / 20.0);
        }
        return out.toString();
    }
}
