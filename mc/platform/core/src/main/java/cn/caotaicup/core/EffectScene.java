package cn.caotaicup.core;

import org.bukkit.Color;
import org.bukkit.Location;
import org.bukkit.Material;
import org.bukkit.Particle;
import org.bukkit.Sound;
import org.bukkit.entity.BlockDisplay;
import org.bukkit.entity.Display;
import org.bukkit.entity.Player;
import org.bukkit.inventory.ItemStack;
import org.bukkit.util.Vector;
import org.joml.Matrix4f;

/** A short, viewer-local burst. No firework damage, block writes or real drops. */
final class EffectScene {
    private static final String[] SPROUT = {
            "GG   gg", " Gg gg ", "  GgG  ", "   G   ", " YYYYY ", "  YYY  ", "   Y   "
    };
    private static final String[] FOX = {
            "O     O", "OO   OO", "OOOOOOO", "OBOWOBO", " WOBOW ", "  WWW  "
    };
    private static final String[] DAISY = {
            "  YYY  ", " YYYYY ", " YYOYY ", " YYYYY ", "  YYY  ", "G  g  G", " ggGgg "
    };

    final Player viewer;
    final Location origin;
    final Effect effect;
    final boolean preview;
    final int style;
    final int duration;
    private final Vector right;
    private BlockDisplay podium;
    private int age;

    EffectScene(Player viewer, Location origin, Effect effect, int style, boolean preview) {
        this.viewer = viewer;
        this.origin = origin.clone();
        this.effect = effect;
        this.style = style;
        this.preview = preview;
        this.duration = switch (effect) {
            case HIT, JUMP, PICKUP, ACTION -> 6;
            case KILL, DEATH -> 10;
            case FINAL, BED -> 20;
            case VICTORY -> 40;
            case ISLAND, SPRAY -> 56;
            default -> 16;
        };
        double yaw = Math.toRadians(viewer.getLocation().getYaw());
        right = new Vector(Math.cos(yaw), 0, Math.sin(yaw));
    }

    boolean advance(CaotaiCupCore core) {
        if (!viewer.isOnline() || viewer.getWorld() != origin.getWorld() || age >= duration
                || viewer.getLocation().distanceSquared(origin) > 32 * 32) return false;
        int level = preview ? 2 : core.visuals(viewer);
        if (level == 0 || !preview && effect == Effect.VICTORY && !core.celebrations(viewer)) return false;
        if (age++ % (level == 1 ? 4 : 2) != 0) return true;
        if (!preview && !viewer.hasLineOfSight(origin)) return false;
        double time = (age - 1) / (double) duration;
        switch (effect) {
            case PICKUP -> ring(time, level, .24, .42, style == 1 ? Color.AQUA : Color.YELLOW);
            case ACTION -> {
                for (int side : new int[]{-1, 1}) {
                    var offset = right.clone().multiply(side * (.42 + .23 * time));
                    if (style == 1) viewer.spawnParticle(Particle.WAX_ON, origin.clone().add(offset),
                            2 * level, .05, .08, .05, .04);
                    else {
                        for (int i = 0; i < 2 * level; i++) {
                            Color color = i < 2 ? Color.AQUA : Color.FUCHSIA;
                            dust(offset.getX(), i * .065 + time * .32, offset.getZ(), color, .78f);
                        }
                    }
                }
            }
            case JUMP -> {
                ring(time, level, .31, .66, style == 1 ? Color.WHITE : Color.LIME);
                if (age == 1) viewer.spawnParticle(Particle.CLOUD, origin, 3 * level, .21, .01, .21, .018);
            }
            case HIT -> {
                if (age == 1) fragments(style == 1 ? Material.PRISMARINE_CRYSTALS : Material.RED_DYE, level * 3, .08);
                arc(time, level, style == 1 ? Color.AQUA : Color.RED);
            }
            case KILL -> {
                if (age == 1) viewer.spawnParticle(style == 1 ? Particle.WAX_ON : Particle.HAPPY_VILLAGER,
                        origin, 6 * level, .2, .32, .2, .13);
                ring(time, level, .22, .66, style == 1 ? Color.YELLOW : Color.LIME);
            }
            case DEATH -> {
                if (age == 1) {
                    fragments(style == 1 ? Material.FEATHER : Material.AMETHYST_SHARD, 7 * level, .14);
                    if (core.volume(viewer) > 0) {
                        viewer.playSound(viewer.getLocation(), style == 1 ? Sound.ITEM_BOOK_PAGE_TURN
                                : Sound.BLOCK_AMETHYST_BLOCK_BREAK, .58f * core.volume(viewer), .84f);
                    }
                }
                arc(time, level, style == 1 ? Color.WHITE : Color.PURPLE);
            }
            case FINAL -> {
                if (style == 1) {
                    // Kernels rise at different speeds and turn into cream-coloured pops at the apex.
                    for (int i = 0; i < 3 * level; i++) {
                        double a = i * 2.4;
                        double spread = time * (i % 2 == 0 ? .65 : 1.1);
                        double height = (4.8 + i % 3) * time * (1 - time);
                        dust(Math.cos(a) * spread, height, Math.sin(a) * spread,
                                time < .4 ? Color.ORANGE : Color.fromRGB(255, 245, 192), time < .4 ? .74f : 1.65f);
                    }
                    if (age == 9) fragments(Material.POPPED_CHORUS_FRUIT, 7 * level, .18);
                } else {
                    if (age == 1) viewer.spawnParticle(Particle.END_ROD, origin, 12 * level, .34, .48, .34, .09);
                    ring(time, level, .2, 1.1, Color.fromRGB(157, 128, 255));
                }
            }
            case BED -> {
                if (style == 1) {
                    if (age == 1) fragments(Material.FEATHER, 12 * level, .23);
                    for (int i = 0; i < 2 * level; i++) {
                        double angle = i * Math.PI / level;
                        var pillow = origin.clone().add(Math.cos(angle) * time * 1.6,
                                4 * time * (1.3 - time), Math.sin(angle) * time * 1.6);
                        viewer.spawnParticle(Particle.ITEM, pillow, 4, .08, .04, .08, .02, new ItemStack(Material.WHITE_WOOL));
                    }
                } else {
                    viewer.spawnParticle(Particle.CHERRY_LEAVES, origin.clone().add(0, 1.4 * time, 0),
                            2 * level, .67, .18, .67, .06);
                }
            }
            case VICTORY -> victory(core, level, time);
            case TRAIL -> trail(viewer, origin.clone().add(right.clone().multiply(2 * time - 1))
                    .add(0, time * (1 - time) * 2, 0), style);
            case SPRAY, ISLAND -> {
                if (age % 12 == 1) glyph(effect == Effect.ISLAND && style == 2 ? DAISY
                        : effect == Effect.SPRAY && style == 2 ? FOX : SPROUT, level);
            }
            default -> { }
        }
        return true;
    }

