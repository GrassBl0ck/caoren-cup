package cn.caotaicup.core;

import java.util.Map;
import org.bukkit.Color;
import org.bukkit.FluidCollisionMode;
import org.bukkit.Material;
import org.bukkit.Particle;
import org.bukkit.entity.Player;
import org.bukkit.util.Vector;

/** Local pixel flashes. There is no glyph entity or marker at a generator. */
final class PickupGlyph {
    static final int INTERVAL = 26;
    private static final String[] SEED = {
            "  LG  GL ", "   LGGL  ", "    G    ", "  HDDDH  ", " DWLLLHD ",
            "  DHLLD  ", "   DHD   ", "    D    "
    };
    private static final String[] COMET = {
            "      W  ", "   W  H  ", "     HLH ", "    HLWLH", "   LLHLH ",
            "  LG  H  ", " G  L    ", "D  G     "
    };
    private static final String[] SMALL_SEED = {"G   G", " GGG ", "DWLHD", " DHD ", "  D  "};
    private static final String[] SMALL_COMET = {"   W ", "  HLH", " LWH ", "G L  ", " D   "};

    enum Gem {
        DIAMOND(0x1a97e5, 0x80f6ff),
        EMERALD(0x05a45e, 0x95ffad),
        GOLD(0xed8612, 0xffdf5b);

        final Color dark;
        final Color light;
        Gem(int dark, int light) {
            this.dark = Color.fromRGB(dark);
            this.light = Color.fromRGB(light);
        }
    }

    private PickupGlyph() {}

    static Gem from(Map<Material, Integer> batch, boolean retro) {
        if (retro) return batch.containsKey(Material.GOLD_INGOT) ? Gem.GOLD : null;
        if (batch.containsKey(Material.EMERALD)) return Gem.EMERALD;
        return batch.containsKey(Material.DIAMOND) ? Gem.DIAMOND : null;
    }

    static void flash(Player viewer, Gem gem, int style, int level) {
        if (style == 0 || level == 0) return;
        var eye = viewer.getEyeLocation();
        Vector forward = eye.getDirection();
        double yaw = Math.toRadians(eye.getYaw());
        Vector right = new Vector(Math.cos(yaw), 0, Math.sin(yaw));
        Vector up = forward.clone().crossProduct(right);
        // Even looking straight down, every pixel stays at least 10 degrees above the reticle.
        Vector aim = forward.clone().add(up.clone().multiply(.315)).normalize();
        var obstruction = eye.getWorld().rayTraceBlocks(eye, aim, 2.8, FluidCollisionMode.NEVER, true);
        double distance = obstruction == null ? 2.8 : Math.max(.45,
                obstruction.getHitPosition().distance(eye.toVector()) * .76);
        var center = eye.add(aim.multiply(distance));
        String[] image = level == 1 ? (style == 1 ? SMALL_SEED : SMALL_COMET) : (style == 1 ? SEED : COMET);
        double spacing = distance * (level == 1 ? .047 : .029);
        float size = (float) Math.clamp(spacing * 8.6, .24, 1.1);
        for (int y = 0; y < image.length; y++) {
            String row = image[y];
            for (int x = 0; x < row.length(); x++) {
                char pixel = row.charAt(x);
                if (pixel == ' ') continue;
                Color tint = switch (pixel) {
                    case 'G' -> Color.fromRGB(149, 238, 53);
                    case 'D' -> gem.dark;
                    case 'W' -> Color.WHITE;
                    case 'H' -> gem.light.mixColors(Color.WHITE);
                    default -> gem.light;
                };
                var point = center.clone()
                        .add(right.clone().multiply((x - (row.length() - 1) * .5) * spacing))
                        .add(up.clone().multiply(((image.length - 1) * .5 - y) * spacing));
                viewer.spawnParticle(Particle.DUST, point, 1, 0, 0, 0, 0, new Particle.DustOptions(tint, size));
            }
        }
    }
}
