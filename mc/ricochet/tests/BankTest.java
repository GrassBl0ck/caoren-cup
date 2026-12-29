package cn.caotaicup.ricochet;

import org.bukkit.Material;
import org.bukkit.util.Vector;

public final class BankTest {
    public static void main(String[] args) {
        var launch = new Vector(-1, .13, .9);
        var wall = new Vector(0, 0, -1);
        var metal = Bank.reflect(launch, wall, Material.IRON_BLOCK);
        assert metal.equals(new Vector(-1,.13,-.9));
        assert launch.equals(new Vector(-1,.13,.9));
        assert Bank.delay(Material.PURPLE_CONCRETE) == 12 && Bank.delay(Material.ORANGE_CONCRETE) == 0;
        var fast = Bank.reflect(launch, wall, Material.ORANGE_CONCRETE);
        assert fast.length() > launch.length();
        for (int i = 0; i < 6; i++) fast = Bank.reflect(fast, wall, Material.ORANGE_CONCRETE);
        assert fast.length() < 2.301;
        System.out.println("PASS: reflection, delay, acceleration and cap");
    }
}
