package cn.caoren.spiritsky;

import java.util.UUID;

public final class PilotTests {
    public static void main(String[] args) {
        var fleet = new Fleet(null);
        var side = Rules.Side.RED;
        var original = new Member(UUID.randomUUID());
        original.side = side;
        original.role = Rules.Role.DIRECTOR;
        fleet.original.put(side, original.id);
        var substitute = new Member(UUID.randomUUID());
        substitute.side = side;
        substitute.role = Rules.Role.ARCHOR;
        substitute.saveRole();
        substitute.role = Rules.Role.DIRECTOR;
        fleet.substitutes.put(side, substitute.id);
        fleet.retire(original);
        assert !fleet.original.containsKey(side) && fleet.retired.contains(side);
        assert fleet.substitutes.get(side).equals(substitute.id);
        fleet.retire(substitute);
        assert fleet.substitutes.isEmpty() && fleet.retired.contains(side);
        assert substitute.savedRole == null && substitute.role == Rules.Role.ARCHOR;
        var next = UUID.randomUUID();
        fleet.substitutes.put(side, next);
        fleet.retire(substitute);
        assert fleet.substitutes.get(side).equals(next);
        fleet.clear();
        assert fleet.retired.isEmpty() && fleet.substitutes.isEmpty() && fleet.original.isEmpty();
        System.out.println("PASS: permanent pilot departure, backup inventory and round reset");
    }
}
