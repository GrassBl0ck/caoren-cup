package cn.caotaicup.bedwars;



import java.util.Set;

final class BlastRules {
    enum Kind {
        FIREBALL(3.0, 1.30, 0.86), TNT(4.5, 1.62, 1.10), WIND(3.0, 1.10, 0.92);

        final double radius;
        final double horizontal;
        final double vertical;
        Kind(double radius, double horizontal, double vertical) {
            this.radius = radius;
            this.horizontal = horizontal;
            this.vertical = vertical;
        }

        double damage(boolean self, double distance) {
            if (distance >= radius) return 0;
            return switch (this) {
                case FIREBALL -> self ? 2 : 6;
                case TNT -> (self ? 6 : 12) * (1 - distance / radius);
                case WIND -> 0;
            };
        }
    }

    private static final Set<String> LIGHT = Set.of("LADDER", "OAK_PLANKS", "PACKED_ICE", "SLIME_BLOCK",
            "SCAFFOLDING", "HAY_BLOCK");

    private BlastRules() {}

    static boolean breaks(Kind kind, String type) {
        if (kind == Kind.WIND) return false;
        if (LIGHT.contains(type) || type.endsWith("_WOOL")) return true;
        return kind == Kind.TNT && (type.endsWith("_CONCRETE") || type.equals("END_STONE_BRICKS"));
    }

    static double maceDamage(double fallDistance, boolean critical) {
        double raw = 4 + (fallDistance >= 2 ? fallDistance * 0.8 : 0);
        return Math.min(14, raw * (critical ? 1.5 : 1));
    }
}
