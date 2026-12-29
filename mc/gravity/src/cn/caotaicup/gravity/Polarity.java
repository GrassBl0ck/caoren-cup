package cn.caotaicup.gravity;

final class Polarity {
    private int pushAt;
    private int pullAt;
    private int safeUntil;
    private boolean recalled;
    private int missUntil;

    boolean miss(int tick) {
        boolean first = tick >= missUntil;
        missUntil = tick + 20;
        return first;
    }

    boolean missed(int tick) { return tick < missUntil; }

    int remaining(int tick, boolean push) {
        return Math.max(0, (push ? pushAt : pullAt) - tick);
    }

    boolean spend(int tick, boolean push) {
        if (remaining(tick, push) > 0) return false;
        if (push) pushAt = tick + 18;
        else {
            pullAt = tick + 25;
            missUntil = 0;
        }
        return true;
    }

    void grounded() { recalled = false; }

    boolean recallAvailable() { return !recalled; }

    boolean recall() {
        if (recalled) return false;
        recalled = true;
        return true;
    }

    boolean accept(int tick) {
        if (tick < safeUntil) return false;
        safeUntil = tick + 16;
        return true;
    }

    static final double BRACE = .38;

    static double resistance(boolean braced, boolean anchor) {
        return (braced ? BRACE : 1.0) * (anchor ? .60 : 1.0);
    }

    static double power(double distance) {
        return Math.max(.5, 1.6 - .095 * distance);
    }
}
