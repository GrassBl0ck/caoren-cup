package cn.caotaicup.blastball;

import cn.caotaicup.core.CaotaiCupCore;
import cn.caotaicup.core.ChatIcon;
import java.time.Duration;
import java.util.Collection;
import net.kyori.adventure.bossbar.BossBar;
import net.kyori.adventure.text.Component;
import net.kyori.adventure.title.Title;
import org.bukkit.Color;
import org.bukkit.Location;
import org.bukkit.Material;
import org.bukkit.Particle;
import org.bukkit.Sound;
import org.bukkit.entity.BlockDisplay;
import org.bukkit.entity.Display;
import org.bukkit.entity.Player;
import org.bukkit.entity.TextDisplay;
import org.joml.Matrix4f;

import static net.kyori.adventure.text.format.NamedTextColor.*;

/** Ball position is authoritative in Match. Neither display can move, damage or collide on its own. */
final class Presentation {
    private final CaotaiCupCore core;
    private final Arena arena;
    private final Collection<Player> audience;
    private final BossBar bar = BossBar.bossBar(Component.empty(), 1, BossBar.Color.WHITE, BossBar.Overlay.PROGRESS);
    private BlockDisplay model;
    private TextDisplay clock;

    Presentation(CaotaiCupCore core, Arena arena, Collection<Player> audience) {
        this.core = core;
        this.arena = arena;
        this.audience = audience;
    }

    void show(Player player) {
        player.showBossBar(bar);
    }

    void hide(Player player) {
        player.hideBossBar(bar);
        player.clearTitle();
        player.sendActionBar(Component.empty());
    }

    void removeBall() {
        if (model != null) model.remove();
        if (clock != null) clock.remove();
        model = null;
        clock = null;
    }

    void clear() {
        removeBall();
        audience.forEach(this::hide);
    }

    void announceCommon(String text) {
        CaotaiCupCore.commonAnnouncement(audience, text);
    }

    void announce(String text) {
        Component line = ChatIcon.BLASTBALL.line(RED, text);
        for (Player player : audience) player.sendMessage(line);
    }

    static void title(Player player, String first, String second, Side side) {
        player.showTitle(Title.title(Component.text(first, side == null ? GOLD : side == Side.RED ? RED : AQUA),
                Component.text(second, WHITE), Title.Times.times(Duration.ofMillis(80),
                        Duration.ofMillis(1100), Duration.ofMillis(220))));
    }

    private static void visible(Display display) {
        display.setPersistent(false);
        display.setInvulnerable(true);
        display.setGravity(false);
        display.setBrightness(new Display.Brightness(15, 15));
        display.setTeleportDuration(1);
        display.setViewRange(2);
    }

    private static String tenths(int ticks) {
        int units = (ticks + 1) / 2;
        return units / 10 + "." + units % 10;
    }

    private void draw(Location place, Match game) {
        int fuse = game.fuse;
        Location label = place.clone().add(0, .86, 0);
        if (model == null || !model.isValid() || clock == null || !clock.isValid()) {
            removeBall();
            model = arena.world().spawn(place, BlockDisplay.class, display -> {
                visible(display);
                display.setBlock(Material.TNT.createBlockData());
                display.setGlowing(true);
                display.setTransformationMatrix(new Matrix4f().scale(.92f).translate(-.5f, -.5f, -.5f));
            });
            clock = arena.world().spawn(label, TextDisplay.class, display -> {
                visible(display);
                display.setBillboard(Display.Billboard.CENTER);
                display.setShadowed(true);
                display.setBackgroundColor(Color.fromARGB(185, 20, 22, 28));
            });
        } else {
            move(model, place);
            move(clock, label);
        }
        boolean urgent = game.lit && fuse <= 60;
        String direction = game.lit ? "" : "打出白线 ";
        if (game.lit && Math.abs(game.ball.vx) > .08) direction = game.ball.vx > 0 ? "往蓝区 " : "往红区 ";
        Component labelText = Component.text(" " + direction + tenths(fuse) + " 秒 ", !game.lit ? AQUA : urgent ? RED : GOLD);
        if (!labelText.equals(clock.text())) clock.text(labelText);
        Color glow = !game.lit ? Color.AQUA : urgent && fuse % 8 < 4 ? Color.RED : Color.YELLOW;
        if (game.hit != null) glow = impactColor(game.hit);
        if (!glow.equals(model.getGlowColorOverride())) model.setGlowColorOverride(glow);
    }

