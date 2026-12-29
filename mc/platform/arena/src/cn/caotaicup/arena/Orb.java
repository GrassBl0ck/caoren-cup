package cn.caotaicup.arena;

import net.kyori.adventure.text.Component;
import net.kyori.adventure.text.format.NamedTextColor;
import org.bukkit.Location;
import org.bukkit.Material;
import org.bukkit.entity.BlockDisplay;
import org.bukkit.entity.Display;
import org.bukkit.entity.TextDisplay;
import org.bukkit.util.Vector;

/** Non-persistent visuals. Collision and motion belong to the owning game. */
public final class Orb {
    private final BlockDisplay model;
    private final TextDisplay label;
    private Material material;
    private String caption;
    private NamedTextColor color;

    public Orb(Location origin, Material material, float side) {
        model = origin.getWorld().spawn(center(origin), BlockDisplay.class, display -> {
            display.setPersistent(false);
            display.setTeleportDuration(1);
            display.setBrightness(new Display.Brightness(15, 15));
            var transform = display.getTransformation();
            transform.getScale().set(side);
            transform.getTranslation().set(-side / 2);
            display.setTransformation(transform);
        });
        label = origin.getWorld().spawn(origin.clone().add(0, .75, 0), TextDisplay.class, display -> {
            display.setPersistent(false);
            display.setBillboard(Display.Billboard.CENTER);
            display.setShadowed(true);
            display.setTeleportDuration(1);
        });
        skin(material);
    }

    private static Location center(Location p) {
        // Keep the tracking origin at the physics centre, independent of the thrower's rotation.
        return new Location(p.getWorld(), p.getX(), p.getY(), p.getZ());
    }

    public void skin(Material type) {
        if (material == type) return;
        model.setBlock(type.createBlockData());
        material = type;
    }

    public void move(Location to) {
        model.teleport(center(to));
        label.teleport(to.clone().add(0, .75, 0));
    }

    public void caption(String text, NamedTextColor shade) {
        if (text.equals(caption) && color == shade) return;
        label.text(Component.text(text, shade));
        color = shade;
        caption = text;
    }

    public void remove() {
        model.remove();
        label.remove();
    }

    /** Ray selection with a close-range assist, never selecting objects behind the camera. */
    public static boolean aimed(Location eye, Location target, double reach, double radius) {
        Vector offset = target.toVector().subtract(eye.toVector());
        double along = offset.dot(eye.getDirection());
        return along > 0 && offset.lengthSquared() <= reach * reach
                && offset.lengthSquared() - along * along <= radius * radius;
    }
}