    private void fragments(Material type, int count, double speed) {
        viewer.spawnParticle(Particle.ITEM, origin, count, .2, .24, .2, speed, new ItemStack(type));
    }

    static void trail(Player viewer, Location point, int style) {
        if (style == 2) viewer.spawnParticle(Particle.SOUL_FIRE_FLAME, point, 1, 0, 0, 0, 0);
        else viewer.spawnParticle(Particle.DUST_COLOR_TRANSITION, point, 1, .025, .025, .025, 0,
                new Particle.DustTransition(Color.fromRGB(255, 243, 118), Color.LIME, .95f));
    }

    private void ring(double time, int level, double inner, double expansion, Color colour) {
        double radius = inner + expansion * time;
        for (int i = 0; i < level * 4; i++) {
            double angle = 2 * Math.PI * i / (level * 4) + time;
            dust(Math.cos(angle) * radius, time * .34, Math.sin(angle) * radius, colour, .85f);
        }
    }

    private void arc(double time, int level, Color colour) {
        for (int i = 0; i < level * 3; i++) {
            double angle = Math.PI * (i + .5) / (level * 3);
            var offset = right.clone().multiply((.28 + time * .46) * Math.cos(angle));
            dust(offset.getX(), Math.sin(angle) * .4 - .21, offset.getZ(), colour, .8f);
        }
    }

    private void glyph(String[] rows, int level) {
        double pixel = effect == Effect.ISLAND ? .22 : .14;
        for (int row = 0; row < rows.length; row++) {
            String line = rows[row];
            for (int col = 0; col < line.length(); col++) {
                char code = line.charAt(col);
                if (code == ' ' || level == 1 && (col + row) % 2 != 0) continue;
                Color colour = switch (code) {
                    case 'G' -> Color.GREEN;
                    case 'g' -> Color.LIME;
                    case 'B' -> Color.BLACK;
                    case 'W' -> Color.WHITE;
                    case 'O' -> Color.ORANGE;
                    default -> Color.YELLOW;
                };
                var offset = right.clone().multiply((col - 3) * pixel);
                dust(offset.getX(), (3 - row) * pixel, offset.getZ(), colour, 1.22f);
            }
        }
    }

    private void dust(double x, double y, double z, Color color, float size) {
        viewer.spawnParticle(Particle.DUST, origin.getX() + x, origin.getY() + y, origin.getZ() + z,
                1, 0, 0, 0, 0, new Particle.DustOptions(color, size));
    }

    private void victory(CaotaiCupCore core, int level, double time) {
        if (style == 1) {
            if (age == 1 && level == 2) {
                podium = origin.getWorld().spawn(origin, BlockDisplay.class, display -> {
                    display.setPersistent(false);
                    display.setVisibleByDefault(false);
                    display.setGravity(false);
                    display.setInvulnerable(true);
                    display.setBrightness(new Display.Brightness(15, 15));
                    display.setBlock(Material.GOLD_BLOCK.createBlockData());
                    display.setInterpolationDuration(4);
                    display.setTransformationMatrix(platform(.05f));
                });
                viewer.showEntity(core, podium);
            }
            if (podium != null && (age == 3 || age == 35)) {
                podium.setInterpolationDelay(0);
                podium.setTransformationMatrix(platform(age == 3 ? .62f : .05f));
            }
            if (age % 8 == 1) ring(time, level, .68, .6, Color.YELLOW);
            if (age == 9) viewer.spawnParticle(Particle.FIREWORK, origin.clone().add(0, 1.3, 0),
                    18 * level, .5, .23, .5, .15);
        } else {
            for (int i = 0; i < level + 1; i++) {
                double a = time * Math.PI * 4 + 2 * Math.PI * i / (level + 1);
                viewer.spawnParticle(Particle.END_ROD, origin.clone().add(Math.cos(a), .8 + Math.sin(a * 2) * .58,
                        Math.sin(a)), 2, .01, .01, .01, .005);
            }
        }
    }

    private static Matrix4f platform(float height) {
        return new Matrix4f().translate(-.7f, -.64f, -.7f).scale(1.4f, height, 1.4f);
    }

    void close() {
        if (podium != null) podium.remove();
    }
}
