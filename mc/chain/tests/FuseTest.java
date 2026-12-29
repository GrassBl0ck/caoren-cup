package cn.caotaicup.chain;

public final class FuseTest {
    public static void main(String[] args) {
        var ammo = new Fuse.Ammo();
        assert ammo.spend(0);
        assert !ammo.spend(8) && ammo.spend(9);
        assert ammo.reloadTicks(9) == 31 && ammo.reloadTicks(39) == 1;
        assert !ammo.spend(39) && ammo.spend(40);
        assert ammo.reloadTicks(40) == 40;
        assert ammo.available(79) == 0 && ammo.available(80) == 1;
        assert ammo.available(1000) == 2 && ammo.spend(1000) && ammo.available(1001) == 1;
        var first = new Fuse(0, false);
        assert first.deadline == 54;
        assert !first.parry(3) && first.parry(4) && !first.parry(4);
        first.ignite(10);
        first.ignite(15);
        assert first.chained && first.deadline == 17;
        assert first.parry(16) && !first.parry(17);
        var accelerated = new Fuse(0, false);
        accelerated.shorten(9);
        assert accelerated.deadline == 29;
        accelerated.ignite(10);
        accelerated.shorten(11);
        assert accelerated.deadline == 17;
        var expired = new Fuse(0, true);
        expired.ignite(31);
        assert expired.deadline == 31 && !expired.parry(31);
        System.out.println("连锁：双弹储备、回充、同刻抢弹、连爆期限和临界回击通过");
    }
}
