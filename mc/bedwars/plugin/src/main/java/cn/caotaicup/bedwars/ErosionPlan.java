package cn.caotaicup.bedwars;

/** Distances are measured from the centre of the middle block. */
record ErosionPlan(int startRadius, boolean octagon) {
    static final int START = 1500 * 20;
    static final int TRAVEL = 265 * 20;
    static final int MIN_DELAY = 80;
    static final int MAX_DELAY = 100;
    static final int WARNING = 40;
    static final int SAFE_RADIUS = 7;
    static final int NEVER = Integer.MAX_VALUE;
    private static final double DIAGONAL = Math.sqrt(2);

    ErosionPlan {
        if (startRadius <= SAFE_RADIUS) throw new IllegalArgumentException("边界必须大于决战区");
    }

    double halfSize(int tick) {
        double fraction = Math.clamp(tick, 0, TRAVEL) / (double) TRAVEL;
        return startRadius + .5 - (startRadius - SAFE_RADIUS) * fraction;
    }

    // Clip four corners with |x| + |z| <= sqrt(2) * halfSize. Stop cutting
    // corners as the final 15 x 15 square is approached.
    double corner(int tick) {
        double half = halfSize(tick);
        return Math.max(2 * SAFE_RADIUS + 1, half * DIAGONAL) - half;
    }

    int sweptAt(int dx, int dz) {
        int x = Math.abs(dx);
        int z = Math.abs(dz);
        int ring = Math.max(x, z);
        if (ring <= SAFE_RADIUS) return NEVER;
        // A block has been swept once its last corner leaves the safe area.
        double threshold = ring - .5;
        if (octagon && x + z - 1 >= 2 * SAFE_RADIUS + 1) {
            threshold = Math.max(threshold, (x + z - 1) / DIAGONAL);
        }
        double fraction = (startRadius + .5 - threshold) / (startRadius - SAFE_RADIUS);
        return Math.clamp((int) Math.ceil(fraction * TRAVEL), 0, TRAVEL);
    }
}