    private static void move(Display display, Location place) {
        // Send both positions on every physics tick, even if the clock text and glow are unchanged.
        // On Purpur 26.4.1 the interpolation restart marks the display for immediate tracking.
        display.setInterpolationDelay(0);
        if (!display.teleport(place)) throw new IllegalStateException("炸弹球显示移动失败");
    }

    private static Color impactColor(Match.Hit hit) {
        if (hit.action() == Match.Action.PARRY) return Color.AQUA;
        return hit.power() == 1 ? Color.ORANGE : Color.WHITE;
    }

    private void sound(Player player, Sound sound, float pitch) {
        float volume = core.volume(player);
        if (volume > 0) player.playSound(player.getLocation(), sound, volume * .65f, pitch);
    }

    void boom(Match match) {
        var ball = match.ball;
        Location point = arena.at(ball.x, 0, ball.z);
        for (Player player : audience) {
            sound(player, Sound.ENTITY_GENERIC_EXPLODE, 1.35f);
            if (core.visuals(player) > 0) {
                player.spawnParticle(Particle.EXPLOSION, point, 3, 1, .6, 1, 0);
                if (core.visuals(player) == 2) player.spawnParticle(Particle.FLAME, point, 36, 1, .15, 1, .12);
            }
        }
    }

    private void effects(Player player, Match match, Location point) {
        var ball = match.ball;
        if (match.hit != null) {
            boolean block = match.hit.action() == Match.Action.PARRY;
            Sound impact = match.hit.power() == 1 ? Sound.ENTITY_PLAYER_ATTACK_CRIT : Sound.ENTITY_PLAYER_ATTACK_STRONG;
            sound(player, block ? Sound.ITEM_SHIELD_BLOCK : impact, (float) (1.17 - .48 * match.hit.power()));
        } else if (ball.popped) sound(player, Sound.BLOCK_NOTE_BLOCK_BANJO, 1.7f);
        else if (ball.banked) sound(player, Sound.BLOCK_NOTE_BLOCK_BASEDRUM, 1.6f);
        if (match.lit && match.fuse == match.fuseLength) sound(player, Sound.BLOCK_NOTE_BLOCK_BELL, 1.3f);
        else if (match.lit && match.fuse <= 60 && match.fuse % (match.fuse <= 20 ? 5 : 10) == 0) {
            sound(player, Sound.BLOCK_NOTE_BLOCK_HAT, 1.7f);
        }
        int visuals = core.visuals(player);
        if (visuals == 0) return;
        if (match.hit != null) {
            var puff = new Particle.DustOptions(impactColor(match.hit), match.hit.power() == 1 ? 1.6f : 1.1f);
            player.spawnParticle(Particle.DUST, point, visuals * 8, .38, .38, .38, 0, puff);
        } else if (ball.popped || ball.banked) {
            player.spawnParticle(Particle.FIREWORK, point, visuals * 5, .2, .2, .2, .09);
        }
    }

    private static String clock(Match game) {
        if (game.extra) return "加赛 " + (game.missedExtra + 1) + "/" + Match.EXTRA_ATTEMPTS;
        int left = (Match.LIMIT - game.elapsed + 19) / 20;
        return left / 60 + ":" + (left % 60 < 10 ? "0" : "") + left % 60;
    }

    private static String danger(Court.Ball ball) {
        if (ball.lastHalf == null) return "中线";
        String side = ball.lastHalf.label;
        if (Side.half(ball.x) == null) return "白线算" + side + "区";
        return side + "区" + (ball.hot() ? "  正在回弹" : "");
    }

    private void scoreboard(Match game) {
        String state;
        float progress;
        var color = BossBar.Color.WHITE;
        if (game.absence > 0) {
            state = "暂停 " + (Match.GRACE - game.absence + 19) / 20 + " 秒";
            progress = 1 - game.absence / (float) Match.GRACE;
            color = BossBar.Color.YELLOW;
        } else if (game.serving > 0) {
            state = "发球 " + (game.serving + 19) / 20;
            progress = game.serving / (float) Match.SERVE;
        } else if (!game.lit) {
            state = "把球打出白线  " + tenths(game.fuse);
            progress = game.fuse / (float) Match.CONTEST;
            color = BossBar.Color.BLUE;
        } else {
            state = danger(game.ball) + "  " + tenths(game.fuse) + " 秒";
            progress = game.fuse / (float) game.fuseLength;
            color = game.fuse <= 60 ? BossBar.Color.RED : BossBar.Color.YELLOW;
        }
        bar.name(Component.text(game.practice ? "练习  " : "", GRAY)
                .append(Component.text("红 " + game.red, RED))
                .append(Component.text("  :  ", GRAY)).append(Component.text(game.blue + " 蓝", AQUA))
                .append(Component.text("    " + state, color == BossBar.Color.RED ? RED : WHITE))
                .append(Component.text("    " + clock(game), GOLD)));
        bar.color(color).progress(progress);
    }

