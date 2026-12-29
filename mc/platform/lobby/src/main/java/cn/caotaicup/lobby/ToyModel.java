package cn.caotaicup.lobby;

import java.util.ArrayList;
import java.util.List;
import org.bukkit.Location;
import org.bukkit.Material;
import org.bukkit.entity.BlockDisplay;
import org.bukkit.entity.Display;
import org.bukkit.entity.ItemDisplay;
import org.bukkit.entity.Player;
import org.bukkit.inventory.ItemStack;
import org.joml.Matrix4f;

/** One private, non-interactive miniature. Local +Z is the nose and Y=0 is the ground. */
final class ToyModel {
    private final CaotaiCupLobby plugin;
    private final Player owner;
    private final List<BlockDisplay> parts = new ArrayList<>();
    private ItemDisplay prop;

    ToyModel(CaotaiCupLobby plugin, Player owner) {
        this.plugin = plugin;
        this.owner = owner;
    }

    private static void prepare(Display display) {
        display.setVisibleByDefault(false);
        display.setPersistent(false);
        display.setInvulnerable(true);
        display.setGravity(false);
        display.setTeleportDuration(2);
        display.setInterpolationDuration(2);
        display.setBrightness(new Display.Brightness(14, 14));
    }

    private void part(Location position, Material material, float x, float y, float z, float w, float h, float d) {
        var piece = position.getWorld().spawn(position, BlockDisplay.class, display -> {
            prepare(display);
            display.setBlock(material.createBlockData());
            display.setTransformationMatrix(new Matrix4f().translate(x - w / 2, y, z - d / 2).scale(w, h, d));
        });
        parts.add(piece);
        owner.showEntity(plugin, piece);
    }

    void car(Location origin) {
        part(origin, Material.YELLOW_CONCRETE, 0, .11f, 0, .59f, .21f, .91f);
        part(origin, Material.CYAN_STAINED_GLASS, 0, .32f, -.05f, .47f, .19f, .45f);
        part(origin, Material.WHITE_CONCRETE, 0, .51f, -.06f, .48f, .04f, .45f);
        part(origin, Material.RED_CONCRETE, 0, .34f, -.4f, .72f, .07f, .12f);
        for (float sign : new float[]{-1, 1}) {
            part(origin, Material.SEA_LANTERN, sign * .19f, .2f, .46f, .12f, .08f, .035f);
            for (float end : new float[]{-1, 1}) {
                part(origin, Material.BLACK_CONCRETE, sign * .31f, 0, end * .26f, .13f, .22f, .22f);
            }
        }
    }

    void puppy(Location origin) {
        part(origin, Material.ORANGE_CONCRETE, 0, .13f, -.08f, .34f, .31f, .52f);
        part(origin, Material.LIME_CONCRETE, 0, .12f, .12f, .36f, .33f, .07f);
        part(origin, Material.ORANGE_CONCRETE, 0, .27f, .26f, .44f, .39f, .35f);
        part(origin, Material.WHITE_CONCRETE, 0, .29f, .46f, .29f, .16f, .12f);
        part(origin, Material.BLACK_CONCRETE, 0, .39f, .53f, .1f, .075f, .04f);
        part(origin, Material.WHITE_CONCRETE, 0, .39f, -.35f, .11f, .19f, .13f);
        for (float side : new float[]{-1, 1}) {
            part(origin, Material.BROWN_CONCRETE, side * .15f, .64f, .25f, .12f, .15f, .11f);
            part(origin, Material.BLACK_CONCRETE, side * .13f, .5f, .44f, .055f, .067f, .025f);
            for (float end : new float[]{-1, 1}) {
                part(origin, Material.WHITE_CONCRETE, side * .1f, .01f, end * .18f - .06f, .11f, .15f, .12f);
            }
        }
    }

    void prop(Location point, Material material) {
        removeProp();
        prop = point.getWorld().spawn(point, ItemDisplay.class, display -> {
            prepare(display);
            display.setBillboard(Display.Billboard.CENTER);
            display.setItemStack(new ItemStack(material));
            display.setTransformationMatrix(new Matrix4f().scale(.59f));
        });
        owner.showEntity(plugin, prop);
    }

    void removeProp() {
        if (prop != null) prop.remove();
        prop = null;
    }

    private static boolean move(Display display, Location point) {
        if (!display.isValid()) return false;
        display.setInterpolationDelay(0);
        return display.teleport(point);
    }

    boolean pose(Location point, Location target) {
        if (target != null && prop != null && !move(prop, target)) return false;
        for (var piece : parts) if (!move(piece, point)) return false;
        return true;
    }

    void clear() {
        for (var part : parts) part.remove();
        parts.clear();
        removeProp();
    }
}
