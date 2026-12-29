package cn.caotaicup.blastball;

enum Side {
    RED(1, "红"), BLUE(-1, "蓝");

    final int attack;
    final String label;

    Side(int attack, String label) {
        this.attack = attack;
        this.label = label;
    }

    Side other() {
        return this == RED ? BLUE : RED;
    }

    static Side half(double x) {
        if (Math.abs(x) <= .5) return null;
        return x < 0 ? RED : BLUE;
    }
}
