package cn.caotaicup.devour;

import org.bukkit.util.Vector;

public final class MassTest {
    public static void main(String[] args) {
        var body = new Mass();
        double initial = body.impact();
        assert !body.spend(1);
        for (int i = 0; i < Mass.CAP; i++) assert body.eat();
        assert !body.eat() && body.impact() > initial && body.scale() > 1.5;
        for (int i = 0; i < 30; i++) body.steer(new Vector(1,0,0));
        assert body.steer(new Vector(-1,0,0)).getX() > 0;
        assert body.spend(2) && body.spend(1) && body.amount() == Mass.CAP-3;
        var up = Mass.recoil(new Vector(.6,-.8,0));
        assert up.getY() > 1 && up.getX() < 0;
        System.out.println("PASS: growth, finite stock, resistance to turning, recoil and dash cost");
    }
}
