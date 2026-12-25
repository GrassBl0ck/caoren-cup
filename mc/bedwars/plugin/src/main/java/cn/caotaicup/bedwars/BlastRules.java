package cn.caotaicup.bedwars;

import java.util.Set;

final class BlastRules {
    enum Kind { FIREBALL, TNT, WIND }

    static final double FIREBALL_RADIUS = 3.0;
    static final double TNT_JUMP_RADIUS = 4.5;

    static double tntDamage(boolean self, double vanilla) {
        return Math.min(self ? 6 : 12, vanilla);
    }

    private static final Set<String> LIGHT = Set.of("LADDER", "OAK_PLANKS", "PACKED_ICE", "SLIME_BLOCK",
            "SCAFFOLDING", "HAY_BLOCK");

    private BlastRules() {}

    static boolean breaks(Kind kind, String type) {
        if (kind == Kind.WIND) return false;
        if (LIGHT.contains(type) || type.endsWith("_WOOL")) return true;
        return kind == Kind.TNT && (type.endsWith("_CONCRETE") || type.equals("END_STONE_BRICKS"));
    }

    static boolean retroTnt(String type) {
        return type.endsWith("_CONCRETE") || switch (type) {
            case "SMOOTH_SANDSTONE", "OAK_PLANKS", "CHEST", "COBWEB" -> true;
            default -> false;
        };
    }

    static double maceDamage(double fallDistance, boolean critical) {
        double raw = 4 + (fallDistance >= 2 ? fallDistance * 0.8 : 0);
        return Math.min(14, raw * (critical ? 1.5 : 1));
    }
}
