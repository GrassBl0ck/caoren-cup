package cn.caotaicup.arena;

import org.bukkit.Location;
import org.bukkit.Material;
import org.bukkit.util.Vector;
import static net.kyori.adventure.text.format.NamedTextColor.YELLOW;

/** A two-block practice target. The hit centre is one block above ground. */
public final class Dummy {
    private final Orb head;
    private final Orb body;
    private final Location home;
    private final Location at;
    private Vector speed = new Vector();

    public Dummy(Location home, String caption) {
        this.home = home;
        at = home.clone();
        head = new Orb(at.clone().add(0, .45, 0), Material.CARVED_PUMPKIN, .78f);
        head.caption(caption, YELLOW);
        body = new Orb(at.clone().subtract(0, .45, 0), Material.TARGET, .98f);
    }

    public Location at() { return at; }
    public void push(Vector force) { speed = force; }
    public void remove() { head.remove(); body.remove(); }

    public void move() {
        speed.setY(speed.getY() - .07);
        at.add(speed);
        if (at.getY() <= home.getY() && at.getY() >= home.getY() - .75
                && !at.getWorld().getBlockAt(at.getBlockX(), home.getBlockY() - 2, at.getBlockZ()).isEmpty()) {
            at.setY(home.getY());
            speed.setY(0).multiply(.75);
        }
        if (at.getY() < home.getY() - 5 || at.distanceSquared(home) > 225) {
            at.set(home.getX(), home.getY(), home.getZ());
            speed.zero();
        }
        head.move(at.clone().add(0, .45, 0));
        body.move(at.clone().subtract(0, .45, 0));
    }
}