    private static String bearing(Location loc, Court.Ball ball) {
        double dx = ball.x + .5 - loc.getX();
        double dz = ball.z + .5 - loc.getZ();
        double angle = Math.toDegrees(Math.atan2(-dx, dz)) - loc.getYaw();
        int octant = Math.floorMod((int) Math.round(angle / 45), 8);
        String arrow = switch (octant) {
            case 0 -> "↑";
            case 1 -> "↗";
            case 2 -> "→";
            case 3 -> "↘";
            case 4 -> "↓";
            case 5 -> "↙";
            case 6 -> "←";
            default -> "↖";
        };
        return arrow + " 球 " + Math.round(Math.hypot(dx, dz)) + " 格";
    }

    private static void cue(Player player, Component line, int ticks) {
        player.showTitle(Title.title(Component.empty(), line, Title.Times.times(
                Duration.ZERO, Duration.ofMillis(ticks * 50L), Duration.ofMillis(50))));
    }

    private void hands(Player player, Match.Seat seat) {
        if (seat.guard > 0) {
            if (seat.guard == Match.PARRY_WINDOW) cue(player, Component.text("挡球中", AQUA), seat.guard);
            return;
        }
        if (seat.feedbackTicks == Match.FEEDBACK_TICKS) {
            Component response = switch (seat.feedback) {
                case HIT -> Component.text("击中", WHITE);
                case DRIVE -> Component.text("加力击中", YELLOW);
                case SMASH -> Component.text("重击！", GOLD);
                case BLOCK -> Component.text("挡回去了！", AQUA);
                case MISSED -> Component.text("没打中", GRAY);
                case NO_BALL -> Component.text("没挡到来球", GRAY);
                case WAIT -> Component.text("稍等再挡", GRAY);
            };
            cue(player, response, seat.feedbackTicks);
        }
        if (seat.charge == Match.WINDUP) sound(player, Sound.BLOCK_NOTE_BLOCK_PLING, 1.65f);
        if (seat.charge == Match.OVERHEAT + 1) {
            if (seat.feedbackTicks == 0 && player.getTicksLived() % 5 == 0) {
                cue(player, Component.text("松开潜行，再蹲下", RED), 6);
            }
            return;
        }
        if (seat.charge == 0 || seat.feedbackTicks > 0 && seat.charge < Match.WINDUP) return;
        if (seat.charge > 1 && seat.charge % 2 != 0) return;
        int cells = Match.WINDUP / 2;
        if (seat.charge < Match.WINDUP) {
            int filled = Math.max(1, seat.charge / 2);
            cue(player, Component.text("蓄力  " + "▌".repeat(filled), YELLOW)
                    .append(Component.text("▌".repeat(cells - filled), DARK_GRAY)), 3);
        } else {
            int left = cells - (seat.charge - Match.WINDUP) / 2;
            cue(player, Component.text("左键重击  " + "▌".repeat(left), left > 3 ? GREEN : RED)
                    .append(Component.text("▌".repeat(cells - left), DARK_GRAY)), 3);
        }
    }

    void frame(Match game) {
        scoreboard(game);
        Location point = null;
        if (game.serving == 0 && game.absence == 0) {
            var ball = game.ball;
            point = arena.at(ball.x, ball.y, ball.z);
            draw(point, game);
        }
        for (Player player : audience) {
            if (point != null) effects(player, game, point);
            Match.Seat seat = game.seat(player.getUniqueId());
            if (seat == null || game.absence > 0) continue;
            if (point == null) continue;
            boolean holdingBat = player.getInventory().getHeldItemSlot() == 0;
            if (holdingBat) hands(player, seat);
            if (game.elapsed % 2 == 0) {
                String tip = seat.side.label + "队  " + bearing(player.getLocation(), game.ball);
                if (!holdingBat) tip += "   拿起球拍";
                else if (game.serves == 1 && seat.hits == 0) tip += "   左键挥拍   右键挡球";
                player.sendActionBar(Component.text(tip, seat.side == Side.RED ? RED : AQUA));
            }
        }
    }
}
