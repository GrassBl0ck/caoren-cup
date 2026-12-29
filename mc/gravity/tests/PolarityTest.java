package cn.caotaicup.gravity;

public final class PolarityTest {
    public static void main(String[] args) {
        var force = new Polarity();
        assert force.miss(0) && !force.miss(5) && !force.miss(20);
        assert force.missed(39) && !force.missed(40);
        force = new Polarity();
        assert force.miss(0) && force.missed(0);
        assert force.spend(0, true) && force.spend(0, false);
        assert !force.missed(0);
        assert !force.spend(17, true) && force.spend(18, true);
        assert !force.spend(24, false) && force.spend(25, false);
        assert force.accept(3) && !force.accept(18) && force.accept(19);
        assert force.recallAvailable() && force.recall() && !force.recallAvailable() && !force.recall();
        force.grounded();
        assert force.recall();
        assert Polarity.BRACE > 0 && Polarity.BRACE < 1;
        assert Polarity.resistance(false, false) == 1;
        assert Polarity.resistance(false, true) == .60;
        assert Polarity.resistance(true, true) < Polarity.BRACE;
        assert Polarity.power(3) > Polarity.power(9);
        System.out.println("引力：推吸独立冷却、反控、每次腾空单次回场、蹲下减弱推拉通过");
    }
}
